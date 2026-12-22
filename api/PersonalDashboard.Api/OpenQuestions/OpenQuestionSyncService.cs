using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

public sealed record LiveMessageSearchHit(
    string Provider,
    string Scope,
    string? ChannelOrSubject,
    string Sender,
    DateTimeOffset SentAt,
    string Snippet,
    string? Url);

/// <summary>
/// Orchestrates incremental delta checks, 07:30 morning full sweeps, snooze wake-ups,
/// triage mutations, and Ghostie live searches across Slack, Work Gmail, Personal Gmail, and WhatsApp.
/// </summary>
public sealed class OpenQuestionSyncService(
    AppDbContext db,
    IWorkTokenSource tokens,
    WorkConnections connections,
    IHttpClientFactory clients,
    WhatsAppSidecarClient whatsApp,
    IConfiguration config)
{
    private static readonly SemaphoreSlim SyncGate = new(1, 1);
    private static readonly string[] AllProviders = ["slack", "work_gmail", "personal_gmail", "whatsapp"];

    public static DateOnly DublinToday(DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, WorkCalendar.Dublin).DateTime);

    private static int ImportanceRank(string importance) => importance switch
    {
        "critical" => 3,
        "high" => 2,
        "normal" => 1,
        _ => 0
    };

    public async Task<OpenQuestionBundleDto> ReadBundleAsync(DateTimeOffset? nowOverride = null, CancellationToken ct = default)
    {
        var now = nowOverride ?? DateTimeOffset.UtcNow;
        await WakeDueSnoozesAsync(DublinToday(now), now, ct);

        var rawActive = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Status == "open" || q.Status == "promised_followup")
            .ToListAsync(ct);

        var activeRows = rawActive
            .OrderByDescending(q => ImportanceRank(q.Importance))
            .ThenByDescending(q => q.Status == "promised_followup")
            .ThenByDescending(q => q.PriorityChannel)
            .ThenBy(q => q.AskedAt)
            .ToList();

        var snoozedRows = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Status == "snoozed")
            .OrderBy(q => q.SnoozedUntil)
            .ThenBy(q => q.AskedAt)
            .Take(30)
            .ToListAsync(ct);

        var recentCutoff = now.AddDays(-3);
        var resolvedRows = await db.OpenQuestions.AsNoTracking()
            .Where(q => (q.Status == "answered" || q.Status == "dismissed") && q.ResolvedAt >= recentCutoff)
            .OrderByDescending(q => q.ResolvedAt)
            .Take(25)
            .ToListAsync(ct);

        var visibleIds = activeRows.Concat(snoozedRows).Concat(resolvedRows).Select(r => r.Id).ToArray();
        var links = await db.OpenQuestionPromotions.AsNoTracking()
            .Where(p => p.ReversedAt == null && visibleIds.Contains(p.OpenQuestionId)
                && db.TodoItems.Any(t => t.Id == p.TodoItemId))
            .ToDictionaryAsync(p => p.OpenQuestionId, p => p.TodoItemId, ct);
        OpenQuestionDto IncludeLink(OpenQuestion r) => OpenQuestionDto.From(r, now) with
        {
            PromotedTodoId = links.GetValueOrDefault(r.Id)
        };
        var items = activeRows.Select(IncludeLink).ToList();
        var snoozed = snoozedRows.Select(IncludeLink).ToList();
        var resolved = resolvedRows.Select(IncludeLink).ToList();

        var byProvider = AllProviders.ToDictionary(
            p => p,
            p => items.Count(i => i.Provider == p),
            StringComparer.Ordinal);

        var counts = new OpenQuestionCountsDto(
            TotalActive: items.Count,
            Open: items.Count(i => i.Status == "open"),
            PromisedFollowup: items.Count(i => i.Status == "promised_followup"),
            Snoozed: snoozed.Count,
            ReviewsAndAlerts: items.Count(i => i.Kind is "review" or "alert"),
            ByProvider: byProvider);

        var cursors = await db.QuestionSyncCursors.AsNoTracking()
            .ToDictionaryAsync(c => c.Provider, StringComparer.Ordinal, ct);
        var workStatuses = await connections.StatusAsync(ct);
        var waStatus = await whatsApp.GetStatusAsync(db, ct);

        var providerStatuses = new List<ProviderSyncStatusDto>();
        var warnings = new List<string>();
        foreach (var p in AllProviders)
        {
            bool isConnected = p switch
            {
                "slack" => workStatuses.GetValueOrDefault("slack")?.Connected == true,
                "work_gmail" => workStatuses.GetValueOrDefault("gmail")?.Connected == true,
                "personal_gmail" => workStatuses.GetValueOrDefault("personal-gmail")?.Connected == true,
                "whatsapp" => waStatus.LoggedIn || waStatus.BufferedCount > 0,
                _ => false
            };
            cursors.TryGetValue(p, out var cur);
            if (!string.IsNullOrWhiteSpace(cur?.LastError))
                warnings.Add($"{FriendlyProvider(p)}: {cur.LastError}");
            providerStatuses.Add(new ProviderSyncStatusDto(
                p,
                isConnected,
                cur?.LastCheckedAt,
                cur?.LastFullSweepAt,
                cur?.WatermarkUtc,
                cur?.LastDeltaCount ?? 0,
                cur?.LastError));
        }

        var schedule = OpenQuestionSchedule.DescribeSchedule(config, now);
        var learnedRules = (await db.OpenQuestionFeedbacks.AsNoTracking()
                .Where(f => f.Active && f.Kind != "answered_elsewhere")
                .OrderByDescending(f => f.CreatedAt)
                .Take(40)
                .ToListAsync(ct))
            .Select(OpenQuestionFeedbackDto.From)
            .ToList();

        return new OpenQuestionBundleDto(items, snoozed, resolved, counts, providerStatuses, schedule, warnings, learnedRules);
    }

    public async Task<OpenQuestionBundleDto> SyncAsync(
        bool fullSweep,
        IReadOnlyCollection<string>? requestedProviders,
        CancellationToken ct)
    {
        // Wait up to 30s if another check is in flight, then return latest bundle if still busy.
        if (!await SyncGate.WaitAsync(TimeSpan.FromSeconds(30), ct))
            return await ReadBundleAsync(null, ct);

        try
        {
            var now = DateTimeOffset.UtcNow;
            await WakeDueSnoozesAsync(DublinToday(now), now, ct);

            var targets = requestedProviders is { Count: > 0 }
                ? AllProviders.Where(p => requestedProviders.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray()
                : AllProviders;

            var cursors = await db.QuestionSyncCursors
                .ToDictionaryAsync(c => c.Provider, StringComparer.Ordinal, ct);
            var workStatuses = await connections.StatusAsync(ct);
            var activeQuestions = await db.OpenQuestions
                .Where(q => q.Status == "open" || q.Status == "promised_followup")
                .ToListAsync(ct);

            using var http = clients.CreateClient("WorkBriefHttp");
            var allConversations = new List<CandidateConversation>();
            var allOutbound = new List<OwnerOutboundMessage>();
            var processedWhatsAppIds = new List<long>();

            foreach (var provider in targets)
            {
                cursors.TryGetValue(provider, out var cursor);
                bool firstEverRun = cursor == null;
                bool runFullForProvider = fullSweep || firstEverRun;
                var sinceUtc = runFullForProvider
                    ? now.AddDays(-7)
                    : (cursor!.WatermarkUtc > now.AddDays(-7) ? cursor.WatermarkUtc.AddMinutes(-5) : now.AddDays(-7));

                var trackedThreads = activeQuestions
                    .Where(q => q.Provider == provider && !string.IsNullOrWhiteSpace(q.ThreadId))
                    .Select(q => q.ThreadId!)
                    .ToHashSet(StringComparer.Ordinal);

                try
                {
                    if (provider == "slack")
                    {
                        if (workStatuses.GetValueOrDefault("slack")?.Connected != true) continue;
                        var token = await tokens.GetAccessTokenAsync("slack", ct);
                        var res = await new OpenQuestionSlackSource(http, config)
                            .ReadSinceAsync(token, sinceUtc, now, runFullForProvider, trackedThreads, ct);
                        allConversations.AddRange(res.Conversations);
                        allOutbound.AddRange(res.OwnerOutbound);
                        UpsertCursor(cursors, provider, res.MaxSeenUtc > sinceUtc ? res.MaxSeenUtc : now, null, now, runFullForProvider, res.Conversations.Count, null);
                    }
                    else if (provider is "work_gmail" or "personal_gmail")
                    {
                        var tokenSource = provider == "work_gmail" ? "gmail" : "personal-gmail";
                        if (workStatuses.GetValueOrDefault(tokenSource)?.Connected != true) continue;
                        var scope = provider == "work_gmail" ? "work" : "personal";
                        var envKey = provider == "work_gmail" ? "WORK_GMAIL_ACCOUNT" : "PERSONAL_GOOGLE_ACCOUNT";
                        var token = await tokens.GetAccessTokenAsync(tokenSource, ct);
                        var res = await new OpenQuestionGmailSource(http, config)
                            .ReadSinceAsync(token, provider, scope, envKey, sinceUtc, now, runFullForProvider, trackedThreads, ct);
                        allConversations.AddRange(res.Conversations);
                        allOutbound.AddRange(res.OwnerOutbound);
                        UpsertCursor(cursors, provider, res.MaxSeenUtc > sinceUtc ? res.MaxSeenUtc : now, null, now, runFullForProvider, res.Conversations.Count, null);
                    }
                    else if (provider == "whatsapp")
                    {
                        var (_, nextSeq) = await whatsApp.DrainSidecarBufferAsync(db, cursor?.CursorToken, ct);
                        var (convs, procIds, maxSeen) = await WhatsAppSidecarClient.ReadPendingConversationsAsync(
                            db, sinceUtc, runFullForProvider, trackedThreads, ct);
                        allOutbound.AddRange(await WhatsAppSidecarClient.ReadRecentOutboundAsync(db, now.AddHours(-72), ct));
                        if (convs.Count > 0 || cursor != null || procIds.Count > 0)
                        {
                            allConversations.AddRange(convs);
                            processedWhatsAppIds.AddRange(procIds);
                            UpsertCursor(cursors, provider, maxSeen > sinceUtc ? maxSeen : now, nextSeq ?? cursor?.CursorToken, now, runFullForProvider, convs.Count, null);
                        }
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    var errMsg = ex is WorkConnectionException wce ? wce.Message : "Could not complete check; will retry.";
                    UpsertCursor(cursors, provider, cursor?.WatermarkUtc ?? sinceUtc, cursor?.CursorToken, now, false, 0, Clip(errMsg, 380));
                }
            }

            var updatedKeys = new HashSet<string>(StringComparer.Ordinal);
            if (allConversations.Count > 0)
            {
                var savedFeedback = await db.WorkBriefNotes.AsNoTracking()
                    .Where(n => n.Scope == "ongoing")
                    .OrderByDescending(n => n.UpdatedAt)
                    .Select(n => n.Text)
                    .Take(40)
                    .ToListAsync(ct);

                var learnedPatterns = await db.OpenQuestionFeedbacks.AsNoTracking()
                    .Where(f => f.Active && f.Kind != "answered_elsewhere")
                    .OrderByDescending(f => f.CreatedAt)
                    .Take(35)
                    .Select(f => f.PatternSummary)
                    .ToListAsync(ct);

                var agentCutoff = now.AddHours(-18);
                var activeAgents = await db.AgentLogTasks.AsNoTracking()
                    .Where(t => t.Status != "finished" || t.OccurredAt >= agentCutoff)
                    .OrderByDescending(t => t.OccurredAt)
                    .Take(35)
                    .Select(t => $"{t.Status.ToUpperInvariant()}: {t.Title}" + (t.Ticket != null ? $" ({t.Ticket})" : "") + (t.Note != null ? $" — {t.Note}" : ""))
                    .ToListAsync(ct);

                var judgeCtx = new OpenQuestionClassifier.JudgeContext(fullSweep, savedFeedback, activeAgents, allOutbound, learnedPatterns);
                var classified = await OpenQuestionClassifier.ClassifyAsync(http, config, allConversations, activeQuestions, judgeCtx, ct);
                foreach (var u in classified.Updates) updatedKeys.Add(u.QuestionKey);
                await ApplyClassificationAsync(classified, now, ct);
            }

            // Reconcile already-saved open questions against cross-channel outbound replies (e.g. email answered in Slack)!
            if (activeQuestions.Count > 0 && allOutbound.Count > 0)
            {
                var crossUpdates = await OpenQuestionClassifier.ReconcileCrossChannelAsync(
                    http, config, fullSweep, activeQuestions, allOutbound, updatedKeys, ct);
                if (crossUpdates.Count > 0)
                {
                    await ApplyClassificationAsync(new([], crossUpdates, 0, 0), now, ct);
                }
            }

            if (processedWhatsAppIds.Count > 0)
            {
                if (db.Database.IsRelational())
                {
                    await db.WhatsAppBufferedMessages
                        .Where(m => processedWhatsAppIds.Contains(m.Id))
                        .ExecuteUpdateAsync(s => s.SetProperty(m => m.Processed, true), ct);
                }
                else
                {
                    var rows = await db.WhatsAppBufferedMessages.Where(m => processedWhatsAppIds.Contains(m.Id)).ToListAsync(ct);
                    foreach (var r in rows) r.Processed = true;
                }
            }

            // Prune processed WhatsApp message buffer older than 14 days.
            var bufferCutoff = now.AddDays(-14);
            if (db.Database.IsRelational())
            {
                await db.WhatsAppBufferedMessages
                    .Where(m => m.Processed && m.SentAt < bufferCutoff)
                    .ExecuteDeleteAsync(ct);
            }
            else
            {
                var stale = await db.WhatsAppBufferedMessages.Where(m => m.Processed && m.SentAt < bufferCutoff).ToListAsync(ct);
                if (stale.Count > 0) db.WhatsAppBufferedMessages.RemoveRange(stale);
            }

            await db.SaveChangesAsync(ct);
            return await ReadBundleAsync(now, ct);
        }
        finally
        {
            SyncGate.Release();
        }
    }

    public async Task<OpenQuestionDto?> TriageAsync(
        int id,
        TriageOpenQuestionRequest req,
        DateOnly localToday,
        CancellationToken ct)
    {
        await using var tx = await OpenQuestionPromotionService.BeginAsync(db, ct);
        await OpenQuestionPromotionService.LockQuestionAsync(db, id, ct);
        var row = await db.OpenQuestions.FindAsync([id], ct);
        if (row == null) return null;

        var now = DateTimeOffset.UtcNow;
        var action = (req.Action ?? "").Trim().ToLowerInvariant();
        switch (action)
        {
            case "resolve" or "answered" or "done" or "handled":
                row.Status = "answered";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = string.IsNullOrWhiteSpace(req.Note) ? "Marked handled" : Clip(req.Note.Trim(), 230);
                break;

            case "dismiss":
                row.Status = "dismissed";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = string.IsNullOrWhiteSpace(req.Note) ? "Dismissed" : Clip(req.Note.Trim(), 230);
                break;

            case "snooze":
                var target = req.SnoozeUntil ?? localToday.AddDays(1);
                if (target <= localToday) target = localToday.AddDays(1);
                row.Status = "snoozed";
                row.SnoozedUntil = target;
                if (!string.IsNullOrWhiteSpace(req.Note))
                    row.OwnerAckNote = Clip(req.Note.Trim(), 300);
                break;

            case "promised" or "promised_followup":
                row.Status = "promised_followup";
                row.OwnerAckAt ??= now;
                row.SnoozedUntil = null;
                row.ResolvedAt = null;
                if (!string.IsNullOrWhiteSpace(req.Note))
                    row.OwnerAckNote = Clip(req.Note.Trim(), 300);
                break;

            case "reopen" or "open":
                await OpenQuestionPromotionService.ReconcileDeletedAsync(db, id, ct);
                row.Status = row.OwnerAckAt.HasValue ? "promised_followup" : "open";
                row.ResolvedAt = null;
                row.ResolutionReason = null;
                row.SnoozedUntil = null;
                break;

            case "todo":
                if (await db.OpenQuestionPromotions.AnyAsync(p => p.OpenQuestionId == id && p.ReversedAt == null, ct))
                    throw new ArgumentException("This follow-up already has a task in Plan.");
                var todoTitle = string.IsNullOrWhiteSpace(req.Note)
                    ? $"{row.Title} ({row.SenderName})"
                    : req.Note.Trim();
                await ApiEndpoints.CreateInboxTodoAsync(db, new TodoItem
                {
                    Title = Clip(todoTitle, 280),
                    Scope = row.Scope == "personal" ? "personal" : "work",
                    PlannedFor = req.SnoozeUntil ?? localToday,
                    Notes = row.SourceUrl
                }, ct);
                row.Status = "promised_followup";
                row.OwnerAckAt ??= now;
                row.OwnerAckNote = "Added to Plan tasks";
                break;

            default:
                throw new ArgumentException("Unknown triage action. Use resolve, dismiss, snooze, promised, reopen, or todo.");
        }

        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return OpenQuestionDto.From(row, now);
    }

    public async Task<OpenQuestionDto?> FlagAsync(
        int id,
        FlagOpenQuestionRequest req,
        CancellationToken ct)
    {
        var row = await db.OpenQuestions.FindAsync([id], ct);
        if (row == null) return null;

        var now = DateTimeOffset.UtcNow;
        var kind = (req.Kind ?? "").Trim().ToLowerInvariant();
        if (kind is not ("answered_elsewhere" or "not_for_me" or "fyi_or_forward" or "handled_by_other" or "custom_rule"))
            throw new ArgumentException("Choose answered_elsewhere, not_for_me, fyi_or_forward, handled_by_other, or custom_rule.");

        var channelUsed = string.IsNullOrWhiteSpace(req.ResolutionChannel) ? "another channel" : Clip(req.ResolutionChannel.Trim(), 38);
        var customRule = string.IsNullOrWhiteSpace(req.CustomRule) ? null : Clip(req.CustomRule.Trim(), 340);

        if (kind == "answered_elsewhere")
        {
            row.Status = "answered";
            row.ResolvedAt = now;
            row.SnoozedUntil = null;
            row.ResolutionReason = $"Answered via {channelUsed}";
        }
        else
        {
            row.Status = "dismissed";
            row.ResolvedAt = now;
            row.SnoozedUntil = null;
            row.ResolutionReason = kind switch
            {
                "not_for_me" => "Flagged: Not directed at me",
                "fyi_or_forward" => "Flagged: FYI / Forwarded",
                "handled_by_other" => "Flagged: Teammate / Agent owns",
                _ => "Flagged with standing rule"
            };
        }
        row.UpdatedAt = now;

        var pattern = customRule ?? kind switch
        {
            "answered_elsewhere" => $"[{FriendlyProvider(row.Provider)}] Question '{Clip(row.Title, 110)}' from {row.SenderName} was answered via {channelUsed}.",
            "not_for_me" => $"[{FriendlyProvider(row.Provider)}{(row.ChannelName != null ? " " + row.ChannelName : "")}] Non-direct pattern '{Clip(row.Title, 120)}' was not directed at the owner (do not mute direct asks from {row.SenderName}).",
            "fyi_or_forward" => $"[{FriendlyProvider(row.Provider)}{(row.ChannelName != null ? " " + row.ChannelName : "")}] FYI/forwarded pattern '{Clip(row.Title, 120)}' from {row.SenderName} required no reply.",
            "handled_by_other" => $"[{FriendlyProvider(row.Provider)}{(row.ChannelName != null ? " " + row.ChannelName : "")}] Pattern '{Clip(row.Title, 120)}' was already owned by a teammate or agent.",
            _ => Clip(row.Title, 160)
        };

        db.OpenQuestionFeedbacks.Add(new OpenQuestionFeedback
        {
            QuestionId = row.Id,
            Kind = kind,
            Provider = row.Provider,
            ChannelName = row.ChannelName,
            SenderName = row.SenderName,
            OriginalTitle = row.Title,
            PatternSummary = Clip(pattern, 395),
            ResolutionChannel = kind == "answered_elsewhere" ? channelUsed : null,
            Active = true,
            CreatedAt = now,
        });

        if (kind == "custom_rule" && !string.IsNullOrWhiteSpace(customRule))
        {
            db.WorkBriefNotes.Add(new WorkBriefNote
            {
                Scope = "ongoing",
                Target = "brief",
                Text = Clip(customRule, 495),
                Day = DublinToday(now),
                UpdatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        return OpenQuestionDto.From(row, now);
    }

    public async Task<bool> DeleteFeedbackAsync(int feedbackId, CancellationToken ct)
    {
        var row = await db.OpenQuestionFeedbacks.FindAsync([feedbackId], ct);
        if (row == null) return false;
        db.OpenQuestionFeedbacks.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Live read-only search across buffered WhatsApp messages, saved OpenQuestions, and connected
    /// Slack / Work Gmail / Personal Gmail so Ghostie can answer "Did X message me about Y?" immediately.
    /// </summary>
    public async Task<List<LiveMessageSearchHit>> SearchLiveMessagesAsync(
        string query,
        string? providerFilter,
        int days,
        CancellationToken ct)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return [];
        days = Math.Clamp(days, 1, 30);
        var now = DateTimeOffset.UtcNow;
        var since = now.AddDays(-days);
        var hits = new List<LiveMessageSearchHit>();

        bool Wants(string p) => string.IsNullOrWhiteSpace(providerFilter) ||
                                string.Equals(providerFilter, "all", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(providerFilter, p, StringComparison.OrdinalIgnoreCase);

        var workStatuses = await connections.StatusAsync(ct);
        using var http = clients.CreateClient("WorkBriefHttp");

        if (Wants("slack") && workStatuses.GetValueOrDefault("slack")?.Connected == true)
        {
            try
            {
                var token = await tokens.GetAccessTokenAsync("slack", ct);
                var afterDate = since.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var slackUrl = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                    "https://slack.com/api/search.messages",
                    new Dictionary<string, string?>
                    {
                        ["query"] = $"{q} after:{afterDate}",
                        ["sort"] = "timestamp",
                        ["sort_dir"] = "desc",
                        ["count"] = "12"
                    });
                using var req = new HttpRequestMessage(HttpMethod.Get, slackUrl);
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("messages", out var mObj) &&
                        mObj.TryGetProperty("matches", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var m in arr.EnumerateArray().Take(10))
                        {
                            var text = m.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                            var user = m.TryGetProperty("username", out var u) ? u.GetString() ?? "Slack" : "Slack";
                            var link = m.TryGetProperty("permalink", out var p) ? p.GetString() : null;
                            var chName = m.TryGetProperty("channel", out var ch) && ch.TryGetProperty("name", out var cn) ? cn.GetString() : null;
                            var tsStr = m.TryGetProperty("ts", out var tsEl) ? tsEl.GetString() ?? "" : "";
                            var sentAt = double.TryParse(tsStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec)
                                ? DateTimeOffset.FromUnixTimeMilliseconds((long)(sec * 1000)) : now;
                            hits.Add(new LiveMessageSearchHit("slack", "work", string.IsNullOrEmpty(chName) ? "Slack" : $"#{chName}", user, sentAt, Clip(text, 340), link));
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var (pKey, tSource, scope, envKey) in new[]
        {
            ("work_gmail", "gmail", "work", "WORK_GMAIL_ACCOUNT"),
            ("personal_gmail", "personal-gmail", "personal", "PERSONAL_GOOGLE_ACCOUNT")
        })
        {
            if (!Wants(pKey) || workStatuses.GetValueOrDefault(tSource)?.Connected != true) continue;
            try
            {
                var account = config[envKey]?.Trim() ?? "";
                var token = await tokens.GetAccessTokenAsync(tSource, ct);
                var gmailQuery = $"{q} after:{since.ToUnixTimeSeconds()} -category:promotions";
                var listUrl = $"https://gmail.googleapis.com/gmail/v1/users/me/messages?q={Uri.EscapeDataString(gmailQuery)}&maxResults=8";
                using var req = new HttpRequestMessage(HttpMethod.Get, listUrl);
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                using var res = await http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) continue;
                using var listDoc = await System.Text.Json.JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!listDoc.RootElement.TryGetProperty("messages", out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array)
                    continue;
                foreach (var row in arr.EnumerateArray().Take(6))
                {
                    var id = row.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (string.IsNullOrEmpty(id)) continue;
                    using var mReq = new HttpRequestMessage(HttpMethod.Get,
                        $"https://gmail.googleapis.com/gmail/v1/users/me/messages/{id}?format=metadata&metadataHeaders=From&metadataHeaders=Subject");
                    mReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    using var mRes = await http.SendAsync(mReq, ct);
                    if (!mRes.IsSuccessStatusCode) continue;
                    using var mDoc = await System.Text.Json.JsonDocument.ParseAsync(await mRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    var root = mDoc.RootElement;
                    var snippet = System.Net.WebUtility.HtmlDecode(root.TryGetProperty("snippet", out var sn) ? sn.GetString() ?? "" : "");
                    var threadId = root.TryGetProperty("threadId", out var th) ? th.GetString() ?? id : id;
                    var millis = root.TryGetProperty("internalDate", out var idate) && long.TryParse(idate.GetString(), out var ms) ? ms : now.ToUnixTimeMilliseconds();
                    string from = pKey, subj = "";
                    if (root.TryGetProperty("payload", out var pl) && pl.TryGetProperty("headers", out var hdrs) && hdrs.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var h in hdrs.EnumerateArray())
                        {
                            var hn = h.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                            var hv = h.TryGetProperty("value", out var vEl) ? vEl.GetString() ?? "" : "";
                            if (hn.Equals("From", StringComparison.OrdinalIgnoreCase)) from = hv;
                            else if (hn.Equals("Subject", StringComparison.OrdinalIgnoreCase)) subj = hv;
                        }
                    }
                    var url = string.IsNullOrEmpty(account) ? null : $"https://mail.google.com/mail/u/?authuser={Uri.EscapeDataString(account)}#all/{threadId}";
                    hits.Add(new LiveMessageSearchHit(pKey, scope, subj, Clip(from, 100), DateTimeOffset.FromUnixTimeMilliseconds(millis), Clip(snippet, 340), url));
                }
            }
            catch { }
        }

        if (Wants("whatsapp"))
        {
            await whatsApp.DrainSidecarBufferAsync(db, null, ct);
            var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Take(4).ToArray();
            var waCandidates = await db.WhatsAppBufferedMessages.AsNoTracking()
                .Where(m => m.SentAt >= since)
                .OrderByDescending(m => m.SentAt)
                .Take(250)
                .ToListAsync(ct);
            foreach (var m in waCandidates)
            {
                if (terms.All(term =>
                        m.Text.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        m.SenderName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        m.ChatName.Contains(term, StringComparison.OrdinalIgnoreCase)))
                {
                    hits.Add(new LiveMessageSearchHit(
                        "whatsapp",
                        "personal",
                        m.ChatName,
                        m.IsFromMe ? "You" : m.SenderName,
                        m.SentAt,
                        Clip(m.Text, 340),
                        "https://web.whatsapp.com/"));
                    if (hits.Count(h => h.Provider == "whatsapp") >= 10) break;
                }
            }
        }

        return hits.OrderByDescending(h => h.SentAt).Take(24).ToList();
    }

    private async Task ApplyClassificationAsync(
        OpenQuestionClassifier.BatchClassificationResult classified,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var keysToLoad = classified.Detected.Select(d => d.QuestionKey)
            .Concat(classified.Updates.Select(u => u.QuestionKey))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var existingMap = await db.OpenQuestions
            .Where(q => keysToLoad.Contains(q.QuestionKey))
            .ToDictionaryAsync(q => q.QuestionKey, StringComparer.Ordinal, ct);

        foreach (var upd in classified.Updates)
        {
            if (!existingMap.TryGetValue(upd.QuestionKey, out var row)) continue;
            // Never overwrite a user's manual dismissal.
            if (row.Status == "dismissed") continue;

            if (upd.NewStatus == "answered")
            {
                row.Status = "answered";
                row.ResolvedAt = upd.ActivityAt ?? now;
                row.ResolutionReason = string.IsNullOrWhiteSpace(upd.Note) ? "Verified reply in thread" : upd.Note;
                row.ReplyUrl = upd.ReplyUrl ?? row.ReplyUrl;
                row.SnoozedUntil = null;
            }
            else if (upd.NewStatus == "promised_followup" && row.Status != "answered")
            {
                row.Status = "promised_followup";
                row.OwnerAckAt = upd.ActivityAt ?? row.OwnerAckAt ?? now;
                if (!string.IsNullOrWhiteSpace(upd.Note))
                    row.OwnerAckNote = upd.Note;
            }
            if (upd.ActivityAt.HasValue && upd.ActivityAt.Value > row.LastActivityAt)
                row.LastActivityAt = upd.ActivityAt.Value;
            row.UpdatedAt = now;
        }

        foreach (var det in classified.Detected)
        {
            if (existingMap.TryGetValue(det.QuestionKey, out var existing))
            {
                // Respect manual dismissals or already-answered items.
                if (existing.Status is "dismissed" or "answered") continue;
                if (det.Status == "promised_followup" && existing.Status == "open")
                {
                    existing.Status = "promised_followup";
                    existing.OwnerAckAt = det.OwnerAckAt ?? now;
                    existing.OwnerAckNote = det.OwnerAckNote ?? existing.OwnerAckNote;
                }
                if (det.LastActivityAt > existing.LastActivityAt)
                    existing.LastActivityAt = det.LastActivityAt;
                if (ImportanceRank(det.Importance) > ImportanceRank(existing.Importance))
                    existing.Importance = det.Importance;
                if (!string.IsNullOrWhiteSpace(det.WhyMine))
                    existing.WhyMine = det.WhyMine;
                existing.UpdatedAt = now;
                continue;
            }

            var created = new OpenQuestion
            {
                QuestionKey = det.QuestionKey,
                Provider = det.Provider,
                Scope = det.Scope,
                Kind = det.Kind,
                Importance = det.Importance,
                AttentionType = det.AttentionType,
                EstimatedMinutes = det.EstimatedMinutes > 0 ? det.EstimatedMinutes : 10,
                WhyMine = det.WhyMine,
                Status = det.Status,
                ChannelName = det.ChannelName,
                ThreadId = det.ThreadId,
                MessageId = det.MessageId,
                SenderName = det.SenderName,
                SenderId = det.SenderId,
                Title = det.Title,
                Summary = det.Summary,
                Quote = det.Quote,
                SourceUrl = det.SourceUrl,
                PriorityChannel = det.PriorityChannel,
                AskedAt = det.AskedAt,
                LastActivityAt = det.LastActivityAt,
                OwnerAckAt = det.OwnerAckAt,
                OwnerAckNote = det.OwnerAckNote,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.OpenQuestions.Add(created);
            existingMap[det.QuestionKey] = created;
        }
    }

    private async Task WakeDueSnoozesAsync(DateOnly localToday, DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.OpenQuestions
            .Where(q => q.Status == "snoozed" && q.SnoozedUntil != null && q.SnoozedUntil <= localToday)
            .ToListAsync(ct);
        if (due.Count == 0) return;
        foreach (var q in due)
        {
            q.Status = q.OwnerAckAt.HasValue ? "promised_followup" : "open";
            q.SnoozedUntil = null;
            q.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    private void UpsertCursor(
        Dictionary<string, QuestionSyncCursor> cursors,
        string provider,
        DateTimeOffset watermarkUtc,
        string? cursorToken,
        DateTimeOffset checkedAt,
        bool wasFullSweep,
        int deltaCount,
        string? error)
    {
        if (!cursors.TryGetValue(provider, out var row))
        {
            row = new QuestionSyncCursor { Provider = provider };
            db.QuestionSyncCursors.Add(row);
            cursors[provider] = row;
        }
        if (error == null)
        {
            if (watermarkUtc > row.WatermarkUtc)
                row.WatermarkUtc = watermarkUtc;
            if (cursorToken != null)
                row.CursorToken = cursorToken;
            if (wasFullSweep)
                row.LastFullSweepAt = checkedAt;
        }
        row.LastCheckedAt = checkedAt;
        row.LastDeltaCount = deltaCount;
        row.LastError = error;
    }

    private static string FriendlyProvider(string p) => p switch
    {
        "slack" => "Slack",
        "work_gmail" => "Work Gmail",
        "personal_gmail" => "Personal Gmail",
        "whatsapp" => "WhatsApp",
        _ => p
    };

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..max];
}
