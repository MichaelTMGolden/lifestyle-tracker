using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.OpenQuestions;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatOpenQuestions
{
    internal const string ReadToolName = "get_open_questions";
    internal const string SearchToolName = "search_recent_messages";
    internal const string TriageActionName = "propose_triage_open_question";

    internal static readonly object ReadToolDefinition = ChatActions.Tool(
        ReadToolName,
        "Read the Zero-Gap Open Questions Ledger across Slack, Work Gmail, Personal Gmail, and WhatsApp. Set refreshNow=true when the user asks to check for brand-new messages right now or asks what came in since the last check.",
        new
        {
            provider = new { type = "string", @enum = new[] { "all", "slack", "work_gmail", "personal_gmail", "whatsapp" } },
            status = new { type = "string", @enum = new[] { "active", "open", "promised_followup", "snoozed", "answered" } },
            query = new { type = new[] { "string", "null" }, description = "Optional sender, channel, or topic filter, or null for all." },
            refreshNow = new { type = "boolean", description = "True only when the user asks for a live check of new incoming messages." }
        },
        "provider", "status", "query", "refreshNow");

    internal static readonly object SearchToolDefinition = ChatActions.Tool(
        SearchToolName,
        "Live read-only search across recent Slack, Work Gmail, Personal Gmail, and WhatsApp messages plus saved open questions when the user asks whether someone messaged or asked about a specific topic.",
        new
        {
            query = new { type = "string", description = "Person, channel, subject, ticket, or keywords to search for." },
            provider = new { type = "string", @enum = new[] { "all", "slack", "work_gmail", "personal_gmail", "whatsapp" } },
            days = new { type = "integer", description = "Lookback window in days (1 to 30)." }
        },
        "query", "provider", "days");

    internal static readonly object TriageActionDefinition = ChatActions.Tool(
        TriageActionName,
        "Preview resolving, marking answered on another channel (e.g. email answered in Slack), flagging a false positive so the AI learns, dismissing, snoozing, marking as promised follow-up, or turning an open question into a Plan to-do.",
        new
        {
            questionId = new { type = new[] { "integer", "null" }, description = "Exact open question ID if known, or null to match by matchText." },
            matchText = new { type = new[] { "string", "null" }, description = "Sender name or title keywords identifying the open question." },
            action = new { type = "string", @enum = new[] { "resolve", "answered_elsewhere", "flag_false_positive", "dismiss", "snooze", "promised", "todo" } },
            snoozeUntil = new { type = new[] { "string", "null" }, description = "Optional YYYY-MM-DD date when snoozing or scheduling a to-do." },
            note = new { type = new[] { "string", "null" }, description = "Optional channel answered on (e.g. 'Slack'), standing false-positive rule, follow-up note, or task title." }
        },
        "questionId", "matchText", "action", "snoozeUntil", "note");

    internal static async Task<object> ReadLedgerAsync(
        AppDbContext db,
        OpenQuestionSyncService? syncService,
        ClientClock clock,
        JsonElement args,
        CancellationToken ct)
    {
        if (!args.TryGetProperty("provider", out var pEl) || pEl.ValueKind != JsonValueKind.String ||
            !args.TryGetProperty("status", out var sEl) || sEl.ValueKind != JsonValueKind.String ||
            !args.TryGetProperty("query", out var qEl) || qEl.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
            !args.TryGetProperty("refreshNow", out var rEl) || rEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException();

        var provider = pEl.GetString()!;
        var status = sEl.GetString()!;
        var query = qEl.ValueKind == JsonValueKind.String ? qEl.GetString()?.Trim() ?? "" : "";
        bool refreshNow = rEl.GetBoolean();

        if (refreshNow && syncService != null)
        {
            string[]? targets = provider == "all" ? null : [provider];
            await syncService.SyncAsync(fullSweep: false, targets, ct);
        }

        var now = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
        var queryable = db.OpenQuestions.AsNoTracking();

        if (provider != "all")
            queryable = queryable.Where(q => q.Provider == provider);

        queryable = status switch
        {
            "open" => queryable.Where(q => q.Status == "open"),
            "promised_followup" => queryable.Where(q => q.Status == "promised_followup"),
            "snoozed" => queryable.Where(q => q.Status == "snoozed"),
            "answered" => queryable.Where(q => q.Status == "answered"),
            _ => queryable.Where(q => q.Status == "open" || q.Status == "promised_followup")
        };

        var rows = await queryable
            .OrderByDescending(q => q.Status == "promised_followup")
            .ThenByDescending(q => q.PriorityChannel)
            .ThenBy(q => q.AskedAt)
            .Take(60)
            .ToListAsync(ct);

        if (query.Length > 0)
        {
            rows = rows.Where(r =>
                r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.SenderName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (r.ChannelName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (r.Quote?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        var cursors = await db.QuestionSyncCursors.AsNoTracking().ToListAsync(ct);
        return new
        {
            refreshedLive = refreshNow && syncService != null,
            totalMatches = rows.Count,
            items = rows.Take(35).Select(r => OpenQuestionDto.From(r, now)).ToArray(),
            providerSync = cursors.Select(c => new
            {
                c.Provider,
                c.LastCheckedAt,
                c.LastFullSweepAt,
                c.LastError
            }).ToArray()
        };
    }

    internal static async Task<object> SearchMessagesAsync(
        AppDbContext db,
        OpenQuestionSyncService? syncService,
        ClientClock clock,
        JsonElement args,
        CancellationToken ct)
    {
        if (!args.TryGetProperty("query", out var qEl) || qEl.ValueKind != JsonValueKind.String ||
            !args.TryGetProperty("provider", out var pEl) || pEl.ValueKind != JsonValueKind.String ||
            !args.TryGetProperty("days", out var dEl) || dEl.ValueKind != JsonValueKind.Number || !dEl.TryGetInt32(out int days))
            throw new JsonException();

        var query = qEl.GetString()!.Trim();
        var provider = pEl.GetString()!;
        if (query.Length is 0 or > 200) throw new JsonException();
        days = Math.Clamp(days, 1, 30);

        var now = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
        var since = now.AddDays(-days);

        var ledgerMatches = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.AskedAt >= since && (provider == "all" || q.Provider == provider))
            .OrderByDescending(q => q.AskedAt)
            .Take(80)
            .ToListAsync(ct);

        var matchingQuestions = ledgerMatches
            .Where(r =>
                r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.SenderName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (r.ChannelName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (r.Quote?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .Take(15)
            .Select(r => OpenQuestionDto.From(r, now))
            .ToArray();

        var liveHits = syncService != null
            ? await syncService.SearchLiveMessagesAsync(query, provider, days, ct)
            : [];

        return new
        {
            query,
            provider,
            days,
            matchingOpenQuestions = matchingQuestions,
            liveMessages = liveHits
        };
    }
}

public sealed partial class ChatActions
{
    sealed record QuestionTriagePlan(int QuestionId, string Action, DateOnly? SnoozeUntil, string? Note);

    async Task<ChatActionPreview> ProposeQuestionTriageAsync(Proposal proposal, JsonElement input, ClientClock clock, CancellationToken ct)
    {
        int? questionId = input.TryGetProperty("questionId", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var parsedId) && parsedId > 0
            ? parsedId : null;
        string? matchText = input.TryGetProperty("matchText", out var mEl) && mEl.ValueKind == JsonValueKind.String
            ? mEl.GetString()?.Trim() : null;
        string action = ReadText(input, "action", 28).ToLowerInvariant();
        if (action is not ("resolve" or "answered_elsewhere" or "flag_false_positive" or "dismiss" or "snooze" or "promised" or "todo"))
            throw new ChatException("Choose resolve, answered_elsewhere, flag_false_positive, dismiss, snooze, promised, or todo.", 422);

        DateOnly? snoozeUntil = null;
        if (input.TryGetProperty("snoozeUntil", out var sEl) && sEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sEl.GetString()))
        {
            if (!DateOnly.TryParseExact(sEl.GetString()!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                throw new ChatException("Use YYYY-MM-DD for snoozeUntil.", 422);
            snoozeUntil = parsedDate;
        }
        string? note = input.TryGetProperty("note", out var nEl) && nEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nEl.GetString())
            ? nEl.GetString()!.Trim() : null;
        if (note is { Length: > 280 }) note = note[..280];

        OpenQuestion? target = null;
        if (questionId.HasValue)
        {
            target = await db.OpenQuestions.AsNoTracking().FirstOrDefaultAsync(q => q.Id == questionId.Value, ct);
        }
        else if (!string.IsNullOrWhiteSpace(matchText))
        {
            var active = await db.OpenQuestions.AsNoTracking()
                .Where(q => q.Status == "open" || q.Status == "promised_followup" || q.Status == "snoozed")
                .OrderByDescending(q => q.AskedAt)
                .Take(100)
                .ToListAsync(ct);
            var matches = active.Where(q =>
                q.Title.Contains(matchText, StringComparison.OrdinalIgnoreCase) ||
                q.SenderName.Contains(matchText, StringComparison.OrdinalIgnoreCase) ||
                (q.ChannelName?.Contains(matchText, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
            if (matches.Count > 1)
                throw new ChatException($"More than one open question matches “{matchText}”: {string.Join("; ", matches.Take(3).Select(m => $"#{m.Id} {m.Title}"))}. Specify which one.", 422);
            target = matches.FirstOrDefault();
        }

        if (target == null)
            throw new ChatException("I couldn’t find a matching open question. Ask me to list your open questions first.", 422);

        var targetDate = snoozeUntil ?? (action == "snooze" ? clock.Today.AddDays(1) : clock.Today);
        var plan = new QuestionTriagePlan(target.Id, action, targetDate, note);
        var (previewTitle, confirmLabel) = action switch
        {
            "resolve" => ("Mark open question handled", "Mark handled"),
            "answered_elsewhere" => ("Mark answered on another channel", "Mark answered"),
            "flag_false_positive" => ("Flag false positive & teach AI", "Flag & dismiss"),
            "dismiss" => ("Dismiss open question", "Dismiss"),
            "snooze" => ($"Snooze question until {targetDate:dd MMM}", "Snooze"),
            "promised" => ("Mark as promised follow-up", "Save follow-up"),
            _ => ("Turn open question into Plan task", "Create task")
        };
        var details = new List<string> { $"{target.SenderName} · {target.Title}" };
        if (!string.IsNullOrWhiteSpace(note)) details.Add(note);

        return Preview(proposal with { QuestionTriage = plan }, previewTitle, details.ToArray(), confirmLabel);
    }

    async Task ApplyQuestionTriageAsync(Proposal proposal, ClientClock clock, CancellationToken ct)
    {
        if (proposal.QuestionTriage is not { } plan) return;
        // The confirmation transaction already owns the planning advisory lock.
        await OpenQuestionPromotionService.LockQuestionAsync(db, plan.QuestionId, ct);
        var row = await db.OpenQuestions.FindAsync([plan.QuestionId], ct);
        if (row == null) return;
        var now = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
        switch (plan.Action)
        {
            case "resolve":
                row.Status = "answered";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = plan.Note ?? "Marked handled in Ghostie";
                break;
            case "answered_elsewhere":
                row.Status = "answered";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = $"Answered via {plan.Note ?? "another channel"}";
                db.OpenQuestionFeedbacks.Add(new OpenQuestionFeedback
                {
                    QuestionId = row.Id,
                    Kind = "answered_elsewhere",
                    Provider = row.Provider,
                    ChannelName = row.ChannelName,
                    SenderName = row.SenderName,
                    OriginalTitle = row.Title,
                    PatternSummary = $"Answered via {plan.Note ?? "another channel"}",
                    ResolutionChannel = plan.Note ?? "another channel",
                    Active = true,
                    CreatedAt = now,
                });
                break;
            case "flag_false_positive":
                row.Status = "dismissed";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = "Flagged false positive in Ghostie";
                db.OpenQuestionFeedbacks.Add(new OpenQuestionFeedback
                {
                    QuestionId = row.Id,
                    Kind = string.IsNullOrWhiteSpace(plan.Note) ? "not_for_me" : "custom_rule",
                    Provider = row.Provider,
                    ChannelName = row.ChannelName,
                    SenderName = row.SenderName,
                    OriginalTitle = row.Title,
                    PatternSummary = plan.Note ?? $"[{row.Provider}] Non-direct pattern '{row.Title}' was not directed at owner.",
                    Active = true,
                    CreatedAt = now,
                });
                break;
            case "dismiss":
                row.Status = "dismissed";
                row.ResolvedAt = now;
                row.SnoozedUntil = null;
                row.ResolutionReason = plan.Note ?? "Dismissed in Ghostie";
                break;
            case "snooze":
                var wake = plan.SnoozeUntil ?? clock.Today.AddDays(1);
                if (wake <= clock.Today) wake = clock.Today.AddDays(1);
                row.Status = "snoozed";
                row.SnoozedUntil = wake;
                if (plan.Note != null) row.OwnerAckNote = plan.Note;
                break;
            case "promised":
                row.Status = "promised_followup";
                row.OwnerAckAt ??= now;
                row.SnoozedUntil = null;
                if (plan.Note != null) row.OwnerAckNote = plan.Note;
                break;
            case "todo":
                if (await db.OpenQuestionPromotions.AnyAsync(p => p.OpenQuestionId == row.Id && p.ReversedAt == null, ct))
                    throw new ChatException("This follow-up already has a task in Plan.", 409);
                await ApiEndpoints.CreateInboxTodoAsync(db, new TodoItem
                {
                    Title = plan.Note ?? $"{row.Title} ({row.SenderName})",
                    Scope = row.Scope == "personal" ? "personal" : "work",
                    PlannedFor = plan.SnoozeUntil ?? clock.Today,
                    Notes = row.SourceUrl
                }, ct);
                row.Status = "promised_followup";
                row.OwnerAckAt ??= now;
                row.OwnerAckNote = "Added to Plan tasks";
                break;
        }
        row.UpdatedAt = now;
    }
}
