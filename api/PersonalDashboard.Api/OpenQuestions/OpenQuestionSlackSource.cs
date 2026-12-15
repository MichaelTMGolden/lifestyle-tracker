using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

/// <summary>
/// Workspace-wide Slack delta & morning reader with rich ownership & forward metadata.
/// Distinguishes @YOU(Owner) from @Teammate(Name), isolates forwarded/quoted attachments from the
/// sender's own words, and retains up to 24 chronological turns per thread.
/// </summary>
internal sealed class OpenQuestionSlackSource(HttpClient client, IConfiguration config)
{
    private const string ApiBase = "https://slack.com/api/";
    private const int PageSize = 50;

    private static readonly Regex PureNoiseBot = new(
        @"\b(?:dependabot|renovate|codecov|snyk|github-actions|netlify|vercel|render-deploy)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex UnactionableBotNotice = new(
        @"^(?:build|deployment|workflow|check|pipeline) (?:succeeded|passed|completed successfully)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FyiOnlyComment = new(
        @"^\s*(?:fyi\b|for info\b|for visibility\b|sharing\b|see below\b|forwarded\b)[.!:,\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public sealed record ReadResult(
        List<CandidateConversation> Conversations,
        List<OwnerOutboundMessage> OwnerOutbound,
        DateTimeOffset MaxSeenUtc,
        int MessagesExamined,
        string OwnerUserId);

