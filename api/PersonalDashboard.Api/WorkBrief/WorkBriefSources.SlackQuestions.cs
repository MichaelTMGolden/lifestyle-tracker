using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkBriefSources
{
    private const int SlackReplyVersion = 3;
    private readonly Dictionary<string, string> slackReplyOwners = [];
    private static string SlackReplyPath(QuestionPointer p) =>
        $"/archives/{p.ConversationId.Split(':')[1]}/p{p.AskedAt.ToString("0.000000", CultureInfo.InvariantCulture).Replace(".", "")}";

    private bool AvailableSlackReply(string key, QuestionPointer reply) =>
        !slackReplyOwners.TryGetValue(SlackReplyPath(reply), out var owner) || owner == key;

    private bool ClaimSlackReply(string key, QuestionPointer reply)
    {
        if (!AvailableSlackReply(key, reply)) return false;
        slackReplyOwners[SlackReplyPath(reply)] = key;
        return true;
    }

    // Search context can place the last question and a return to a different topic
    // days later next to one another. Keep a clear callback eligible for comparison.
    private static bool AnchorsSlackReply(string ask, string answer, decimal elapsed) =>
        SlackFollowUpMatcher.Decide(ask, answer, true, false) || elapsed <= 3600 &&
        !Regex.IsMatch(answer, @"\b(?:circl(?:e|ing) back|follow(?:ing)? up|getting back|regarding|back to)\b", RegexOptions.IgnoreCase);
    private sealed record SlackPosition(long Before, bool Done = false, string? Page = null, decimal ReviewAt = 0);
    // A reply scan may span several refreshes in an active channel. Per-message checkpoints
    // contain only time bounds, opaque pagination, and whether a previous page proved a reply.
    private sealed record SlackReplyScan(long After, long Through, SlackPosition? Position, long Touched, QuestionPointer? Reply = null,
        bool MissingOriginal = false, bool ReviewFailed = false);
    private sealed record SlackSweep(string Account, long Lower, long Upper, SlackPosition Dms, SlackPosition Mentions,
        Dictionary<string, SlackReplyScan>? Checks = null, int Version = 0);
    private sealed class SlackCursorExpired() : HttpRequestException("Slack search cursor expired.");

    private async Task<JsonDocument> SlackSearchAsync(string token, Dictionary<string, object> parameters, CancellationToken ct)
    {
        parameters["content_types"] = new[] { "messages" };
        parameters["include_bots"] = false;
        parameters["include_context_messages"] = true;
        parameters["sort"] = "timestamp";
        using var search = Authorized(HttpMethod.Post, "https://slack.com/api/assistant.search.context", token);
        parameters.TryAdd("sort_dir", "desc");
        search.Content = JsonContent.Create(parameters);
        var doc = await FetchAsync(search, ct);
        var root = doc.RootElement;
        if (SlackOk(root) && root.Str("warning") != "content_type_search_failed" &&
            (!root.TryGetProperty("response_metadata", out var meta) || !meta.Array("warnings").Any(w => w.GetString() == "content_type_search_failed")))
            return doc;
        var error = root.Str("error");
        doc.Dispose();
        if (error == "invalid_cursor") throw new SlackCursorExpired();
        throw new HttpRequestException("Slack search unavailable.");
    }

    private static decimal ParseSlackTime(string value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var time) &&
        time is > 0 and < 253402300800 ? time : 0;

    private static string SlackThread(JsonElement hit, Uri? link = null)
    {
        var ts = hit.Str("thread_ts");
        if (ts.Length == 0 && (link != null || Uri.TryCreate(hit.Str("permalink"), UriKind.Absolute, out link)) &&
            QueryHelpers.ParseQuery(link.Query).TryGetValue("thread_ts", out var value)) ts = value.ToString();
        return ParseSlackTime(ts) > 0 ? ts : "";
    }

    internal async Task<(QuestionPointer Pointer, BriefSource Link)> SlackQuestionBookmarkAsync(string token,
        QuestionPointer candidate, CancellationToken ct)
    {
        var source = candidate.ConversationId.Split(':');
        var team = config["WORK_SLACK_TEAM_ID"]?.Trim();
        if (candidate.Provider != "Slack" || source.Length != 3 || source[0] != team ||
            !Regex.IsMatch(source[1], @"^[CDG][A-Z0-9]+$") || ParseSlackTime(candidate.MessageId) != candidate.AskedAt ||
            candidate.AskedAt <= 0) throw new HttpRequestException("Slack message identity unavailable.");
        var ts = candidate.AskedAt.ToString("0.000000", CultureInfo.InvariantCulture);
        var url = QueryHelpers.AddQueryString("https://slack.com/api/chat.getPermalink",
            new Dictionary<string, string?> { ["channel"] = source[1], ["message_ts"] = ts });
        using var request = Authorized(HttpMethod.Get, url, token);
        using var data = await FetchAsync(request, ct);
        var root = data.RootElement;
        if (!SlackOk(root) || root.Str("channel") != source[1] ||
            !Uri.TryCreate(root.Str("permalink"), UriKind.Absolute, out var link) || link.Scheme != "https" ||
            !link.IsDefaultPort || link.UserInfo.Length != 0 || !link.IdnHost.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase) ||
            link.AbsolutePath != $"/archives/{source[1]}/p{ts.Replace(".", "")}")
            throw new HttpRequestException("Slack message permalink unavailable.");
        var query = QueryHelpers.ParseQuery(link.Query);
        var thread = query.TryGetValue("thread_ts", out var parent) ? parent.ToString() : "";
        if (thread.Length > 0 && (ParseSlackTime(thread) <= 0 || ParseSlackTime(thread) > candidate.AskedAt))
            throw new HttpRequestException("Slack thread permalink unavailable.");
        var verifiedChannel = link.Segments[^2].TrimEnd('/');
        var encoded = link.Segments[^1][1..];
        var message = encoded.Insert(encoded.Length - 6, ".");
        var canonical = link.GetLeftPart(UriPartial.Path);
        if (thread.Length > 0) canonical = QueryHelpers.AddQueryString(canonical, new Dictionary<string, string?> {
            ["thread_ts"] = thread, ["cid"] = verifiedChannel
        });
        return (new("Slack", $"{team}:{verifiedChannel}:{thread}", message, ParseSlackTime(message)), new("Slack message", canonical));
    }


    internal async Task<QuestionHistoryRead> SlackQuestionsAsync(string token, QuestionHistoryRequest request, CancellationToken ct)
    {
        var (user, team) = await SlackIdentityAsync(token, ct);
        var account = team + ":" + user;
        var cutoff = request.Now.AddDays(-7).ToUnixTimeSeconds() + 1;
        var oldest = request.Oldest.ToUnixTimeSeconds() - 1;
        SlackSweep? saved = null;
        if (!string.IsNullOrEmpty(request.Cursor))
            try { saved = JsonSerializer.Deserialize<SlackSweep>(request.Cursor); } catch (JsonException) { }
        // Prior checkpoints could associate the same reply with two questions. Recheck
        // open watches from source rather than carrying those claims forward.
        if (saved?.Account != account || saved.Version != SlackReplyVersion || saved.Dms is null || saved.Mentions is null) saved = null;
        slackReplyOwners.Clear();
        foreach (var claim in request.ReservedReplies) slackReplyOwners[claim.Key] = claim.Value;
        foreach (var (key, scan) in saved?.Checks ?? [])
            if (scan.Reply != null) slackReplyOwners.TryAdd(SlackReplyPath(scan.Reply), key);
        var sweep = saved;
        if (sweep is null || sweep.Dms.Done && sweep.Mentions.Done)
        {
            long lower = Math.Max(oldest, (sweep?.Upper ?? oldest + 1) - 1);
            sweep = new(account, lower, cutoff, new(cutoff), new(cutoff), saved?.Checks, SlackReplyVersion);
        }
        var warnings = new HashSet<string>();
        var discoveries = new List<(SlackHit Hit, bool Mentions)>();
        var answers = new Dictionary<string, QuestionPointer>();
        var commitments = new Dictionary<string, BriefEvidence>();
        bool Witness(string key, QuestionPointer pointer, string text, string link)
        {
            if (!ClaimSlackReply(key, pointer)) return false;
            answers[key] = pointer;
            if (pointer.AskedAt >= cutoff && DirectRequestEvidence.IsCommitment(text) && SlackPromiseEvidence(pointer, text, link) is { } evidence)
                commitments.TryAdd(evidence.Key, evidence);
            return true;
        }
        var selectedChannels = new HashSet<string>();
        int? scanned = null;
        async Task<SlackPosition> ReadOlder(bool mentions, SlackPosition position)
        {
            if (position.Done || position.Before <= sweep.Lower + 1) return position with { Done = true };
            try
            {
                var page = await SlackDiscoveryPageAsync(token, user, team, mentions, sweep.Lower,
                    position.Before, position.Page, SlackMatches, ct);
                scanned = (scanned ?? 0) + page.Count;
                // Usually a page contains no asks. Read it all while bounding verification requests
                // for a busy page. Restart at the first unconsumed second on the next refresh.
                var channels = new HashSet<string>();
                foreach (var hit in page.Hits.OrderByDescending(h => h.Hit.Time))
                {
                    if (hit.Hit.Time < sweep.Lower || hit.Hit.Time >= position.Before ||
                        hit.Hit.Pointer is not { } pointer || !DirectWorkActions.IsIncomingRequest(hit.Hit.Text) ||
                        DirectWorkActions.IsExcludedTask("", hit.Hit.Text)) continue;
                    var owner = MatchingOwnerInContext(hit, hit.Hit);
                    if (owner?.SlackReplyPointer is { } reply && Witness(hit.Hit.Key, reply, owner.Text, hit.Target)) continue;
                    var room = pointer.ConversationId.Split(':')[1];
                    if (!selectedChannels.Contains(room) && !channels.Contains(room) && channels.Count >= 2 &&
                        (long)hit.Hit.Time + 1 < position.Before)
                    {
                        selectedChannels.UnionWith(channels);
                        return new((long)hit.Hit.Time + 1);
                    }
                    discoveries.Add((hit, mentions));
                    if (!selectedChannels.Contains(room)) channels.Add(room);
                }
                selectedChannels.UnionWith(channels);
                if (page.Next.Length == 0 && !page.Limited) return position with { Done = true };
                if (page.OldestSecond is { } second && second + 1 < position.Before)
                    return new(second + 1);
                // Rare concentration of results in one second. Use Slack's paging token rather
                // than rounding past questions that share that second.
                if (page.Next.Length > 0) return position with { Page = page.Next };
                warnings.Add("Slack limited a page of older messages. The brief will retry that part of the search.");
            }
            catch (SlackCursorExpired) { return position with { Page = null }; }
            catch (Exception ex) when (IsReadFailure(ex, ct))
            {
                warnings.Add("Part of the older Slack search could not be checked. The brief will retry it.");
            }
            return position;
        }

        var dms = await ReadOlder(false, sweep.Dms);
        var mentions = await ReadOlder(true, sweep.Mentions);
        var now = request.Now.ToUnixTimeSeconds() + 1;
        var checks = (sweep.Checks ?? []).Where(e => e.Value.Touched > now - 95 * 86400L).ToDictionary();
        var known = discoveries.Select(c => new QuestionWatch(c.Hit.Hit.Key, c.Hit.Hit.Pointer!, c.Hit.Hit.Text)).DistinctBy(w => w.Key).ToDictionary(w => w.Key);
        // A saved reminder is a paraphrase. Re-read the pinned source before attributing
        // an owner reply, even after the initial sweep has established a checkpoint.
        if (request.Open.Count != 0)
        {
            var originals = new Dictionary<string, SlackHit>();
            foreach (var watch in request.Open.Where(w => w.Pointer.Provider == "Slack" && checks.GetValueOrDefault(w.Key)?.Reply == null &&
                !known.ContainsKey(w.Key) && !answers.ContainsKey(w.Key)).Take(6))
            {
                try
                {
                    if (await SlackSavedAskAsync(token, team, user, watch, ct) is not { } exact) continue;
                    originals[watch.Key] = exact;
                    known[watch.Key] = watch with { Topic = exact.Hit.Text };
                }
                catch (Exception ex) when (IsReadFailure(ex, ct)) { /* The owner-message scan still runs below. */ }
            }
            if (originals.Count > 0)
            {
                var notices = new List<string>();
                var matched = await RecentSlackRepliesAsync(originals.Values.ToList(), notices, ct);
                warnings.UnionWith(notices);
                foreach (var (key, original) in originals)
                    if (matched.GetValueOrDefault(original.Hit.Key) is { SlackReplyPointer: { } pointer } owner)
                        Witness(key, pointer, owner.Text, original.Target);
            }
        }
        // If a prior page lacked the original and skipped owner messages, replay it once
        // the source returns. Until then continue scanning newer messages for exact context.
        foreach (var key in known.Keys.Where(k => checks.GetValueOrDefault(k)?.MissingOriginal == true))
            checks.Remove(key);
        var watched = known.Values.Concat(request.Open.Select(w => w with { Topic = "" })).DistinctBy(w => w.Key).Where(w => !answers.ContainsKey(w.Key) && w.Pointer.Provider == "Slack" &&
                w.Pointer.ConversationId.StartsWith(team + ":", StringComparison.Ordinal)).ToList();
        var verified = new HashSet<string>();
        foreach (var watch in watched)
            if (checks.GetValueOrDefault(watch.Key)?.Reply is { } priorReply)
            {
                if (ClaimSlackReply(watch.Key, priorReply)) answers[watch.Key] = priorReply;
                else checks.Remove(watch.Key);
            }
        var pending = watched.Where(w => !answers.ContainsKey(w.Key)).OrderBy(w => checks.GetValueOrDefault(w.Key)?.Touched ?? 0);
        int searches = 0;
        bool checkedNewer = false;
        foreach (var group in pending.GroupBy(w => {
            var scan = checks.GetValueOrDefault(w.Key);
            return (Room: w.Pointer.ConversationId.Split(':').ElementAtOrDefault(1), After: scan?.After,
                Through: scan?.Through, Position: scan?.Position);
        }).SelectMany(g => g.Chunk(SlackPairLimit).Select(watches => (g.Key, Watches: watches))))
        {
            var (room, from, through, current) = group.Key;
            if (room == null || !Regex.IsMatch(room, @"^[CDG][A-Z0-9]+$")) continue;
            var watches = group.Watches;
            var after = from ?? (long)watches.Min(w => w.Pointer.AskedAt) - 1;
            var position = current ?? new SlackPosition(now);
            var upper = current == null ? now : through!.Value;
            bool retry = true;
            try
            {
                if (searches++ >= 6) continue;
                var result = await SlackOwnerRepliesAsync(token, user, team, room, watches, watched, after, position, ct);
                // A failed review can hold a frozen old page across several refreshes. Give
                // newer replies one bounded opportunity while retaining that older checkpoint.
                if (!checkedNewer && result.ReviewFailed && upper < now && watches.Any(w => checks.GetValueOrDefault(w.Key)?.ReviewFailed == true))
                {
                    checkedNewer = true;
                    try
                    {
                        var newer = await SlackOwnerRepliesAsync(token, user, team, room, watches, watched, upper - 1, new(now), ct);
                        foreach (var pair in newer.Answers) result.Answers.TryAdd(pair.Key, pair.Value);
                    }
                    catch (Exception ex) when (IsReadFailure(ex, ct)) { /* The frozen page is still pending. */ }
                }
                if (result.ReviewFailed) warnings.Add("Some Slack follow-ups could not be matched. The brief will retry this batch.");
                retry = false;
                foreach (var watch in watches)
                {
                    if (result.Answers.TryGetValue(watch.Key, out var match) && Witness(watch.Key, match.Pointer, match.Text, match.Link))
                    {
                        checks[watch.Key] = new(0, 0, null, now, match.Pointer);
                        continue;
                    }
                    var missing = result.MissingOriginal.Contains(watch.Key) || checks.GetValueOrDefault(watch.Key)?.MissingOriginal == true;
                    if (result.Next.GetValueOrDefault(watch.Key) is { } next)
                        checks[watch.Key] = new(after, upper, next, now, MissingOriginal: missing, ReviewFailed: result.ReviewFailed);
                    else
                        checks[watch.Key] = new(upper - 1, 0, null, now, MissingOriginal: missing);
                    if (result.Next.ContainsKey(watch.Key) || upper < now)
                    {
                        retry = true;
                        continue;
                    }
                    verified.Add(watch.Key);
                }
            }
            catch (SlackCursorExpired)
            {
                foreach (var w in watches)
                    checks[w.Key] = new(after, upper, position with { Page = null, ReviewAt = 0 }, now,
                        MissingOriginal: checks.GetValueOrDefault(w.Key)?.MissingOriginal == true);
            }
            catch (Exception ex) when (IsReadFailure(ex, ct))
            {
                warnings.Add("Some Slack replies could not be verified. Open questions have been kept for the next check.");
            }
            finally
            {
                if (retry)
                {
                    var keys = watches.Select(w => w.Key).ToHashSet();
                    if (discoveries.Any(c => keys.Contains(c.Hit.Hit.Key) && !c.Mentions)) dms = sweep.Dms;
                    if (discoveries.Any(c => keys.Contains(c.Hit.Hit.Key) && c.Mentions)) mentions = sweep.Mentions;
                    warnings.Add("The brief will continue checking older Slack replies on the next refresh.");
                }
            }
        }
        var evidence = new List<BriefEvidence>();
        foreach (var (hit, _) in discoveries.DistinctBy(c => c.Hit.Hit.Key))
        {
            var ask = hit.Hit;
            if (answers.ContainsKey(ask.Key) || !verified.Contains(ask.Key)) continue;
            var statement = new BriefDirectStatement(ask.Actor, ask.Text, false, ask.Key) { Pointer = ask.Pointer };
            var link = new BriefSource($"{hit.Title} · {ask.Actor}", hit.Target);
            evidence.Add(BriefEvidence.Create("Slack", hit.Target, $"{FormatTime((long)ask.Time)} · {ask.Actor}: {ask.Text}", link)
                with { DirectStatements = [statement], Conversation = ConversationFacts([ask], true) });
        }
        foreach (var (key, pointer) in answers) checks[key] = new(0, 0, null, now, pointer);
        return new(evidence, [.. answers.Keys], JsonSerializer.Serialize(sweep with { Dms = dms, Mentions = mentions, Checks = checks }), [.. warnings]) {
            Scanned = scanned, ReplyPointers = answers, FollowUpCommitments = [.. commitments.Values]
        };
    }

    private const int SlackPairLimit = 8;
    private async Task<SlackHit?> SlackSavedAskAsync(string token, string team, string user, QuestionWatch watch, CancellationToken ct)
    {
        var ask = watch.Pointer;
        var ids = ask.ConversationId.Split(':');
        if (ids.Length != 3 || ids[0] != team || !Regex.IsMatch(ids[1], @"^[CDG][A-Z0-9]+$") ||
            ask.AskedAt <= 0 || ParseSlackTime(ask.MessageId) != ask.AskedAt) return null;
        var room = ids[1];
        var second = (long)ask.AskedAt;
        var result = await SlackDiscoveryPageAsync(token, user, team, !room.StartsWith('D'), second - 1, second + 1,
            null, SlackMatches, ct, exactRoom: room);
        var path = $"/archives/{room}/p{ask.AskedAt.ToString("0.000000", CultureInfo.InvariantCulture).Replace(".", "")}";
        return result.Hits.FirstOrDefault(h => h.Hit.Pointer is { } source && h.Hit.Time == ask.AskedAt &&
            source.ConversationId.StartsWith($"{team}:{room}:", StringComparison.Ordinal) && h.Target.EndsWith(path, StringComparison.Ordinal) &&
            (ids[2].Length == 0 || ParseSlackTime(source.ConversationId.Split(':')[2]) == ParseSlackTime(ids[2])) &&
            (string.IsNullOrWhiteSpace(watch.RequestedBy) || string.Equals(h.Hit.Actor, watch.RequestedBy, StringComparison.OrdinalIgnoreCase)));
    }
    private sealed record SlackReply(QuestionPointer Pointer, string Text, string Link);
    private sealed record CandidateReply(string Key, SlackReply Match, SlackFollowUpPair Pair);
    private sealed record SlackReplyRead(Dictionary<string, SlackReply> Answers, Dictionary<string, SlackPosition> Next, bool ReviewFailed, HashSet<string> MissingOriginal);

    private static BriefEvidence? SlackPromiseEvidence(QuestionPointer owner, string text, string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Scheme != "https" || !url.IsDefaultPort ||
            url.UserInfo.Length > 0 || !url.IdnHost.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase)) return null;
        var ids = owner.ConversationId.Split(':');
        var message = owner.AskedAt.ToString("0.000000", CultureInfo.InvariantCulture);
        var target = $"{url.GetLeftPart(UriPartial.Authority)}/archives/{ids[1]}/p{message.Replace(".", "")}";
        if (ids[2].Length > 0) target = QueryHelpers.AddQueryString(target, "thread_ts", ids[2]);
        var key = BriefEvidence.KeyFor("Slack statement", $"{ids[0]}:{ids[1]}:{owner.MessageId}");
        var turn = new MessageTurn(owner.AskedAt, "You", Clip(text, 1000), true, false, "direct", false, key);
        return BriefEvidence.Create("Slack", target, $"{FormatTime((long)owner.AskedAt)} · You: {turn.Text}", new("Your Slack follow-up", target)) with {
            DirectStatements = [new("You", turn.Text, true, key)], Conversation = ConversationFacts([turn], true)
        };
    }

    private async Task<SlackReplyRead> SlackOwnerRepliesAsync(string token, string user,
        string team, string channel, QuestionWatch[] watches, List<QuestionWatch> allWatches, long after, SlackPosition position, CancellationToken ct)
    {
        var parameters = new Dictionary<string, object> {
            ["query"] = $"from:<@{user}> in:<#{channel}>",
            ["channel_types"] = channel.StartsWith('D') ? new[] { "im" } : new[] { "mpim", "private_channel", "public_channel" },
            ["after"] = after, ["before"] = position.Before, ["limit"] = SlackMatches
        };
        if (position.Page != null) parameters["cursor"] = position.Page;
        using var data = await SlackSearchAsync(token, parameters, ct);
        var root = data.RootElement;
        var replies = root.GetProperty("results").Array("messages").Where(h => h.Str("team_id") == team &&
            h.Str("channel_id") == channel && h.Str("author_user_id") == user && !SlackBot(h))
            .OrderByDescending(h => ParseSlackTime(h.Str("message_ts"))).ToList();
        var meta = root.TryGetProperty("response_metadata", out var metadata) ? metadata : default;
        var partial = meta.Str("next_cursor").Length > 0 || root.Str("warning") == "search_page_limit_reached" ||
            meta.Array("warnings").Any(w => w.GetString() == "search_page_limit_reached") ||
            root.TryGetProperty("page_limit_reached", out var cap) && cap.ValueKind == JsonValueKind.True;
        var answers = new Dictionary<string, SlackReply>();
        var candidates = new List<CandidateReply>();
        var missingOriginal = new HashSet<string>();
        var active = watches.Select(w => w.Key).ToHashSet();
        var roomWatches = allWatches.Where(w => w.Pointer.ConversationId.StartsWith($"{team}:{channel}:", StringComparison.Ordinal)).ToList();
        foreach (var reply in replies)
        {
            var time = ParseSlackTime(reply.Str("message_ts"));
            if (time < after || time >= position.Before || position.ReviewAt > 0 && time > position.ReviewAt) continue;
            var threadText = SlackThread(reply);
            var thread = ParseSlackTime(threadText);
            var text = Clip(reply.Str("content").Trim(), 1000);
            if (text.Length == 0) continue;
            var pointer = new QuestionPointer("Slack", $"{team}:{channel}:{threadText}",
                time.ToString("0.################", CultureInfo.InvariantCulture), time);
            var match = new SlackReply(pointer, text, reply.Str("permalink"));
            var before = reply.TryGetProperty("context_messages", out var context)
                ? context.Array("before").Where(l => !SlackBot(l) &&
                    (l.Str("team_id").Length == 0 || l.Str("team_id") == team) &&
                    (l.Str("channel_id").Length == 0 || l.Str("channel_id") == channel) &&
                    (l.Str("thread_ts").Length == 0 || ParseSlackTime(l.Str("thread_ts")) == thread) &&
                    ParseSlackTime(l.Str("ts")) is > 0 and var t && t < time)
                    .OrderByDescending(l => ParseSlackTime(l.Str("ts"))).ToArray() : [];
            var preceding = before.FirstOrDefault();
            var previousText = preceding.Str("text");
            var directed = channel.StartsWith('D') || previousText.Contains($"<@{user}>", StringComparison.Ordinal) ||
                previousText.Contains($"<@{user}|", StringComparison.Ordinal);
            var adjacentAskTime = directed && preceding.Str("user_id") is { Length: > 0 } previousUser && previousUser != user &&
                DirectWorkActions.IsIncomingRequest(Regex.Replace(previousText, @"<@[^>]+>", " ").Trim()) &&
                AnchorsSlackReply(previousText, text, time - ParseSlackTime(preceding.Str("ts")))
                ? ParseSlackTime(preceding.Str("ts")) : 0;
            // Competing questions can be on different pagination checkpoints. Judge all the
            // plausible asks for one reply together, then only advance the active watches.
            foreach (var watch in roomWatches)
            {
                if (watch.Pointer.AskedAt >= time || !AvailableSlackReply(watch.Key, pointer) ||
                    adjacentAskTime > 0 && adjacentAskTime != watch.Pointer.AskedAt) continue;
                var askTime = watch.Pointer.AskedAt;
                var anchor = ParseSlackTime(watch.Pointer.ConversationId.Split(':')[2]);
                if (thread > 0 && thread != (anchor > 0 ? anchor : askTime)) continue;
                var askLine = before.FirstOrDefault(l => ParseSlackTime(l.Str("ts")) == askTime &&
                    l.Str("user_id") is { Length: > 0 } sender && sender != user);
                var ask = askLine.Str("text") is { Length: > 0 } exact ? exact : watch.Topic;
                if (string.IsNullOrWhiteSpace(ask)) { missingOriginal.Add(watch.Key); continue; }
                var adjacent = askLine.ValueKind == JsonValueKind.Object && ParseSlackTime(before[0].Str("ts")) == askTime;
                var rooted = thread == askTime && !before.Any(l => ParseSlackTime(l.Str("ts")) > askTime &&
                    l.Str("user_id") != user && DirectWorkActions.IsIncomingRequest(l.Str("text"))) &&
                    !roomWatches.Any(w => w.Key != watch.Key && w.Pointer.AskedAt > askTime && w.Pointer.AskedAt < time &&
                        ParseSlackTime(w.Pointer.ConversationId.Split(':')[2]) == thread);
                if (SlackFollowUpMatcher.Decide(ask, text, adjacent, rooted))
                {
                    answers.TryAdd(watch.Key, match);
                    continue;
                }
                if (!PlausibleFollowUp(ask, text, adjacent || thread > 0)) continue;
                var id = $"s{candidates.Count + 1}";
                candidates.Add(new(watch.Key, match, new(id, Clip(ask, 600), text, adjacent, thread > 0)));
            }
        }
        var directAnswers = answers.Values.Select(v => v.Pointer).ToHashSet();
        var batch = new List<CandidateReply>();
        var remaining = new Dictionary<string, SlackPosition>();
        void Defer(IEnumerable<CandidateReply> rows)
        {
            foreach (var row in rows.Where(c => active.Contains(c.Key) && !answers.ContainsKey(c.Key)))
                if (!remaining.TryGetValue(row.Key, out var saved) || saved.ReviewAt < row.Match.Pointer.AskedAt)
                    remaining[row.Key] = position with { ReviewAt = row.Match.Pointer.AskedAt };
        }
        bool batchFull = false;
        // Never split alternative interpretations of one message across model calls. If a
        // reply fits too many competing questions, it is unsafe evidence for automatic closure.
        foreach (var group in candidates.GroupBy(c => c.Match.Pointer))
        {
            if (directAnswers.Contains(group.Key) || !group.Any(c => active.Contains(c.Key) && !answers.ContainsKey(c.Key)) ||
                group.Count() > SlackPairLimit) continue;
            if (batchFull || batch.Count + group.Count() > SlackPairLimit) { batchFull = true; Defer(group); }
            else batch.AddRange(group);
        }
        bool failed = false;
        if (batch.Count > 0)
        {
            try
            {
                var matched = await SlackFollowUpReview.MatchAsync(client, config, batch.Select(c => c.Pair).ToList(), ct);
                foreach (var row in batch.Where(c => matched.Contains(c.Pair.Id))) answers.TryAdd(row.Key, row.Match);
            }
            catch (Exception ex) when (IsReadFailure(ex, ct))
            {
                Defer(batch);
                failed = true;
            }
        }
        SlackPosition? next = null;
        if (partial)
        {
            var oldest = root.GetProperty("results").Array("messages").Select(r => ParseSlackTime(r.Str("message_ts")))
                .Where(t => t > 0).DefaultIfEmpty().Min();
            if (oldest > 0 && (long)oldest + 1 < position.Before) next = new((long)oldest + 1);
            else if (meta.Str("next_cursor") is { Length: > 0 } page) next = position with { Page = page, ReviewAt = 0 };
            else throw new HttpRequestException("Slack could not continue the reply search.");
        }
        if (next != null)
            foreach (var watch in watches) remaining.TryAdd(watch.Key, next);
        return new(answers, remaining, failed, missingOriginal);
    }

    private static bool PlausibleFollowUp(string ask, string answer, bool sameContext)
    {
        if (Regex.IsMatch(answer, @"^\s*(FYI\b|unrelated\b|new topic\b|separately\b|by the way\b)", RegexOptions.IgnoreCase)) return false;
        if (sameContext) return true;
        // Detached generic acknowledgements cannot establish which question was answered.
        // A callback, concrete outcome, or shared subject merits a small semantic review.
        if (Regex.Matches(answer, @"[\p{L}\p{N}]+").Count < 3) return false;
        if (Regex.IsMatch(answer, @"\b(?:circl(?:e|ing) back|follow(?:ing)? up|getting back|regarding|as requested|went with|decided|approved|chose|picked|posted|sent|added|updated|published|uploaded|attached|shared|finished|completed|wrote|recommend|prefer|my vote|my pick)\b", RegexOptions.IgnoreCase)) return true;
        var terms = Regex.Matches(ask, @"[\p{L}\p{N}]{4,}").Select(m => m.Value.ToLowerInvariant())
            .Where(s => s is not ("your" or "when" or "what" or "would" or "could" or "should" or "please" or "with" or "that" or "this" or "have" or "will" or "from" or "reply" or "confirm" or "decide"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Regex.Matches(answer, @"[\p{L}\p{N}]{4,}").Any(m => terms.Contains(m.Value));
    }
}
