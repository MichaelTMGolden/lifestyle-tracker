using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkBriefSources
{
    private sealed record ContextPair(MessageTurn Ask, MessageTurn Reply, bool Adjacent, bool Threaded, bool Conversation, bool Precedes)
    {
        public string Id => Ask.Key + "-" + Reply.Key;
        public SlackFollowUpPair ForReview => new(Id, Ask.Text, Reply.Text, Adjacent, Threaded);
    }

    private static IEnumerable<ContextPair> ContextPairs(SlackHit hit)
    {
        var turns = hit.Turns.DistinctBy(t => t.Time).OrderBy(t => t.Time).ToArray();
        for (var index = 1; index < turns.Length; index++)
        {
            var answer = turns[index];
            if (answer.SlackReplyPointer is not { } pointer) continue;
            var earlier = turns.Take(index).Where(t => !t.IsOwner &&
                DirectWorkActions.IsIncomingRequest(Regex.Replace(t.Text, @"<@[^>]+>", " ").Trim())).ToArray();
            foreach (var ask in earlier.Where(t => t.Pointer != null))
            {
                var adjacent = earlier.Length == 1 && ask.Key == turns[index - 1].Key;
                var directThread = earlier.Length == 1 && ParseSlackTime(pointer.ConversationId.Split(':').Last()) == ask.Time;
                var previous = turns[index - 1];
                var immediatelyPriorAsk = earlier.Any(t => t.Pointer != null && t.Key == previous.Key) &&
                    AnchorsSlackReply(previous.Text, answer.Text, answer.Time - previous.Time);
                if (immediatelyPriorAsk && ask.Key != previous.Key) continue;
                yield return new(ask, answer, adjacent, directThread, !hit.ChannelPost || directThread, immediatelyPriorAsk);
            }
        }
    }

    private static MessageTurn? MatchingOwnerInContext(SlackHit hit, MessageTurn ask) =>
        ContextPairs(hit).FirstOrDefault(p => p.Ask.Key == ask.Key &&
            SlackFollowUpMatcher.Decide(ask.Text, p.Reply.Text, p.Adjacent, p.Threaded))?.Reply;

    private const int RecentReviewPairs = 8;
    private static readonly MemoryCache RecentReplyCache = new(new MemoryCacheOptions { SizeLimit = 128 });
    private sealed record ReviewGroup(string CacheKey, ContextPair[] Pairs);

    private async Task<Dictionary<string, MessageTurn>> RecentSlackRepliesAsync(List<SlackHit> hits, List<string> warnings, CancellationToken ct)
    {
        var matches = new Dictionary<string, MessageTurn>();
        var review = new List<ReviewGroup>();
        var remaining = RecentReviewPairs;
        // Overlapping search windows may show different questions preceding the same owner message.
        // Consider those questions together before accepting even a short, adjacent reply.
        var byReply = hits.SelectMany(ContextPairs).GroupBy(p => p.Reply.Key).OrderByDescending(g => g.First().Reply.Time);
        foreach (var witnessed in byReply)
        {
            var nearestAsk = witnessed.Where(p => p.Precedes).Select(p => p.Ask.Time).DefaultIfEmpty().Max();
            var pairs = witnessed.Where(p => p.Ask.Time >= nearestAsk && AvailableSlackReply(p.Ask.Key, p.Reply.SlackReplyPointer!))
                .GroupBy(p => p.Id).Select(g => g.First() with {
                Adjacent = g.All(p => p.Adjacent), Threaded = g.All(p => p.Threaded)
            }).OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
            if (pairs is [var pair] && SlackFollowUpMatcher.Decide(pair.Ask.Text, pair.Reply.Text, pair.Adjacent, pair.Threaded))
            {
                matches.TryAdd(pair.Ask.Key, pair.Reply);
                continue;
            }
            // Nearby messages in an open room can be entirely unrelated to the mention.
            if (OpenAiDashboard.ApiKey(config) == null || !pairs.Any(p => !DirectWorkActions.IsExcludedTask("", p.Ask.Text) &&
                PlausibleFollowUp(p.Ask.Text, p.Reply.Text, p.Conversation))) continue;
            var candidates = pairs.Select(p => p.ForReview).ToArray();
            var cacheKey = BriefEvidence.KeyFor(OpenAiDashboard.Model(config), JsonSerializer.Serialize(candidates));
            if (RecentReplyCache.TryGetValue<string[]>(cacheKey, out var saved))
            {
                foreach (var p in pairs.Where(p => saved!.Contains(p.Id))) matches.TryAdd(p.Ask.Key, p.Reply);
                continue;
            }
            // Keep all competing questions for one reply together. Remaining windows can be
            // reviewed on a subsequent refresh once earlier groups have been cached.
            if (pairs.Length > remaining) continue;
            review.Add(new(cacheKey, pairs));
            remaining -= pairs.Length;
        }
        if (review.Count == 0) return matches;
        try
        {
            var verified = await SlackFollowUpReview.MatchAsync(client, config, review.SelectMany(g => g.Pairs).Select(p => p.ForReview).ToArray(), ct);
            foreach (var group in review)
            {
                var decided = group.Pairs.Where(p => verified.Contains(p.Id)).ToList();
                if (decided.Count > 1) decided.Clear();
                foreach (var p in decided) matches.TryAdd(p.Ask.Key, p.Reply);
                // Cache identifiers only. Edits to either message or changes to the competing asks invalidate this result.
                RecentReplyCache.Set(group.CacheKey, decided.Select(p => p.Id).ToArray(), new MemoryCacheEntryOptions {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(12), Size = 1
                });
            }
        }
        catch (Exception ex) when (IsReadFailure(ex, ct))
        {
            warnings.Add("Some recent Slack replies could not be matched. The brief will check them again.");
        }
        return matches;
    }

    private static List<BriefDirectStatement> SlackStatements(List<MessageTurn> turns, Dictionary<string, MessageTurn> answered)
    {
        // The latest outbound remains available as a possible commitment. Earlier unanswered
        // questions retain their individual message keys even after an unrelated owner message.
        var owners = EligibleStatements(turns).Where(s => s.IsOwner);
        var commitments = answered.Values.Where(t => DirectRequestEvidence.IsCommitment(t.Text))
            .Select(t => new BriefDirectStatement(t.Actor, Clip(t.Text, 1000), true, t.Key));
        var incoming = turns.Where(t => t.Pointer != null && !answered.ContainsKey(t.Key)).TakeLast(3)
            .Select(t => new BriefDirectStatement(t.Actor, Clip(t.Text, 1000), false, t.Key) { Pointer = t.Pointer });
        return owners.Concat(commitments).Concat(incoming).DistinctBy(s => s.Key).ToList();
    }
}