    public async Task<ReadResult> ReadSinceAsync(
        string accessToken,
        DateTimeOffset sinceUtc,
        DateTimeOffset nowUtc,
        bool fullSweep,
        IReadOnlySet<string> trackedThreadIds,
        CancellationToken ct)
    {
        var (ownerId, ownerName) = await ResolveIdentityAsync(accessToken, ct);
        int maxPages = fullSweep ? 5 : 3;
        var afterDate = sinceUtc.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var rawHits = new List<RawSlackHit>();
        var seenMsgKeys = new HashSet<string>(StringComparer.Ordinal);

        await CollectSearchAsync(accessToken, $"after:{afterDate}", maxPages, sinceUtc, seenMsgKeys, rawHits, ct);
        await CollectSearchAsync(accessToken, $"<@{ownerId}> after:{afterDate}", 2, sinceUtc, seenMsgKeys, rawHits, ct);

        if (!string.IsNullOrWhiteSpace(ownerName) && ownerName.Length >= 3)
            await CollectSearchAsync(accessToken, $"\"{ownerName}\" after:{afterDate}", 1, sinceUtc, seenMsgKeys, rawHits, ct);

        // Capture recent owner outbound Slack messages across at least 7 days (or the full sweep window)
        // so every in-thread reply (e.g. "I'm happy") lands in its parent thread bucket AND cross-channel replies are detected!
        var outboundCutoff = sinceUtc < nowUtc.AddDays(-7) ? sinceUtc : nowUtc.AddDays(-7);
        var outboundAfterDate = outboundCutoff.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await CollectSearchAsync(accessToken, $"from:<@{ownerId}> after:{outboundAfterDate}", fullSweep ? 4 : 3, outboundCutoff, seenMsgKeys, rawHits, ct);

        var userNames = new Dictionary<string, string>(StringComparer.Ordinal) { [ownerId] = "YOU(Owner)" };
        var grouped = new Dictionary<string, GroupBucket>(StringComparer.Ordinal);

        foreach (var hit in rawHits)
        {
            var threadRoot = string.IsNullOrEmpty(hit.ThreadTs) ? hit.Ts : hit.ThreadTs;
            var threadKey = hit.IsDirect && string.IsNullOrEmpty(hit.ThreadTs)
                ? $"dm:{hit.ChannelId}"
                : $"th:{hit.ChannelId}:{threadRoot}";

            if (!grouped.TryGetValue(threadKey, out var bucket))
            {
                bucket = new GroupBucket(hit.ChannelId, hit.ChannelName, hit.IsDirect,
                    PriorityChannels.Matches(hit.ChannelName, config), hit.Permalink);
                grouped[threadKey] = bucket;
            }
            bucket.AddHit(hit);
        }

        // Pull fuller thread/channel context for open tracked threads AND candidate channel threads lacking an owner turn
        // so owner or teammate replies in-thread are never missed.
        var threadsToHydrate = trackedThreadIds.Take(25)
            .Concat(grouped.Where(kv => !kv.Value.IsDirect && (!kv.Value.Hits.Any(h => h.UserId == ownerId) || kv.Value.Hits.Count <= 2))
                .Select(kv => kv.Key).Take(12))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var hydratedChannels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var targetThread in threadsToHydrate)
        {
            var parts = targetThread.Split(':', 3);
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) continue;
            var channelId = parts[1];
            if (channelId.StartsWith('D')) continue;
            bool isTracked = trackedThreadIds.Contains(targetThread);
            var hydrateCutoff = isTracked ? nowUtc.AddDays(-21) : outboundCutoff;
            if (hydratedChannels.Add($"{channelId}:{isTracked}"))
                await CollectChannelTailAsync(accessToken, channelId, ownerId, hydrateCutoff, trackedThreadIds, seenMsgKeys, grouped, ct);
        }

        var maxSeen = sinceUtc;
        var conversations = new List<CandidateConversation>();

        foreach (var (threadKey, bucket) in grouped)
        {
            var ordered = bucket.Hits
                .OrderBy(h => h.SentAt)
                .ThenBy(h => h.Ts, StringComparer.Ordinal)
                .ToList();
            if (ordered.Count == 0) continue;

            foreach (var h in ordered)
                if (h.SentAt > maxSeen && h.SentAt <= nowUtc.AddMinutes(5))
                    maxSeen = h.SentAt;

            bool ownerParticipated = ordered.Any(h => h.UserId == ownerId);
            bool mentionsOwner = ordered.Any(h => h.UserId != ownerId && MentionsOwner(h.OwnText, ownerId, ownerName));
            bool hasNonOwnerCandidate = ordered.Any(h => h.UserId != ownerId && !IsSkippableBot(h, bucket.PriorityChannel));
            bool tracked = trackedThreadIds.Contains(threadKey);

            if (!hasNonOwnerCandidate && !tracked) continue;
            if (!bucket.IsDirect && !bucket.PriorityChannel && !mentionsOwner && !ownerParticipated && !tracked)
            {
                bool looksLikeTeamQuestion = ordered.Any(h => h.UserId != ownerId && !h.IsBot && !h.IsPureForward &&
                    (h.OwnText.Contains('?') ||
                     Regex.IsMatch(h.OwnText, @"\b(?:anyone|somebody|someone|thoughts|ideas|can we|should we|could someone|blocking|blocked|review|pull/\d+|pr\s*#?\d+)\b",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
                if (!looksLikeTeamQuestion) continue;
            }

            // Keep up to 24 chronological turns (opening ask + full recent tail) so teammate answers & context survive.
            var selectedHits = ordered.Count <= 24
                ? ordered
                : ordered.Take(8).Concat(ordered.Skip(ordered.Count - 16)).DistinctBy(h => h.Ts).ToList();

            var turns = new List<CandidateTurn>(selectedHits.Count);
            foreach (var h in selectedHits)
            {
                bool isOwner = h.UserId == ownerId;
                string sender = isOwner ? "You" : await ResolveUserNameAsync(accessToken, h.UserId, h.Username, userNames, ct);

                var (formattedText, roleTag, directedToOtherOnly) = await FormatTurnWithMetadataAsync(
                    accessToken, h, isOwner, bucket.IsDirect, ownerId, ownerName, userNames, ct);
                if (string.IsNullOrWhiteSpace(formattedText)) continue;

                turns.Add(new CandidateTurn(
                    h.Ts,
                    sender,
                    h.UserId,
                    isOwner,
                    h.SentAt,
                    Clip(formattedText, 1500),
                    string.IsNullOrWhiteSpace(h.Permalink) ? bucket.DefaultUrl : h.Permalink,
                    RecipientRole: roleTag,
                    IsPureForward: h.IsPureForward,
                    DirectedToOtherOnly: directedToOtherOnly));
            }
            if (turns.Count == 0) continue;

            // If every non-owner turn is a pure unannotated forward or directed solely to another named teammate, skip unless already tracked.
            if (!tracked && turns.Where(t => !t.IsOwner).All(t => t.IsPureForward || t.DirectedToOtherOnly))
                continue;

            var label = bucket.IsDirect
                ? (bucket.ChannelId.StartsWith('D') ? "DM" : string.IsNullOrWhiteSpace(bucket.ChannelName) ? "Group DM" : $"Group DM · {bucket.ChannelName}")
                : (string.IsNullOrWhiteSpace(bucket.ChannelName) ? bucket.ChannelId : $"#{bucket.ChannelName.TrimStart('#')}");

            conversations.Add(new CandidateConversation(
                "slack",
                "work",
                threadKey,
                label,
                bucket.IsDirect,
                bucket.PriorityChannel,
                turns.LastOrDefault(t => !t.IsOwner)?.SourceUrl ?? bucket.DefaultUrl,
                turns));
        }

        var ownerOutbound = new List<OwnerOutboundMessage>();
        foreach (var h in rawHits.Where(h => h.UserId == ownerId && h.SentAt >= outboundCutoff && !string.IsNullOrWhiteSpace(h.OwnText))
                     .OrderByDescending(h => h.SentAt).Take(40))
        {
            var clean = await HumanizeMentionsAsync(accessToken, h.OwnText, ownerId, userNames, ct);
            var targetLabel = h.IsDirect
                ? (string.IsNullOrWhiteSpace(h.ChannelName) ? "Slack DM" : $"Slack DM ({h.ChannelName})")
                : $"#{h.ChannelName.TrimStart('#')}";
            // Include adjacent previous message sender name if replying in a 1:1 DM so person-matching across email/Slack works!
            var dmPartner = grouped.Values.FirstOrDefault(b => b.ChannelId == h.ChannelId)?.Hits
                .Where(x => x.UserId != ownerId && !x.IsBot)
                .Select(x => userNames.GetValueOrDefault(x.UserId) ?? x.Username)
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            if (h.IsDirect && !string.IsNullOrWhiteSpace(dmPartner))
                targetLabel = $"Slack DM with {dmPartner}";

            ownerOutbound.Add(new OwnerOutboundMessage("slack", targetLabel, h.SentAt, Clip(clean, 450), h.Permalink));
        }

        return new ReadResult(conversations, ownerOutbound, maxSeen, rawHits.Count, ownerId);
    }

    private static bool MentionsOwner(string ownText, string ownerId, string? ownerName)
    {
        if (string.IsNullOrWhiteSpace(ownText)) return false;
        if (ownText.Contains($"<@{ownerId}>", StringComparison.Ordinal)) return true;
        if (!string.IsNullOrWhiteSpace(ownerName) && ownerName.Length >= 3 &&
            Regex.IsMatch(ownText, $@"\b{Regex.Escape(ownerName)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return true;
        return false;
    }

    private async Task<(string FormattedText, string? RoleTag, bool DirectedToOtherOnly)> FormatTurnWithMetadataAsync(
        string token,
        RawSlackHit hit,
        bool isOwner,
        bool isDirectChannel,
        string ownerId,
        string? ownerName,
        Dictionary<string, string> userNames,
        CancellationToken ct)
    {
        if (isOwner)
        {
            var ownerClean = await HumanizeMentionsAsync(token, hit.OwnText, ownerId, userNames, ct);
            if (!string.IsNullOrWhiteSpace(hit.ForwardedBlock))
                ownerClean += $"\n[Quoted/Forwarded attachment]: {Clip(await HumanizeMentionsAsync(token, hit.ForwardedBlock, ownerId, userNames, ct), 350)}";
            return (ownerClean.Trim(), "OWNER_MESSAGE", false);
        }

        bool mentionsOwner = MentionsOwner(hit.OwnText, ownerId, ownerName);
        var mentionedOtherIds = Regex.Matches(hit.OwnText, @"<@(U[A-Z0-9]+)(?:\|[^>]+)?>")
            .Select(m => m.Groups[1].Value)
            .Where(id => id != ownerId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var otherNames = new List<string>();
        foreach (var otherId in mentionedOtherIds)
            otherNames.Add(await ResolveUserNameAsync(token, otherId, null, userNames, ct));

        bool directedToOtherOnly = !mentionsOwner && otherNames.Count > 0 && !isDirectChannel;
        // Even in a Group DM, if the message explicitly @tags a specific other colleague and NOT the owner, flag it clearly!
        if (!mentionsOwner && otherNames.Count > 0 && isDirectChannel && !hit.ChannelId.StartsWith('D'))
            directedToOtherOnly = true;

        string roleTag = mentionsOwner
            ? "ADDRESSED_TO_YOU_OWNER"
            : directedToOtherOnly
                ? $"ADDRESSED_TO_OTHER_TEAMMATE_ONLY({string.Join(", ", otherNames)})"
                : hit.ChannelId.StartsWith('D')
                    ? "1_ON_1_DM_TO_YOU"
                    : isDirectChannel
                        ? "GROUP_DM_UNMENTIONED"
                        : "CHANNEL_MESSAGE_UNMENTIONED";

        var sb = new StringBuilder();
        sb.Append($"[{roleTag}");
        if (hit.IsPureForward) sb.Append(" | PURE_FORWARD_NO_DIRECT_ASK");
        else if (!string.IsNullOrWhiteSpace(hit.ForwardedBlock)) sb.Append(" | CONTAINS_FORWARDED_CONTENT");
        sb.AppendLine("]");

        var cleanOwn = await HumanizeMentionsAsync(token, hit.OwnText, ownerId, userNames, ct);
        if (!string.IsNullOrWhiteSpace(cleanOwn))
        {
            if (!string.IsNullOrWhiteSpace(hit.ForwardedBlock))
                sb.Append("Sender's own comment: ");
            sb.AppendLine(cleanOwn);
        }

        if (!string.IsNullOrWhiteSpace(hit.ForwardedBlock))
        {
            var cleanFwd = await HumanizeMentionsAsync(token, hit.ForwardedBlock, ownerId, userNames, ct);
            sb.AppendLine($"[FORWARDED / QUOTED CONTENT FROM ANOTHER MESSAGE — NOT DIRECTED AT YOU UNLESS SENDER'S COMMENT ABOVE EXPLICITLY ASKS YOU TO ACT]: {Clip(cleanFwd, 500)}");
        }

        return (sb.ToString().Trim(), roleTag, directedToOtherOnly);
    }

    private bool IsSkippableBot(RawSlackHit hit, bool priorityChannel)
    {
        if (!hit.IsBot) return false;
        if (UnactionableBotNotice.IsMatch(hit.OwnText)) return true;
        if (priorityChannel && Regex.IsMatch(hit.OwnText + " " + hit.ForwardedBlock,
                @"\b(?:error|fail(?:ed|ure)?|alert|incident|5\d\d|down|timeout|degraded|critical|rollback|crash)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        if (PureNoiseBot.IsMatch(hit.Username ?? "")) return true;
        return !hit.OwnText.Contains('?');
    }

    private async Task CollectSearchAsync(
        string token,
        string query,
        int maxPages,
        DateTimeOffset sinceUtc,
        HashSet<string> seenKeys,
        List<RawSlackHit> sink,
        CancellationToken ct)
    {
        for (int page = 1; page <= maxPages; page++)
        {
            var url = QueryHelpers.AddQueryString(ApiBase + "search.messages", new Dictionary<string, string?>
            {
                ["query"] = query,
                ["sort"] = "timestamp",
                ["sort_dir"] = "desc",
                ["count"] = PageSize.ToString(CultureInfo.InvariantCulture),
                ["page"] = page.ToString(CultureInfo.InvariantCulture),
            });
            using var doc = await GetSlackJsonAsync(token, url, ct);
            if (!doc.RootElement.TryGetProperty("messages", out var messagesObj)) break;
            var matches = messagesObj.TryGetProperty("matches", out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().ToArray()
                : [];
            if (matches.Length == 0) break;

            bool allOlderThanWindow = true;
            foreach (var match in matches)
            {
                foreach (var hit in ExtractHitsWithContext(match))
                {
                    if (hit.SentAt >= sinceUtc) allOlderThanWindow = false;
                    if (hit.SentAt < sinceUtc.AddDays(-7)) continue;
                    if (seenKeys.Add($"{hit.ChannelId}:{hit.Ts}"))
                        sink.Add(hit);
                }
            }

            int pageCount = messagesObj.TryGetProperty("paging", out var paging) &&
                            paging.TryGetProperty("pages", out var pagesEl) && pagesEl.TryGetInt32(out int p)
                ? p : 1;
            if (page >= pageCount || allOlderThanWindow) break;
        }
    }

    private async Task CollectChannelTailAsync(
        string token,
        string channelId,
        string ownerId,
        DateTimeOffset cutoff,
        IReadOnlySet<string> trackedThreadIds,
        HashSet<string> seenKeys,
        Dictionary<string, GroupBucket> grouped,
        CancellationToken ct)
    {
        var afterDate = cutoff.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Query both general channel activity AND specifically the owner's messages in <#channelId> so an owner's
        // in-thread reply (e.g. "I'm happy") is guaranteed to be found even in a busy channel.
        var queries = new[]
        {
            $"in:<#{channelId}> after:{afterDate}",
            $"from:<@{ownerId}> in:<#{channelId}> after:{afterDate}",
        };

        foreach (var q in queries)
        {
            var url = QueryHelpers.AddQueryString(ApiBase + "search.messages", new Dictionary<string, string?>
            {
                ["query"] = q,
                ["sort"] = "timestamp",
                ["sort_dir"] = "desc",
                ["count"] = "50",
                ["page"] = "1",
            });
            try
            {
                using var doc = await GetSlackJsonAsync(token, url, ct);
                if (!doc.RootElement.TryGetProperty("messages", out var messagesObj) ||
                    !messagesObj.TryGetProperty("matches", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var match in arr.EnumerateArray())
                {
                    foreach (var hit in ExtractHitsWithContext(match))
                    {
                        var root = string.IsNullOrEmpty(hit.ThreadTs) ? hit.Ts : hit.ThreadTs;
                        var key = hit.IsDirect && string.IsNullOrEmpty(hit.ThreadTs)
                            ? $"dm:{hit.ChannelId}"
                            : $"th:{hit.ChannelId}:{root}";
                        if (!grouped.TryGetValue(key, out var bucket))
                        {
                            if (!trackedThreadIds.Contains(key)) continue;
                            bucket = new GroupBucket(hit.ChannelId, hit.ChannelName, hit.IsDirect,
                                PriorityChannels.Matches(hit.ChannelName, config), hit.Permalink);
                            grouped[key] = bucket;
                        }
                        if (seenKeys.Add($"{hit.ChannelId}:{hit.Ts}"))
                            bucket.AddHit(hit);
                    }
                }
            }
            catch (WorkConnectionException) { }
        }
    }

    private static IEnumerable<RawSlackHit> ExtractHitsWithContext(JsonElement match)
    {
        if (!match.TryGetProperty("channel", out var channelObj) || channelObj.ValueKind != JsonValueKind.Object)
            yield break;
        var channelId = Str(channelObj, "id");
        if (string.IsNullOrWhiteSpace(channelId)) yield break;
        var channelName = Str(channelObj, "name");
        bool isIm = Bool(channelObj, "is_im") || channelId.StartsWith('D');
        bool isMpim = Bool(channelObj, "is_mpim") || channelName.StartsWith("mpdm-", StringComparison.OrdinalIgnoreCase);
        bool isDirect = isIm || isMpim;
        var permalink = Str(match, "permalink");
        var threadTs = ExtractThreadTs(permalink);

        // Note: Slack search's previous/next context objects are channel-timeline neighbors, not guaranteed members
        // of `match`'s thread. Pass `null` fallback threadTs so neighbors only join a thread when they carry `thread_ts`.
        foreach (var ctxProp in new[] { "previous_2", "previous" })
        {
            if (match.TryGetProperty(ctxProp, out var prev) && prev.ValueKind == JsonValueKind.Object)
            {
                if (ParseHit(prev, channelId, channelName, isDirect, null, null) is { } prevHit)
                    yield return prevHit;
            }
        }
        if (ParseHit(match, channelId, channelName, isDirect, threadTs, permalink) is { } mainHit)
            yield return mainHit;
        foreach (var ctxProp in new[] { "next", "next_2" })
        {
            if (match.TryGetProperty(ctxProp, out var nxt) && nxt.ValueKind == JsonValueKind.Object)
            {
                if (ParseHit(nxt, channelId, channelName, isDirect, null, null) is { } nextHit)
                    yield return nextHit;
            }
        }
    }

    internal static RawSlackHit? ParseHit(
        JsonElement el,
        string channelId,
        string channelName,
        bool isDirect,
        string? threadTs,
        string? permalink)
    {
        var ts = Str(el, "ts");
        var rawText = Str(el, "text").Trim();
        if (string.IsNullOrWhiteSpace(ts)) return null;
        if (!TryParseSlackTs(ts, out var sentAt)) return null;

        var subtype = Str(el, "subtype");
        if (subtype is "channel_join" or "channel_leave" or "group_join" or "group_leave") return null;

        // Separate Slack > blockquotes and shared/forwarded attachments from the sender's own words!
        var ownLines = new List<string>();
        var quotedLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(rawText))
        {
            foreach (var line in rawText.Replace("\r\n", "\n").Split('\n'))
            {
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("&gt;", StringComparison.Ordinal) || trimmed.StartsWith('>'))
                    quotedLines.Add(trimmed.TrimStart('>').Replace("&gt;", "").Trim());
                else
                    ownLines.Add(line);
            }
        }

        if (el.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
        {
            foreach (var att in attachments.EnumerateArray())
            {
                bool isForwarded = Bool(att, "is_share") || Bool(att, "is_msg_unfurl") ||
                                   Str(att, "from_url").Contains(".slack.com/archives/", StringComparison.OrdinalIgnoreCase);
                var attAuthor = Str(att, "author_name");
                if (string.IsNullOrWhiteSpace(attAuthor)) attAuthor = Str(att, "author_subname");
                var attText = Str(att, "text");
                if (string.IsNullOrWhiteSpace(attText)) attText = Str(att, "fallback");
                if (string.IsNullOrWhiteSpace(attText)) continue;

                if (isForwarded || !string.IsNullOrWhiteSpace(attAuthor))
                {
                    var prefix = string.IsNullOrWhiteSpace(attAuthor) ? "" : $"from {attAuthor}: ";
                    quotedLines.Add(prefix + attText.Trim());
                }
                else if (ownLines.Count == 0)
                {
                    // Alert bot attachments (e.g. Cloud Monitoring / Sentry / PagerDuty cards in #alerts)
                    ownLines.Add(attText.Trim());
                }
            }
        }

        var ownText = string.Join("\n", ownLines).Trim();
        var forwardedBlock = quotedLines.Count > 0 ? string.Join("\n", quotedLines).Trim() : null;
        if (string.IsNullOrWhiteSpace(ownText) && string.IsNullOrWhiteSpace(forwardedBlock))
            return null;

        bool isPureForward = !string.IsNullOrWhiteSpace(forwardedBlock) &&
                             (string.IsNullOrWhiteSpace(ownText) || FyiOnlyComment.IsMatch(ownText));

        var userId = Str(el, "user");
        var username = Str(el, "username");
        bool isBot = subtype == "bot_message" || string.IsNullOrWhiteSpace(userId) || Str(el, "bot_id").Length > 0;
        if (string.IsNullOrWhiteSpace(userId)) userId = string.IsNullOrWhiteSpace(username) ? "bot" : $"bot:{username}";

        var hitThread = Str(el, "thread_ts");
        if (string.IsNullOrWhiteSpace(hitThread)) hitThread = threadTs ?? "";

        return new RawSlackHit(channelId, channelName, isDirect, ts, hitThread, userId, username, isBot,
            ownText, forwardedBlock, isPureForward, permalink, sentAt);
    }

    private static string? ExtractThreadTs(string? permalink)
    {
        if (string.IsNullOrWhiteSpace(permalink) || !Uri.TryCreate(permalink, UriKind.Absolute, out var uri))
            return null;
        var parsed = QueryHelpers.ParseQuery(uri.Query);
        return parsed.TryGetValue("thread_ts", out var val) && val.Count > 0 ? val[0] : null;
    }

    private static bool TryParseSlackTs(string ts, out DateTimeOffset sentAt)
    {
        sentAt = default;
        if (!double.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            seconds is <= 1_000_000_000 or > 10_000_000_000)
            return false;
        sentAt = DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
        return true;
    }

    private async Task<(string UserId, string? FirstName)> ResolveIdentityAsync(string token, CancellationToken ct)
    {
        using var auth = await GetSlackJsonAsync(token, ApiBase + "auth.test", ct);
        var userId = Str(auth.RootElement, "user_id");
        var configuredUser = config["WORK_SLACK_USER_ID"]?.Trim();
        if (!string.IsNullOrEmpty(configuredUser) && !string.Equals(configuredUser, userId, StringComparison.Ordinal))
            throw new WorkConnectionException(409, "Reconnect Slack with the configured workspace user.");
        if (string.IsNullOrEmpty(userId))
            throw new WorkConnectionException(502, "Slack did not return the authenticated user.");

        var userName = Str(auth.RootElement, "user");
        string? firstName = null;
        try
        {
            var infoUrl = QueryHelpers.AddQueryString(ApiBase + "users.info", "user", userId);
            using var info = await GetSlackJsonAsync(token, infoUrl, ct);
            if (info.RootElement.TryGetProperty("user", out var userObj))
            {
                var realName = Str(userObj, "real_name");
                if (string.IsNullOrWhiteSpace(realName) && userObj.TryGetProperty("profile", out var profile))
                    realName = Str(profile, "real_name");
                if (!string.IsNullOrWhiteSpace(realName))
                    firstName = realName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            }
        }
        catch { }

        if (string.IsNullOrWhiteSpace(firstName))
        {
            var fallback = !string.IsNullOrWhiteSpace(userName) ? userName : config["WORK_GMAIL_ACCOUNT"]?.Split('@')[0];
            if (!string.IsNullOrWhiteSpace(fallback))
                firstName = fallback.Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        return (userId, firstName);
    }

    private async Task<string> ResolveUserNameAsync(
        string token,
        string userId,
        string? fallbackUsername,
        Dictionary<string, string> cache,
        CancellationToken ct)
    {
        if (cache.TryGetValue(userId, out var cached)) return cached;
        if (!string.IsNullOrWhiteSpace(fallbackUsername))
        {
            cache[userId] = fallbackUsername;
            return fallbackUsername;
        }
        if (userId.StartsWith("bot:", StringComparison.Ordinal))
        {
            var botLabel = userId[4..];
            cache[userId] = botLabel;
            return botLabel;
        }
        string resolved = userId;
        try
        {
            var infoUrl = QueryHelpers.AddQueryString(ApiBase + "users.info", "user", userId);
            using var info = await GetSlackJsonAsync(token, infoUrl, ct);
            if (info.RootElement.TryGetProperty("user", out var userObj))
            {
                var display = userObj.TryGetProperty("profile", out var p) ? Str(p, "display_name") : "";
                var real = Str(userObj, "real_name");
                var name = Str(userObj, "name");
                resolved = !string.IsNullOrWhiteSpace(real) ? real : !string.IsNullOrWhiteSpace(display) ? display : !string.IsNullOrWhiteSpace(name) ? name : userId;
            }
        }
        catch { }
        cache[userId] = resolved;
        return resolved;
    }

    private async Task<string> HumanizeMentionsAsync(
        string token,
        string raw,
        string ownerId,
        Dictionary<string, string> userNames,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var matches = Regex.Matches(raw, @"<@(U[A-Z0-9]+)(?:\|([^>]+))?>");
        var text = raw;
        foreach (Match m in matches)
        {
            var id = m.Groups[1].Value;
            if (id == ownerId)
            {
                text = text.Replace(m.Value, "@YOU(Owner)", StringComparison.Ordinal);
            }
            else
            {
                var inline = m.Groups[2].Success ? m.Groups[2].Value : null;
                var name = await ResolveUserNameAsync(token, id, inline, userNames, ct);
                text = text.Replace(m.Value, $"@Teammate({name})", StringComparison.Ordinal);
            }
        }
        return StripSlackFormatting(text);
    }

    private static string StripSlackFormatting(string text)
    {
        var cleaned = Regex.Replace(text, @"<(https?://[^|>]+)\|([^>]+)>", "$2 ($1)");
        cleaned = Regex.Replace(cleaned, @"<(https?://[^>]+)>", "$1");
        cleaned = Regex.Replace(cleaned, @"<#[A-Z0-9]+\|([^>]+)>", "#$1");
        return cleaned.Trim();
    }

    private async Task<JsonDocument> GetSlackJsonAsync(string token, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await client.SendAsync(req, ct);
        if ((int)res.StatusCode == 429)
            throw new WorkConnectionException(429, "Slack rate-limited this check. Will retry on next window.");
        if (!res.IsSuccessStatusCode)
            throw new WorkConnectionException((int)res.StatusCode is 401 or 403 ? 409 : 502, "Slack could not be read.");
        var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!Bool(doc.RootElement, "ok"))
        {
            doc.Dispose();
            throw new WorkConnectionException(502, "Slack returned an API error.");
        }
        return doc;
    }

    private static string Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False && v.GetBoolean();

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    internal sealed record RawSlackHit(
        string ChannelId,
        string ChannelName,
        bool IsDirect,
        string Ts,
        string ThreadTs,
        string UserId,
        string? Username,
        bool IsBot,
        string OwnText,
        string? ForwardedBlock,
        bool IsPureForward,
        string? Permalink,
        DateTimeOffset SentAt);

    private sealed class GroupBucket(string channelId, string channelName, bool isDirect, bool priorityChannel, string? defaultUrl)
    {
        public string ChannelId { get; } = channelId;
        public string ChannelName { get; } = channelName;
        public bool IsDirect { get; } = isDirect;
        public bool PriorityChannel { get; } = priorityChannel;
        public string? DefaultUrl { get; set; } = defaultUrl;
        public List<RawSlackHit> Hits { get; } = [];

        public void AddHit(RawSlackHit hit)
        {
            if (DefaultUrl == null && !string.IsNullOrWhiteSpace(hit.Permalink))
                DefaultUrl = hit.Permalink;
            if (!Hits.Any(h => h.Ts == hit.Ts))
                Hits.Add(hit);
        }
    }
}
