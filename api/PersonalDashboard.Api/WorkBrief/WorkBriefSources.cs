using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace PersonalDashboard.Api.WorkBrief;

// Only the key and excerpt go to the model. The server owns every destination shown in the UI.
internal sealed record BriefEvidence(string Key, string Provider, string Excerpt, [property: JsonIgnore] BriefSource Link)
{
    [JsonIgnore] public string TrackerHints { get; init; } = "";
    [JsonIgnore] public IReadOnlyDictionary<string, QuestionPointer> VerifiedSlackReplies { get; init; } = new Dictionary<string, QuestionPointer>();
    public BriefConversation? Conversation { get; init; }
    public IReadOnlyList<BriefDirectStatement> DirectStatements { get; init; } = [];

    internal static string KeyFor(string provider, string sourceId)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{provider}:{sourceId}"));
        return $"wb_{Convert.ToHexStringLower(digest.AsSpan(0, 12))}";
    }
    public static BriefEvidence Create(string provider, string sourceId, string excerpt, BriefSource link) =>
        new(KeyFor(provider, sourceId), provider, excerpt, link);
}

internal sealed partial class WorkBriefSources(HttpClient client, IConfiguration config)
{
    private const int GmailThreads = 20;
    private const int SlackMatches = 20;
    private const int MaxTrackerHints = 20;
    private const string Gmail = "https://gmail.googleapis.com/gmail/v1/users/me/threads";
    private const string GitHubRepository = @"[a-z0-9][a-z0-9-]{0,38}/[a-z0-9._-]{1,100}";
    private static readonly Regex GitHubSubject = new(
        @"^(?:Re:\s*)*\[(?<repo>" + GitHubRepository + @")\]\s+.+\s+\((?<type>PR|Issue) #(?<number>[1-9][0-9]{0,9})\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Keep only the work-item identity. Provider links often carry tracking queries or comment fragments.
    private static readonly Regex TrackerUrl = new(
        @"^https://(?:github\.com/" + GitHubRepository + @"/(?:pull|issues)/[1-9][0-9]{0,9}|[a-z0-9][a-z0-9-]{0,62}\.atlassian\.net/browse/[a-z][a-z0-9_]{0,30}-[1-9][0-9]{0,9})/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<List<BriefEvidence>> GmailAsync(string token, DateTimeOffset since, List<string> warnings, CancellationToken ct)
    {
        var account = config["WORK_GMAIL_ACCOUNT"]!;
        var query = $"after:{since.ToUnixTimeSeconds()} {{in:inbox in:sent}} -in:trash -in:spam -in:drafts -category:promotions -category:social";
        async Task<string[]> ListIds(string filter, int limit)
        {
            using var request = Authorized(HttpMethod.Get,
                $"{Gmail}?q={Uri.EscapeDataString(filter)}&maxResults={limit}&fields=threads(id)", token);
            using var result = await FetchAsync(request, ct);
            return result.RootElement.Array("threads").Select(t => t.Str("id"))
                .Where(id => id.Length is > 0 and <= 64 && id.All(char.IsAsciiHexDigit)).Distinct().Take(limit).ToArray();
        }
        // Reserve room for direct conversations when automated inbox traffic is busiest. The broad list
        // still discovers owner commitments, copied mail and tracker notifications within the same detail budget.
        var broad = await ListIds(query, GmailThreads);
        var direct = Array.Empty<string>();
        if (broad.Length == GmailThreads)
        {
            try { direct = await ListIds(query + " {to:me from:me} -category:updates -from:notifications@github.com -from:noreply", 12); }
            catch (Exception ex) when (IsReadFailure(ex, ct)) { warnings.Add("The additional direct Gmail search could not be checked."); }
        }
        var ids = direct.Concat(broad).Distinct().Take(GmailThreads).ToList();
        var evidence = new List<BriefEvidence>();
        var unavailable = 0;
        async Task<(BriefEvidence? Evidence, bool Failed)> Read(string id)
        {
            try { return (await ReadThreadAsync(token, account, id, ct), false); }
            catch (Exception ex) when (IsReadFailure(ex, ct)) { return (null, true); }
        }
        foreach (var group in ids.Chunk(4))
        {
            var threads = await Task.WhenAll(group.Select(Read));
            evidence.AddRange(threads.Select(t => t.Evidence).OfType<BriefEvidence>());
            unavailable += threads.Count(t => t.Failed);
        }
        if (unavailable > 0 && unavailable == ids.Count) throw new HttpRequestException("Gmail threads unavailable.");
        if (unavailable > 0) warnings.Add("Some Gmail threads could not be checked.");
        return evidence;
    }

    private async Task<BriefEvidence?> ReadThreadAsync(string token, string account, string id, CancellationToken ct)
    {
        using var thread = await FetchMailThreadAsync(token, id, metadataOnly: false, ct);
        if (thread == null) return null;
        var messages = ThreadMessages(thread);
        var lines = new List<string>();
        var turns = new List<MessageTurn>();
        var trackerHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string subject = "";
        foreach (var message in messages.TakeLast(6))
        {
            var turn = MailTurn(account, id, message, trackerHints, out subject);
            turns.Add(turn);
            var date = FormatTime((long)turn.Time / 1000);
            lines.Add($"{date} · {(turn.Automated ? "automated · " : "")}{turn.Actor}: {turn.Text}");
        }
        if (lines.Count == 0) return null;
        return BriefEvidence.Create("Gmail", id, subject + "\n" + string.Join('\n', lines), MailLink(account, id, subject))
            with { TrackerHints = string.Join('\n', trackerHints),
                Conversation = ConversationFacts(turns, messages.Length > 6), DirectStatements = EligibleStatements(turns) };
    }

    private async Task<JsonDocument?> FetchMailThreadAsync(string token, string id, bool metadataOnly, CancellationToken ct)
    {
        // Fetch the thread's inline text alternatives, including sent replies, in one request.
        // Attachment IDs are never dereferenced; the renderer excludes attachment and forwarded-file parts.
        const string part = "mimeType,filename,body(data)";
        var fields = metadataOnly ? "messages(id,internalDate,labelIds,payload(headers))" :
            $"messages(id,internalDate,labelIds,snippet,payload(headers,{part},parts({part},parts({part}))))";
        using var request = Authorized(HttpMethod.Get,
            $"{Gmail}/{id}?format={(metadataOnly ? "metadata" : "full")}&fields={Uri.EscapeDataString(fields)}", token);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null; // deleted since the list request
        response.EnsureSuccessStatusCode();
        return await ReadDocumentAsync(response, ct);
    }

    private static JsonElement[] ThreadMessages(JsonDocument thread) => thread.RootElement.GetProperty("messages").EnumerateArray()
        .Where(m => !m.Array("labelIds").Any(l => l.GetString() is "DRAFT" or "TRASH" or "SPAM"))
        .OrderBy(m => ParseLong(m.Str("internalDate"))).ToArray();

    private static string MailHeader(JsonElement message, string name) => message.GetProperty("payload").Array("headers")
        .FirstOrDefault(h => name.Equals(h.Str("name"), StringComparison.OrdinalIgnoreCase)).Str("value");

    private static MessageTurn MailTurn(string account, string id, JsonElement message, HashSet<string> trackerHints, out string subject)
    {
        string Header(string name) => MailHeader(message, name);
        var rawSubject = Header("Subject");
        subject = Clip(rawSubject, 160);
        var notification = GitHubSubject.Match(Clip(rawSubject, 800));
        if (trackerHints.Count < MaxTrackerHints && notification.Success)
        {
            var kind = notification.Groups["type"].Value.Equals("PR", StringComparison.OrdinalIgnoreCase) ? "pull" : "issues";
            trackerHints.Add($"https://github.com/{notification.Groups["repo"].Value}/{kind}/{notification.Groups["number"].Value}");
        }
        var mine = message.Array("labelIds").Any(l => l.GetString() == "SENT") || Addresses(Header("From")).Any(a => a.Address.Equals(account, StringComparison.OrdinalIgnoreCase));
        var from = mine ? "You" : SenderName(Header("From"));
        var automated = AutomatedMail(Header);
        var text = GmailExcerpt(message, trackerHints);
        var audience = MailAudience(Header, account, mine);
        var directed = audience == "direct" || audience is "group" or "copied" && AddressesOwnerByName(text, account);
        var messageId = message.Str("id");
        if (messageId.Length == 0) messageId = message.Str("internalDate") + ":" + text;
        var key = BriefEvidence.KeyFor("Gmail statement", $"{id}:{messageId}");
        var time = ParseLong(message.Str("internalDate"));
        return new MessageTurn(time, from, text, mine, automated, audience, directed, key) {
            Pointer = !mine && !automated && directed && time is > 0 and < 253402300800000 && message.Str("id") is { Length: > 0 and <= 128 } sourceId
                ? new QuestionPointer("Gmail", id, sourceId, time) : null
        };
    }

    private static BriefSource MailLink(string account, string id, string subject) =>
        new(subject.Length > 0 ? $"Gmail · {subject}" : "Gmail thread",
            $"https://mail.google.com/mail/u/?authuser={Uri.EscapeDataString(account)}#all/{id}");

    private static string GmailExcerpt(JsonElement message, HashSet<string> trackerHints)
    {
        static IEnumerable<JsonElement> TextParts(JsonElement part)
        {
            if (part.Str("filename").Length != 0) yield break;
            var mime = part.Str("mimeType");
            if (mime is "text/plain" or "text/html") yield return part;
            else if (mime.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
                foreach (var child in part.Array("parts").SelectMany(TextParts)) yield return child;
        }
        var excerpt = "";
        var readBody = false;
        foreach (var part in TextParts(message.GetProperty("payload")).OrderBy(p => p.Str("mimeType") != "text/plain"))
        {
            if (!part.TryGetProperty("body", out var body) || body.Str("data") is not { Length: > 0 } encoded) continue;
            string text;
            try { text = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(Clip(encoded, 16_384))); }
            catch (FormatException) { continue; }
            readBody |= !string.IsNullOrWhiteSpace(text);
            if (part.Str("mimeType") == "text/html")
            {
                text = Regex.Split(text, @"<blockquote\b|<div[^>]*\bclass=[""']gmail_quote", RegexOptions.IgnoreCase)[0];
                text = Regex.Replace(text, @"<(head|style|script)\b[^>]*>.*?</\1>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                text = Regex.Replace(text, @"<br\b[^>]*>|</(?:div|p|li)>", "\n", RegexOptions.IgnoreCase);
                // Plain-text alternatives may omit the destination of "View pull request". Read
                // anchor destinations from the HTML alternative without adding them to the model excerpt.
                if (trackerHints.Count < MaxTrackerHints)
                {
                    var annotated = Regex.Replace(text, @"<a\s[^>]*>", TrackerAnchor, RegexOptions.IgnoreCase);
                    CollectTrackerUrls(UnquotedText(HtmlText(annotated)), trackerHints);
                }
                text = HtmlText(text);
            }
            else CollectTrackerUrls(UnquotedText(text), trackerHints);
            if (excerpt.Length == 0) excerpt = Clip(UnquotedText(text), 1300);
        }
        return readBody ? excerpt : Clip(UnquotedText(WebUtility.HtmlDecode(message.Str("snippet"))), 600);
    }

    private static string HtmlText(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " "));

    private static string UnquotedText(string text)
    {
        var original = Regex.Split(text.Replace("\r", ""), @"(?:^|\n)[ \t]*(?:On [^\n]{1,250} wrote:|From:\s|(?:-{2,}\s*(?:Original Message|Forwarded message))|Begin forwarded message:|>)", RegexOptions.IgnoreCase)[0];
        return Regex.Replace(original, @"\s+", " ").Trim();
    }

    private static string TrackerAnchor(Match tag)
    {
        // Tokenize attributes so data-href and text inside another quoted attribute are ignored.
        foreach (Match attribute in Regex.Matches(tag.Value, """\s+(?<name>[^\s=/>]+)(?:\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+)))?"""))
        {
            if (!attribute.Groups["name"].Value.Equals("href", StringComparison.OrdinalIgnoreCase)) continue;
            var url = CanonicalTrackerUrl(WebUtility.HtmlDecode(attribute.Groups["value"].Value));
            return url is null ? " " : $" {url} ";
        }
        return " ";
    }

    private static string? CanonicalTrackerUrl(string value)
    {
        var path = value.Split(['?', '#'], 2)[0].TrimEnd('/');
        return TrackerUrl.IsMatch(path) ? path : null;
    }

    private static void CollectTrackerUrls(string text, HashSet<string> hints)
    {
        foreach (Match candidate in Regex.Matches(text, """(?<![\w/=])https://[^\s<>"'|]+""", RegexOptions.IgnoreCase))
        {
            if (hints.Count >= MaxTrackerHints) break;
            var url = CanonicalTrackerUrl(candidate.Value.TrimEnd('.', ',', ';', ')', ']'));
            if (url is not null) hints.Add(url);
        }
    }

    private async Task<(string User, string Team)> SlackIdentityAsync(string token, CancellationToken ct)
    {
        using var check = Authorized(HttpMethod.Post, "https://slack.com/api/auth.test", token);
        using var account = await FetchAsync(check, ct);
        var auth = account.RootElement;
        var user = auth.Str("user_id");
        var team = auth.Str("team_id");
        var expectedUser = config["WORK_SLACK_USER_ID"]?.Trim();
        if (!SlackOk(auth) || !Regex.IsMatch(user, @"^[UW][A-Z0-9]+$") || team != config["WORK_SLACK_TEAM_ID"]?.Trim() ||
            (!string.IsNullOrEmpty(expectedUser) && user != expectedUser))
            throw new HttpRequestException("Slack identity unavailable.");
        return (user, team);
    }

    public async Task<List<BriefEvidence>> SlackAsync(string token, DateTimeOffset since, List<string> warnings, CancellationToken ct,
        DateTimeOffset? hydrateChannelThreadsThrough = null)
    {
        var (user, team) = await SlackIdentityAsync(token, ct);
        var result = new List<SlackHit>();
        var failed = new List<string>();
        foreach (var mentions in new[] { false, true })
        {
            try
            {
                var page = await SlackDiscoveryPageAsync(token, user, team, mentions, since.ToUnixTimeSeconds(), null, null, SlackMatches, ct);
                result.AddRange(page.Hits);
            }
            catch (Exception ex) when (IsReadFailure(ex, ct)) { failed.Add(mentions ? "channel mentions" : "direct messages"); }
        }
        if (failed.Count == 2) throw new HttpRequestException("Slack search unavailable.");
        if (failed.Count == 1) warnings.Add($"Slack {failed[0]} could not be checked.");

        if (hydrateChannelThreadsThrough is { } nowTime)
            await HydrateRootChannelThreadRepliesAsync(token, user, team, since.ToUnixTimeSeconds(), nowTime.ToUnixTimeSeconds() + 1, result, ct);

        var replies = await RecentSlackRepliesAsync(result, warnings, ct);
        return SlackEvidence(result, replies).DistinctBy(e => e.Key).ToList();
    }

    private async Task HydrateRootChannelThreadRepliesAsync(string token, string user, string team, long sinceUnix,
        long beforeUnix, List<SlackHit> hits, CancellationToken ct)
    {
        var rootPostsByChannel = hits
            .Where(h => h.ChannelPost && h.Hit.Pointer != null && DirectWorkActions.IsIncomingRequest(h.Hit.Text) &&
                        !h.Turns.Any(t => t.IsOwner && t.SlackReplyPointer is { } p && ParseSlackTime(p.ConversationId.Split(':').Last()) == h.Hit.Time))
            .GroupBy(h => h.Scope.Split(':')[0], StringComparer.Ordinal)
            .Take(4)
            .ToList();

        foreach (var channelGroup in rootPostsByChannel)
        {
            var channel = channelGroup.Key;
            if (!Regex.IsMatch(channel, @"^[CG][A-Z0-9]+$")) continue;
            try
            {
                using var doc = await SlackSearchAsync(token, new Dictionary<string, object>
                {
                    ["query"] = $"from:<@{user}> in:<#{channel}>",
                    ["channel_types"] = new[] { "mpim", "private_channel", "public_channel" },
                    ["after"] = sinceUnix,
                    ["before"] = beforeUnix,
                    ["limit"] = SlackMatches,
                }, ct);

                foreach (var reply in doc.RootElement.GetProperty("results").Array("messages"))
                {
                    if (reply.Str("team_id") != team || reply.Str("channel_id") != channel ||
                        reply.Str("author_user_id") != user || SlackBot(reply))
                        continue;
                    var replyThread = SlackThread(reply);
                    var parentTime = ParseSlackTime(replyThread);
                    var replyTime = ParseSlackTime(reply.Str("message_ts"));
                    var text = Clip(reply.Str("content").Trim(), 1100);
                    if (parentTime <= 0 || replyTime <= parentTime || text.Length == 0) continue;

                    var canonicalTs = replyTime.ToString("0.################", CultureInfo.InvariantCulture);
                    var key = BriefEvidence.KeyFor("Slack statement", $"{team}:{channel}:{canonicalTs}");
                    var ownerTurn = new MessageTurn(replyTime, "You", text, true, false, "mentioned", false, key)
                    {
                        SlackReplyPointer = new("Slack", $"{team}:{channel}:{replyThread}", canonicalTs, replyTime)
                    };

                    foreach (var rootPost in channelGroup.Where(m => m.Hit.Time == parentTime))
                    {
                        if (rootPost.Turns.All(t => t.Key != ownerTurn.Key))
                            rootPost.Turns.Add(ownerTurn);
                    }
                }
            }
            catch (Exception ex) when (IsReadFailure(ex, ct)) { /* Non-fatal; existing sweep continues. */ }
        }
    }

    private sealed record SlackHit(string Scope, string Title, string Target, MessageTurn Hit, List<MessageTurn> Turns, bool ChannelPost);
    private sealed record SlackPage(List<SlackHit> Hits, long? OldestSecond, string Next, bool Limited, int Count);

    private async Task<SlackPage> SlackDiscoveryPageAsync(string token, string user, string team, bool mentions, long since,
        long? before, string? cursor, int limit, CancellationToken ct, string? exactRoom = null)
    {
        var parameters = new Dictionary<string, object> {
            ["query"] = mentions ? $"<@{user}>" : $"with:<@{user}>",
            ["channel_types"] = mentions ? new[] { "public_channel", "private_channel" } : new[] { "im", "mpim" },
            ["after"] = since, ["limit"] = limit
        };
        if (exactRoom != null)
        {
            parameters["query"] += $" in:<#{exactRoom}>";
            parameters["channel_types"] = exactRoom.StartsWith('D') ? new[] { "im" } : new[] { "mpim", "private_channel", "public_channel" };
        }
        if (before.HasValue) parameters["before"] = before.Value;
        if (!string.IsNullOrEmpty(cursor)) parameters["cursor"] = cursor;
        using var result = await SlackSearchAsync(token, parameters, ct);
        var root = result.RootElement;
        var meta = root.TryGetProperty("response_metadata", out var metadata) ? metadata : default;
        var matches = new List<SlackHit>();
        long? oldest = null;
        var scanned = 0;
        foreach (var hit in root.GetProperty("results").Array("messages").Take(limit))
        {
            scanned++;
            if (ParseSlackTime(hit.Str("message_ts")) is > 0 and var hitTime)
                oldest = Math.Min(oldest ?? long.MaxValue, (long)hitTime);
            // Enterprise installations can return results from multiple workspaces.
            if (hit.Str("team_id") != team || SlackBot(hit)) continue;
            var content = hit.Str("content");
            if (string.IsNullOrWhiteSpace(content) || (mentions && !content.Contains($"<@{user}>", StringComparison.Ordinal)
                && !content.Contains($"<@{user}|", StringComparison.Ordinal))) continue;
            var channel = hit.Str("channel_id");
            if (!Uri.TryCreate(hit.Str("permalink"), UriKind.Absolute, out var url) || url.Scheme != "https"
                || !url.IsDefaultPort || url.UserInfo.Length != 0 || !url.IdnHost.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase)
                || !Regex.IsMatch(channel, @"^[A-Z0-9]+$") || !Regex.IsMatch(url.AbsolutePath, $"^/archives/{channel}/p[0-9]+$")) continue;
            bool MentionsOwner(string text) => text.Contains($"<@{user}>", StringComparison.Ordinal) || text.Contains($"<@{user}|", StringComparison.Ordinal);
            var oneToOne = !mentions && channel.StartsWith('D');
            var title = mentions ? "Slack mention" : oneToOne ? "Slack DM" : "Slack group DM";
            var threadTs = SlackThread(hit, url);
            var threaded = threadTs.Length > 0;
            var target = url.GetLeftPart(UriPartial.Path);
            var scope = threaded ? $"{channel}:{threadTs}" : oneToOne ? channel : $"{channel}:{hit.Str("message_ts")}";
            MessageTurn Turn(string authorId, string name, string text, string ts, string parent)
            {
                var owner = authorId == user;
                var actor = owner ? "You" : Clip(name.Length > 0 ? name : authorId, 100);
                var directed = oneToOne || MentionsOwner(text);
                var audience = oneToOne ? "direct" : MentionsOwner(text) ? "mentioned" : "group";
                var time = ParseSlackTime(ts);
                var canonicalTs = time.ToString("0.################", CultureInfo.InvariantCulture);
                var key = BriefEvidence.KeyFor("Slack statement", $"{team}:{channel}:{canonicalTs}");
                return new(time, actor, Clip(text, 1100), owner, false, audience, directed, key) {
                    Pointer = time > 0 && !owner && directed && authorId.Length > 0
                        ? new("Slack", $"{team}:{channel}:{parent}", canonicalTs, time) : null,
                    SlackReplyPointer = time > 0 && owner
                        ? new("Slack", $"{team}:{channel}:{parent}", canonicalTs, time) : null
                };
            }
            var main = Turn(hit.Str("author_user_id"), hit.Str("author_name"), content, hit.Str("message_ts"), threadTs);
            if (main.Time <= 0) continue;
            var turns = new List<MessageTurn> { main };
            if (hit.TryGetProperty("context_messages", out var context))
            {
                foreach (var direction in new[] { "before", "after" })
                {
                    var nearby = context.Array(direction);
                    foreach (var line in direction == "before" ? nearby.TakeLast(2) : nearby.Take(3))
                    {
                        var parent = SlackThread(line);
                        if (SlackBot(line) || line.Str("team_id") is { Length: > 0 } otherTeam && otherTeam != team ||
                            line.Str("channel_id") is { Length: > 0 } otherChannel && otherChannel != channel ||
                            parent.Length > 0 && ParseSlackTime(parent) != (threaded ? ParseSlackTime(threadTs) : main.Time)) continue;
                        var authorId = line.Str("user_id");
                        var name = authorId == hit.Str("author_user_id") ? main.Actor : line.Str("author_name");
                        var turn = Turn(authorId, name, Clip(line.Str("text"), 550), line.Str("ts"), parent.Length > 0 ? parent : threadTs);
                        if (turn.Time > 0 && turn.Text.Length > 0) turns.Add(turn);
                    }
                }
            }
            matches.Add(new(scope, title, target, main, turns, !oneToOne && !threaded));
        }
        bool limited = root.Str("warning") == "search_page_limit_reached" ||
            meta.Array("warnings").Any(w => w.GetString() == "search_page_limit_reached") ||
            root.TryGetProperty("page_limit_reached", out var capped) && capped.ValueKind == JsonValueKind.True;
        return new(matches, oldest, meta.Str("next_cursor"), limited, scanned);
    }

    private static bool IsRootThreadReply(SlackHit hit, MessageTurn turn) =>
        hit.ChannelPost && turn.IsOwner && turn.SlackReplyPointer is { } p &&
        ParseSlackTime(p.ConversationId.Split(':').Last()) == hit.Hit.Time;

    private static List<BriefEvidence> SlackEvidence(List<SlackHit> matches, Dictionary<string, MessageTurn> replies)
    {
        return matches.GroupBy(m => m.Scope).Select(group => {
            var latest = group.MaxBy(m => m.Hit.Time)!;
            var covered = group.SelectMany(hit => hit.ChannelPost
                ? hit.Turns.Where(t => t.Key == hit.Hit.Key || IsRootThreadReply(hit, t))
                : hit.Turns).Select(t => t.Key).ToHashSet();
            var answered = replies.Where(kv => covered.Contains(kv.Key)).ToDictionary();
            // Prefer a search hit over incidental copies of it in neighbouring context.
            // In a channel only the targeted post and its verified or in-thread owner response belong in the brief.
            var context = group.Where(m => !m.ChannelPost).SelectMany(m => m.Turns)
                .Concat(group.Where(m => m.ChannelPost).SelectMany(m => m.Turns.Where(t => IsRootThreadReply(m, t))))
                .Concat(answered.Values);
            var turns = group.Select(m => m.Hit).Concat(context).DistinctBy(t => t.Time)
                .OrderBy(t => t.Time).TakeLast(8).ToList();
            var lines = turns.Select(t => $"{FormatTime((long)t.Time)} · {t.Actor}: {t.Text}");
            var label = latest.Hit.Actor.Length > 0 ? $"{latest.Title} · {latest.Hit.Actor}" : latest.Title;
            return BriefEvidence.Create("Slack", latest.Target, latest.Title + "\n" + string.Join('\n', lines),
                new BriefSource(label, latest.Target)) with {
                    Conversation = ConversationFacts(turns, true), DirectStatements = SlackStatements(turns, answered),
                    VerifiedSlackReplies = answered.ToDictionary(kv => kv.Key, kv => kv.Value.SlackReplyPointer!)
                };
        }).ToList();
    }

    private static bool SlackBot(JsonElement item) => item.Str("bot_id").Length > 0 || item.Str("subtype") == "bot_message" ||
        item.TryGetProperty("is_author_bot", out var bot) && bot.ValueKind == JsonValueKind.True;

    private static bool SlackOk(JsonElement value) =>
        value.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    private static long ParseLong(string value) => long.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : 0;
    private static string FormatTime(long unix) => unix > 0 && unix < 253402300800
        ? DateTimeOffset.FromUnixTimeSeconds(unix).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : "Time unknown";
    private static string Clip(string text, int limit) => text.Length <= limit ? text : text[..limit];
    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token) =>
        new(method, uri) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) } };
    private async Task<JsonDocument> FetchAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await ReadDocumentAsync(response, ct);
    }
    internal static async Task<JsonDocument> ReadDocumentAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }
    internal static bool IsReadFailure(Exception error, CancellationToken ct) =>
        error is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException ||
        error is OperationCanceledException && !ct.IsCancellationRequested;
}

internal static class WorkBriefJson
{
    internal static string Str(this JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String
        ? item.GetString() ?? "" : "";
    internal static IEnumerable<JsonElement> Array(this JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var items) && items.ValueKind == JsonValueKind.Array
        ? items.EnumerateArray() : [];
}
