using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkBriefSources
{
    private sealed record SlackPosition(long Before, bool Done = false, string? Page = null);
    // A reply scan may span several refreshes in an active channel. Per-message checkpoints
    // contain only time bounds, opaque pagination, and whether a previous page proved a reply.
    private sealed record SlackReplyScan(long After, long Through, SlackPosition? Position, long Touched, bool Answered = false, bool Uncertain = false);
    private sealed record SlackSweep(string Account, long Lower, long Upper, SlackPosition Dms, SlackPosition Mentions,
        Dictionary<string, SlackReplyScan>? Checks = null);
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

    private static List<BriefDirectStatement> SlackStatements(IEnumerable<SlackHit> group, List<MessageTurn> turns)
    {
        var eligible = EligibleStatements(turns);
        if (!group.First().Scope.StartsWith('D') || group.First().Scope.Contains(':')) return eligible.ToList();
        // Direct conversations can include several unrelated topics. Joining all search hits by DM
        // is useful for context, but an outbound about another topic cannot clear an earlier ask.
        var incoming = turns.Where(t => t.Pointer != null && !group.Any(hit => AnswerInContext(hit, t)))
            .TakeLast(3).Select(t => new BriefDirectStatement(t.Actor, Clip(t.Text, 1000), false, t.Key) { Pointer = t.Pointer });
        return [.. eligible.Where(s => s.IsOwner), .. incoming];
    }

    private static bool AnswerInContext(SlackHit hit, MessageTurn ask)
    {
        if (!hit.Turns.Any(t => t.Key == ask.Key)) return false;
        var later = hit.Turns.Where(t => t.Time > ask.Time).OrderBy(t => t.Time).ToArray();
        if (hit.Scope.Contains(':')) return later.Any(t => t.IsOwner);
        return later.FirstOrDefault() is { IsOwner: true } owner && DmReplyFits(ask.Text, owner.Text);
    }

    // Only the already-matched original question and the next contextual turn are compared.
    // The operator can always dismiss an ambiguous free-standing reply manually.
    private static bool StartsNewTopic(string answer) =>
        Regex.IsMatch(answer, @"^\s*(?:FYI\b|unrelated\b|new topic\b|separately\b|by the way\b|on another note\b)", RegexOptions.IgnoreCase);

    private static bool DmReplyFits(string ask, string answer)
    {
        if (StartsNewTopic(answer)) return false;
        if (Regex.IsMatch(answer, @"^\s*(?:yes|no|yep|yeah|nope|sure|correct|agreed|approved|done|absolutely|okay|ok|I (?:can|will|did|sent|shared)|here(?:['’]s| it is)|https?://)\b", RegexOptions.IgnoreCase)) return true;
        if (Regex.IsMatch(ask, @"\b(?:when|what time|which day)\b", RegexOptions.IgnoreCase) &&
            Regex.IsMatch(answer, @"\b(?:today|tomorrow|morning|afternoon|[A-Za-z]+day|\d{1,2}(?::\d\d| ?[ap]m))\b", RegexOptions.IgnoreCase)) return true;
        var terms = Regex.Matches(ask.ToLowerInvariant(), @"[a-z]{4,}").Select(m => m.Value)
            .Where(s => s is not ("your" or "what" or "when" or "where" or "would" or "could" or "which" or "with" or "will" or
                "that" or "this" or "have" or "please" or "send" or "share" or "check" or "look" or "need" or "does" or "should" or "think"));
        var words = Regex.Matches(answer.ToLowerInvariant(), @"[a-z]{4,}").Select(m => m.Value).ToHashSet();
        return terms.Any(words.Contains);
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
        if (saved?.Account != account || saved.Dms is null || saved.Mentions is null) saved = null;
        var sweep = saved;
        if (sweep is null || sweep.Dms.Done && sweep.Mentions.Done)
        {
            long lower = Math.Max(oldest, (sweep?.Upper ?? oldest + 1) - 1);
            sweep = new(account, lower, cutoff, new(cutoff), new(cutoff), saved?.Checks);
        }
        var warnings = new HashSet<string>();
        var discoveries = new List<(SlackHit Hit, bool Mentions)>();
        var answered = new HashSet<string>();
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
                    if (AnswerInContext(hit, hit.Hit)) { answered.Add(hit.Hit.Key); continue; }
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
        var watched = request.Open.Concat(discoveries.Select(c => new QuestionWatch(c.Hit.Hit.Key, c.Hit.Hit.Pointer!)))
            .DistinctBy(w => w.Key).Where(w => !answered.Contains(w.Key) && w.Pointer.Provider == "Slack" &&
                w.Pointer.ConversationId.StartsWith(team + ":", StringComparison.Ordinal));
        var verified = new HashSet<string>();
        var pending = watched.Where(w => !checks.TryGetValue(w.Key, out var savedCheck) || !savedCheck.Answered).ToList();
        answered.UnionWith(watched.Where(w => checks.GetValueOrDefault(w.Key)?.Answered == true).Select(w => w.Key));
        int searches = 0;
        foreach (var group in pending.GroupBy(w => {
            var scan = checks.GetValueOrDefault(w.Key);
            return (Room: w.Pointer.ConversationId.Split(':').ElementAtOrDefault(1), After: scan?.After,
                Through: scan?.Through, Position: scan?.Position);
        }))
        {
            var (room, from, through, current) = group.Key;
            if (room == null || !Regex.IsMatch(room, @"^[CDG][A-Z0-9]+$")) continue;
            var watches = group.ToList();
            var after = from ?? (long)watches.Min(w => w.Pointer.AskedAt) - 1;
            var position = current ?? new SlackPosition(now);
            var upper = current == null ? now : through!.Value;
            bool retry = true;
            try
            {
                if (searches++ >= 6) continue;
                var result = await SlackOwnerRepliesAsync(token, user, team, room, watches, after, position, ct);
                retry = false;
                foreach (var watch in watches)
                {
                    if (result.Answered.Contains(watch.Key))
                    {
                        answered.Add(watch.Key);
                        checks[watch.Key] = new(0, 0, null, now, Answered: true);
                        continue;
                    }
                    var uncertain = result.Uncertain.Contains(watch.Key) || checks.GetValueOrDefault(watch.Key)?.Uncertain == true;
                    if (result.Next != null)
                        checks[watch.Key] = new(after, upper, result.Next, now, Uncertain: uncertain);
                    else
                        checks[watch.Key] = new(upper - 1, 0, null, now, Uncertain: uncertain);
                    if (result.Next != null || upper < now)
                    {
                        retry = true;
                        continue;
                    }
                    if (!uncertain) verified.Add(watch.Key);
                    else warnings.Add("A free-standing Slack response could not be tied to a specific question.");
                }
            }
            catch (SlackCursorExpired)
            {
                foreach (var w in watches)
                    checks[w.Key] = new(after, upper, position with { Page = null }, now, Uncertain: checks.GetValueOrDefault(w.Key)?.Uncertain == true);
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
            if (answered.Contains(ask.Key) || !verified.Contains(ask.Key)) continue;
            var statement = new BriefDirectStatement(ask.Actor, ask.Text, false, ask.Key) { Pointer = ask.Pointer };
            var link = new BriefSource($"{hit.Title} · {ask.Actor}", hit.Target);
            evidence.Add(BriefEvidence.Create("Slack", hit.Target, $"{FormatTime((long)ask.Time)} · {ask.Actor}: {ask.Text}", link)
                with { DirectStatements = [statement], Conversation = ConversationFacts([ask], true) });
        }
        return new(evidence, [.. answered], JsonSerializer.Serialize(sweep with { Dms = dms, Mentions = mentions, Checks = checks }), [.. warnings]) { Scanned = scanned };
    }

    private sealed record SlackReplyRead(HashSet<string> Answered, HashSet<string> Uncertain, SlackPosition? Next);

    private async Task<SlackReplyRead> SlackOwnerRepliesAsync(string token, string user,
        string team, string channel, List<QuestionWatch> watches, long after, SlackPosition position, CancellationToken ct)
    {
        bool onlyThreads = !channel.StartsWith('D') || watches.All(w => ParseSlackTime(w.Pointer.ConversationId.Split(':').ElementAtOrDefault(2) ?? "") > 0);
        var parameters = new Dictionary<string, object> {
            ["query"] = $"from:<@{user}> in:<#{channel}>" + (onlyThreads ? " threads:replies" : ""),
            ["channel_types"] = channel.StartsWith('D') ? new[] { "im" } : new[] { "mpim", "private_channel", "public_channel" },
            ["after"] = after, ["before"] = position.Before, ["limit"] = SlackMatches
        };
        if (position.Page != null) parameters["cursor"] = position.Page;
        using var data = await SlackSearchAsync(token, parameters, ct);
        var root = data.RootElement;
        var replies = root.GetProperty("results").Array("messages").Where(h => h.Str("team_id") == team &&
            h.Str("channel_id") == channel && h.Str("author_user_id") == user && !SlackBot(h)).ToList();
        var meta = root.TryGetProperty("response_metadata", out var metadata) ? metadata : default;
        var partial = meta.Str("next_cursor").Length > 0 || root.Str("warning") == "search_page_limit_reached" ||
            meta.Array("warnings").Any(w => w.GetString() == "search_page_limit_reached") ||
            root.TryGetProperty("page_limit_reached", out var cap) && cap.ValueKind == JsonValueKind.True;
        var uncertain = new HashSet<string>();
        bool Replied(QuestionWatch watch)
        {
            var ask = watch.Pointer;
            var anchor = ParseSlackTime(ask.ConversationId.Split(':').ElementAtOrDefault(2) ?? "");
            foreach (var reply in replies.Where(r => ParseSlackTime(r.Str("message_ts")) > ask.AskedAt))
            {
                var thread = ParseSlackTime(SlackThread(reply));
                if (thread > 0 && thread == (anchor > 0 ? anchor : ask.AskedAt)) return true;
                if (onlyThreads && thread == 0)
                {
                    // A thread-reply search can return a child without an explicit thread_ts.
                    // Its same-thread context can still prove a response to this exact message.
                    if (reply.TryGetProperty("context_messages", out var threadContext) && threadContext.Array("before")
                        .Any(t => ParseSlackTime(t.Str("ts")) == ask.AskedAt &&
                            (t.Str("team_id").Length == 0 || t.Str("team_id") == team) &&
                            (t.Str("channel_id").Length == 0 || t.Str("channel_id") == channel))) return true;
                    uncertain.Add(watch.Key);
                    continue;
                }
                if (anchor > 0 || thread > 0 || !channel.StartsWith('D')) continue;
                if (!reply.TryGetProperty("context_messages", out var context)) { uncertain.Add(watch.Key); continue; }
                var previous = context.Array("before").Where(l => !SlackBot(l) &&
                    (l.Str("team_id").Length == 0 || l.Str("team_id") == team) &&
                    (l.Str("channel_id").Length == 0 || l.Str("channel_id") == channel) &&
                    ParseSlackTime(l.Str("thread_ts")) == 0).OrderBy(l => ParseSlackTime(l.Str("ts"))).LastOrDefault();
                if (previous.ValueKind != JsonValueKind.Object) { uncertain.Add(watch.Key); continue; }
                if (previous.Str("user_id") is { Length: > 0 } who && who != user && ParseSlackTime(previous.Str("ts")) == ask.AskedAt)
                {
                    if (DmReplyFits(previous.Str("text"), reply.Str("content"))) return true;
                    if (!StartsNewTopic(reply.Str("content"))) uncertain.Add(watch.Key);
                }
            }
            return false;
        }
        var answered = watches.Where(Replied).Select(w => w.Key).ToHashSet();
        SlackPosition? next = null;
        if (partial)
        {
            var oldest = root.GetProperty("results").Array("messages").Select(r => ParseSlackTime(r.Str("message_ts")))
                .Where(t => t > 0).DefaultIfEmpty().Min();
            if (oldest > 0 && (long)oldest + 1 < position.Before) next = new((long)oldest + 1);
            else if (meta.Str("next_cursor") is { Length: > 0 } page) next = position with { Page = page };
            else throw new HttpRequestException("Slack could not continue the reply search.");
        }
        return new(answered, uncertain, next);
    }
}
