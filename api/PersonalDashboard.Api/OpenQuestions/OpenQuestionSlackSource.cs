using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

/// <summary>
/// Workspace-wide Slack delta & morning reader for small-company teams.
/// Scans 1:1 DMs, Group DMs (mpim), @mentions, participated threads, and all joined channels
/// (giving #tech, #testing, #stability, and #alerts priority coverage without requiring @tags).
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

    public sealed record ReadResult(
        List<CandidateConversation> Conversations,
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
        // Slack search 'after:' takes the day before in UTC so no timezone boundary messages are missed.
        var afterDate = sinceUtc.UtcDateTime.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var rawHits = new List<RawSlackHit>();
        var seenMsgKeys = new HashSet<string>(StringComparer.Ordinal);

        // 1. Workspace-wide recent messages across public/private channels, 1:1 DMs, and Group DMs.
        await CollectSearchAsync(accessToken, $"after:{afterDate}", maxPages, sinceUtc, seenMsgKeys, rawHits, ct);

        // 2. Explicit owner-mention safety net so high-volume channel bursts never push @mentions off page limits.
        await CollectSearchAsync(accessToken, $"<@{ownerId}> after:{afterDate}", 2, sinceUtc, seenMsgKeys, rawHits, ct);

        // 3. Plain-name safety net when we know the owner's first name (e.g. "Michael, thoughts on this?").
        if (!string.IsNullOrWhiteSpace(ownerName) && ownerName.Length >= 3)
            await CollectSearchAsync(accessToken, $"\"{ownerName}\" after:{afterDate}", 1, sinceUtc, seenMsgKeys, rawHits, ct);

        var userNames = new Dictionary<string, string>(StringComparer.Ordinal) { [ownerId] = "You" };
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

        // Also re-check channels for any currently open Slack questions so replies posted in threads are picked up.
        foreach (var openThreadId in trackedThreadIds.Take(10))
        {
            if (grouped.ContainsKey(openThreadId)) continue;
            var parts = openThreadId.Split(':', 3);
            if (parts.Length < 2) continue;
            var channelId = parts[1];
            if (string.IsNullOrWhiteSpace(channelId)) continue;
            await CollectChannelTailAsync(accessToken, channelId, openThreadId, sinceUtc.AddDays(-7), seenMsgKeys, grouped, ct);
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

            // Determine whether this conversation warrants inspection:
            // - Any 1:1 DM or Group DM (mpim)
            // - Any priority channel (#tech, #testing, #stability, #alerts)
            // - Any thread already tracked as an open question
            // - Any channel thread where the owner posted, was @mentioned, named, or a human question/review/alert was raised
            bool ownerParticipated = ordered.Any(h => h.UserId == ownerId);
            bool mentionsOwner = ordered.Any(h => h.UserId != ownerId &&
                (h.Text.Contains($"<@{ownerId}>", StringComparison.Ordinal) ||
                 (!string.IsNullOrWhiteSpace(ownerName) && Regex.IsMatch(h.Text, $@"\b{Regex.Escape(ownerName)}\b", RegexOptions.IgnoreCase))));
            bool hasNonOwnerCandidate = ordered.Any(h => h.UserId != ownerId && !IsSkippableBot(h, bucket.PriorityChannel));
            bool tracked = trackedThreadIds.Contains(threadKey);

            if (!hasNonOwnerCandidate && !tracked) continue;
            if (!bucket.IsDirect && !bucket.PriorityChannel && !mentionsOwner && !ownerParticipated && !tracked)
            {
                // Still keep general small-company channels when someone posts a clear question, PR link, or help request!
                bool looksLikeTeamQuestion = ordered.Any(h => h.UserId != ownerId && !h.IsBot &&
                    (h.Text.Contains('?') ||
                     Regex.IsMatch(h.Text, @"\b(?:anyone|somebody|someone|thoughts|ideas|can we|should we|could someone|blocking|blocked|review|pull/\d+|pr\s*#?\d+)\b",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)));
                if (!looksLikeTeamQuestion) continue;
            }

            // Keep up to 18 chronological turns (preserving the opening ask + latest replies, never clipping the first message!).
            var selectedHits = ordered.Count <= 18
                ? ordered
                : ordered.Take(6).Concat(ordered.Skip(ordered.Count - 12)).DistinctBy(h => h.Ts).ToList();

            var turns = new List<CandidateTurn>(selectedHits.Count);
            foreach (var h in selectedHits)
            {
                bool isOwner = h.UserId == ownerId;
                string sender = isOwner ? "You" : await ResolveUserNameAsync(accessToken, h.UserId, h.Username, userNames, ct);
                var cleanText = await HumanizeMentionsAsync(accessToken, h.Text, userNames, ct);
                if (string.IsNullOrWhiteSpace(cleanText)) continue;
                turns.Add(new CandidateTurn(
                    h.Ts,
                    sender,
                    h.UserId,
                    isOwner,
                    h.SentAt,
                    Clip(cleanText, 1200),
                    string.IsNullOrWhiteSpace(h.Permalink) ? bucket.DefaultUrl : h.Permalink));
            }
            if (turns.Count == 0) continue;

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

        return new ReadResult(conversations, maxSeen, rawHits.Count, ownerId);
    }

    private bool IsSkippableBot(RawSlackHit hit, bool priorityChannel)
    {
        if (!hit.IsBot) return false;
        if (UnactionableBotNotice.IsMatch(hit.Text)) return true;
        // In #stability and #alerts, keep production/staging failure alerts!
        if (priorityChannel && Regex.IsMatch(hit.Text, @"\b(?:error|fail(?:ed|ure)?|alert|incident|5\d\d|down|timeout|degraded|critical|rollback|crash)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;
        if (PureNoiseBot.IsMatch(hit.Username ?? "")) return true;
        return !hit.Text.Contains('?');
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
                    // Keep context turns up to 7 days back so thread chronology stays coherent.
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
        string threadKey,
        DateTimeOffset cutoff,
        HashSet<string> seenKeys,
        Dictionary<string, GroupBucket> grouped,
        CancellationToken ct)
    {
        var afterDate = cutoff.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var url = QueryHelpers.AddQueryString(ApiBase + "search.messages", new Dictionary<string, string?>
        {
            ["query"] = $"in:{channelId} after:{afterDate}",
            ["sort"] = "timestamp",
            ["sort_dir"] = "desc",
            ["count"] = "25",
            ["page"] = "1",
        });
        try
        {
            using var doc = await GetSlackJsonAsync(token, url, ct);
            if (!doc.RootElement.TryGetProperty("messages", out var messagesObj) ||
                !messagesObj.TryGetProperty("matches", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return;
            foreach (var match in arr.EnumerateArray())
            {
                foreach (var hit in ExtractHitsWithContext(match))
                {
                    var root = string.IsNullOrEmpty(hit.ThreadTs) ? hit.Ts : hit.ThreadTs;
                    var key = hit.IsDirect && string.IsNullOrEmpty(hit.ThreadTs)
                        ? $"dm:{hit.ChannelId}"
                        : $"th:{hit.ChannelId}:{root}";
                    if (key != threadKey) continue;
                    if (!grouped.TryGetValue(threadKey, out var bucket))
                    {
                        bucket = new GroupBucket(hit.ChannelId, hit.ChannelName, hit.IsDirect,
                            PriorityChannels.Matches(hit.ChannelName, config), hit.Permalink);
                        grouped[threadKey] = bucket;
                    }
                    if (seenKeys.Add($"{hit.ChannelId}:{hit.Ts}"))
                        bucket.AddHit(hit);
                }
            }
        }
        catch (WorkConnectionException) { }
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

        foreach (var ctxProp in new[] { "previous_2", "previous" })
        {
            if (match.TryGetProperty(ctxProp, out var prev) && prev.ValueKind == JsonValueKind.Object)
            {
                if (ParseHit(prev, channelId, channelName, isDirect, threadTs, null) is { } prevHit)
                    yield return prevHit;
            }
        }
        if (ParseHit(match, channelId, channelName, isDirect, threadTs, permalink) is { } mainHit)
            yield return mainHit;
        foreach (var ctxProp in new[] { "next", "next_2" })
        {
            if (match.TryGetProperty(ctxProp, out var nxt) && nxt.ValueKind == JsonValueKind.Object)
            {
                if (ParseHit(nxt, channelId, channelName, isDirect, threadTs, null) is { } nextHit)
                    yield return nextHit;
            }
        }
    }

    private static RawSlackHit? ParseHit(
        JsonElement el,
        string channelId,
        string channelName,
        bool isDirect,
        string? threadTs,
        string? permalink)
    {
        var ts = Str(el, "ts");
        var text = Str(el, "text").Trim();
        if (string.IsNullOrWhiteSpace(ts) || string.IsNullOrWhiteSpace(text)) return null;
        if (!TryParseSlackTs(ts, out var sentAt)) return null;

        var subtype = Str(el, "subtype");
        if (subtype is "channel_join" or "channel_leave" or "group_join" or "group_leave") return null;

        var userId = Str(el, "user");
        var username = Str(el, "username");
        bool isBot = subtype == "bot_message" || string.IsNullOrWhiteSpace(userId) || Str(el, "bot_id").Length > 0;
        if (string.IsNullOrWhiteSpace(userId)) userId = string.IsNullOrWhiteSpace(username) ? "bot" : $"bot:{username}";

        var hitThread = Str(el, "thread_ts");
        if (string.IsNullOrWhiteSpace(hitThread)) hitThread = threadTs ?? "";

        return new RawSlackHit(channelId, channelName, isDirect, ts, hitThread, userId, username, isBot, text, permalink, sentAt);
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
        catch { /* users:read may not be granted on minimal search tokens; fall back to auth.test user or email */ }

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
        Dictionary<string, string> userNames,
        CancellationToken ct)
    {
        var matches = Regex.Matches(raw, @"<@(U[A-Z0-9]+)(?:\|([^>]+))?>");
        if (matches.Count == 0) return StripSlackFormatting(raw);

        var text = raw;
        foreach (Match m in matches)
        {
            var id = m.Groups[1].Value;
            var inline = m.Groups[2].Success ? m.Groups[2].Value : null;
            var name = await ResolveUserNameAsync(token, id, inline, userNames, ct);
            text = text.Replace(m.Value, $"@{name}", StringComparison.Ordinal);
        }
        return StripSlackFormatting(text);
    }

    private static string StripSlackFormatting(string text)
    {
        // <https://example.com|label> -> label (https://example.com)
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

    private sealed record RawSlackHit(
        string ChannelId,
        string ChannelName,
        bool IsDirect,
        string Ts,
        string ThreadTs,
        string UserId,
        string? Username,
        bool IsBot,
        string Text,
        string? Permalink,
        DateTimeOffset SentAt);

    private sealed class GroupBucket(string channelId, string channelName, bool isDirect, bool priorityChannel, string? defaultUrl)
    {
        public string ChannelId { get; } = channelId;
        public string ChannelName { get; } = channelName;
        public bool IsDirect { get; } = isDirect;
        public bool PriorityChannel { get; set; } = priorityChannel;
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
