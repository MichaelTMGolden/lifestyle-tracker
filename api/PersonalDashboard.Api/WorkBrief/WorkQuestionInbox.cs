using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.WorkBrief;

// Keep one encrypted inbox per connection. Refresh owns the daily-brief database lock for
// the whole read/classify/save cycle. Manual completions have independent, idempotent keys.
internal sealed class WorkQuestionInbox
{
    internal sealed record Entry(BriefItem Item, QuestionPointer Pointer, DateTimeOffset LastAttempt);
    internal sealed class ProviderState
    {
        public string? Cursor { get; set; }
        public List<Entry> Open { get; set; } = [];
        public Dictionary<string, DateTimeOffset> Answered { get; set; } = [];
        public Dictionary<string, VerifiedSlackFollowUp> Replies { get; set; } = [];
    }

    private readonly Dictionary<string, ProviderState> states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> candidateCursors = [];
    private readonly Dictionary<string, QuestionPointer> pointers = [];
    private readonly Dictionary<string, BriefSource> bookmarks = [];
    private readonly HashSet<string> unavailableBookmarks = [];
    private readonly List<BriefItem> newQuestions = [];
    private readonly Dictionary<string, int> scanned = [];
    private bool classified;
    internal Func<QuestionPointer, CancellationToken, Task<(QuestionPointer Pointer, BriefSource Link)>>? ResolveSlackBookmark { private get; set; }
    private readonly HashSet<string> done;
    internal List<string> Warnings { get; } = [];
    private DateTimeOffset Now { get; }
    private WorkQuestionInbox(DateTimeOffset now, HashSet<string> doneKeys) { Now = now; done = doneKeys; }

    private static string StorageKey(string provider) => "daily-brief.questions.v1." + provider.ToLowerInvariant();

    internal static async Task<VerifiedSlackFollowUp?> FindReplyAsync(string key, AppDbContext db, CancellationToken ct)
    {
        var value = await db.AppSecrets.AsNoTracking().Where(s => s.Key == StorageKey("Slack"))
            .Select(s => s.Value).SingleOrDefaultAsync(ct);
        if (value == null) return null;
        var state = JsonSerializer.Deserialize<ProviderState>(SecretCrypto.Decrypt(value)
            ?? throw new InvalidOperationException("The saved Slack question inbox could not be read."));
        return state?.Replies.GetValueOrDefault(key);
    }

    internal static async Task<WorkQuestionInbox> LoadAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var inbox = new WorkQuestionInbox(now, await WorkQuestionCompletion.DoneAsync(db, ct, pruneAt: now));
        foreach (var provider in new[] { "Gmail", "Slack" })
        {
            var row = await db.AppSecrets.FindAsync([StorageKey(provider)], ct);
            var state = row == null ? new ProviderState() :
                JsonSerializer.Deserialize<ProviderState>(SecretCrypto.Decrypt(row.Value)
                    ?? throw new InvalidOperationException("The saved question inbox could not be read."))
                    ?? throw new InvalidOperationException("The saved question inbox is incomplete.");
            state.Open.RemoveAll(e => inbox.done.Contains(e.Item.Key));
            // Closed keys only guard against rediscovery. Open questions have no expiry.
            foreach (var key in state.Answered.Where(kv => kv.Value < now.AddDays(-91)).Select(kv => kv.Key).ToList())
                state.Answered.Remove(key);
            foreach (var key in state.Replies.Where(kv => kv.Value.RepliedAt < now.AddDays(-91)).Select(kv => kv.Key).ToList())
                state.Replies.Remove(key);
            inbox.states.Add(provider, state);
        }
        return inbox;
    }

    internal QuestionHistoryRequest Request(string provider, string? slackTeam = null)
    {
        var state = states[provider];
        if (provider == "Slack" && !string.IsNullOrEmpty(slackTeam))
        {
            var conflicts = state.Replies.GroupBy(kv => kv.Value.ReplyUrl).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            foreach (var (key, proof) in conflicts)
            {
                if (proof.Reopen(key, slackTeam) is not { } entry) continue;
                state.Replies.Remove(key);
                state.Answered.Remove(key);
                if (!done.Contains(key) && state.Open.All(e => e.Item.Key != key)) state.Open.Add(entry);
            }
        }
        var watches = state.Open.OrderBy(e => e.LastAttempt).ThenBy(e => e.Item.Key, StringComparer.Ordinal)
            .Take(provider == "Slack" ? 6 : 12).Select(e => new QuestionWatch(e.Item.Key, e.Pointer, RequestedBy: e.Item.RequestedBy)).ToList();
        return new(Now, Now.AddDays(-90), state.Cursor, watches) {
            ReservedReplies = state.Replies.GroupBy(kv => new Uri(kv.Value.ReplyUrl).AbsolutePath)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Key)
        };
    }

    internal void Received(string provider, QuestionHistoryRequest request, QuestionHistoryRead read)
    {
        var state = states[provider];
        var attempted = request.Open.Select(w => w.Key).ToHashSet();
        var rejected = provider == "Slack" ? RememberSlackReplies(read.ReplyPointers) : [];
        foreach (var key in read.AnsweredKeys.Where(key => !rejected.Contains(key)))
            state.Answered[key] = Now;
        state.Open.RemoveAll(e => state.Answered.ContainsKey(e.Item.Key));
        for (int i = 0; i < state.Open.Count; i++)
            if (attempted.Contains(state.Open[i].Item.Key))
                state.Open[i] = state.Open[i] with { LastAttempt = Now };
        candidateCursors[provider] = read.Cursor;
        if (read.Scanned.HasValue) scanned[provider] = read.Scanned.Value;
        Warnings.AddRange(read.Warnings);
        if (state.Open.Any(e => !attempted.Contains(e.Item.Key)))
            Warnings.Add($"More saved {provider} questions will be checked for replies on the next refresh.");
    }

    internal void Observe(IEnumerable<BriefEvidence> offered)
    {
        foreach (var evidence in offered)
        {
            if (evidence.Provider == "Slack") RememberSlackReplies(evidence.VerifiedSlackReplies);
            foreach (var statement in evidence.DirectStatements)
                if (!statement.IsOwner && statement.Pointer is { } pointer)
                    pointers[statement.Key] = pointer;
        }
    }

    private HashSet<string> RememberSlackReplies(IReadOnlyDictionary<string, QuestionPointer> replies)
    {
        var rejected = new HashSet<string>();
        if (replies.Count == 0) return rejected;
        var state = states["Slack"];
        var reused = replies.GroupBy(kv => kv.Value).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var entry in state.Open.Where(e => replies.ContainsKey(e.Item.Key)).ToList())
        {
            var pointer = replies[entry.Item.Key];
            var proof = VerifiedSlackFollowUp.From(entry, pointer);
            if (proof == null || reused.Contains(pointer) || state.Replies.Any(kv => kv.Key != entry.Item.Key && kv.Value.ReplyUrl == proof.ReplyUrl))
            {
                rejected.Add(entry.Item.Key);
                continue;
            }
            state.Replies[entry.Item.Key] = proof;
            state.Answered[entry.Item.Key] = Now;
            state.Open.Remove(entry);
        }
        return rejected;
    }

    internal async Task ClassifyHistoryAsync(HttpClient client, IConfiguration config, IEnumerable<BriefEvidence> history,
        WorkBriefTrackers trackers, IReadOnlyList<BriefFeedbackInput> feedback, DateOnly day, CancellationToken ct)
    {
        var known = states.Values.SelectMany(s => s.Open.Select(o => o.Item.Key).Concat(s.Answered.Keys)).Concat(done).ToHashSet();
        var candidates = history.Where(e => e.DirectStatements.Count == 1 && !known.Contains(e.DirectStatements[0].Key))
            .DistinctBy(e => e.DirectStatements[0].Key).ToList();
        try
        {
            var items = await WorkQuestionClassifier.ClassifyAsync(client, config, candidates, feedback, day, ct);
            var sources = candidates.ToDictionary(e => e.DirectStatements[0].Key);
            foreach (var item in items)
            {
                var source = sources[item.Key];
                if (!trackers.TryResolveRow([source.Key], item.Title, item.Reason, out var verified)) continue;
                var refs = trackers.ActionReferences(verified, item.Title, item.Reason, [source]);
                if (refs.Length > 0 && (verified.Count == 0 || verified.Any(t => t.State != "open")) &&
                    !DirectWorkActions.IsIndependent(item)) continue;
                newQuestions.Add(item with { TrackerReferences = refs });
            }
            classified = true;
        }
        catch (Exception ex) when (ex is WorkBriefException || WorkBriefSources.IsReadFailure(ex, ct))
        {
            foreach (var (provider, cursor) in candidateCursors)
                if (!candidates.Any(e => e.Provider == provider)) states[provider].Cursor = cursor;
            Warnings.Add("The older questions on this page could not be assessed. The next refresh will retry them.");
        }
    }

    internal async Task PrepareAsync(WorkBriefResult brief, CancellationToken ct)
    {
        var slack = states["Slack"];
        var actions = brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First);
        foreach (var item in actions.Concat(newQuestions).Where(i => i.IsTrackedQuestion).DistinctBy(i => i.Key))
        {
            if (!pointers.TryGetValue(item.Key, out var pointer) || pointer.Provider != "Slack" ||
                slack.Answered.ContainsKey(item.Key) || done.Contains(item.Key)) continue;
            var existing = slack.Open.FirstOrDefault(e => e.Item.Key == item.Key);
            if (existing != null)
            {
                bookmarks[item.Key] = existing.Item.Sources[0];
                pointers[item.Key] = existing.Pointer;
                continue;
            }
            try
            {
                if (ResolveSlackBookmark == null) throw new InvalidOperationException();
                var canonical = await ResolveSlackBookmark(pointer, ct);
                pointers[item.Key] = canonical.Pointer;
                bookmarks[item.Key] = canonical.Link;
            }
            catch (Exception ex) when (WorkBriefSources.IsReadFailure(ex, ct))
            {
                unavailableBookmarks.Add(item.Key);
                candidateCursors.Remove("Slack");
                Warnings.Add("A Slack message link could not be verified. The question will be checked again.");
            }
        }
        if (classified) AcceptPages();
    }

    internal void AcceptPages()
    {
        foreach (var (provider, cursor) in candidateCursors) states[provider].Cursor = cursor;
    }

    internal WorkBriefResult Apply(WorkBriefResult brief, IEnumerable<BriefFeedbackInput>? feedback = null)
    {
        var open = new Dictionary<string, BriefItem>();
        var closed = states.Values.SelectMany(s => s.Answered.Keys).Concat(done).ToHashSet();
        var actions = brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First);
        foreach (var candidate in actions.Concat(newQuestions).Where(i => !closed.Contains(i.Key) && !unavailableBookmarks.Contains(i.Key)))
        {
            var item = bookmarks.TryGetValue(candidate.Key, out var link) ? candidate with { Sources = [link] } : candidate;
            open.TryAdd(item.Key, item);
            if (!item.IsTrackedQuestion || !pointers.TryGetValue(item.Key, out var pointer)) continue;
            var saved = states[pointer.Provider].Open;
            var index = saved.FindIndex(e => e.Item.Key == item.Key);
            if (index < 0) saved.Add(new(item, pointer, Now));
            else saved[index] = saved[index] with { Item = item };
        }
        foreach (var entry in states.Values.SelectMany(s => s.Open).OrderBy(e => e.Item.AskedAt).ThenBy(e => e.Item.Key, StringComparer.Ordinal))
            if (!closed.Contains(entry.Item.Key)) open.TryAdd(entry.Item.Key, entry.Item);
        // The existing one-day “Already handled” feedback still hides a reminder for that day.
        // Mark done is the separate permanent, message-specific disposition.
        var hiddenToday = (feedback ?? []).Where(n => n.Scope == "once" && n.Target == "item" &&
            string.Equals(n.Text.Trim().TrimEnd('.'), "Already handled", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.ItemKey).ToHashSet();
        var visible = open.Values.Where(i => !hiddenToday.Contains(i.Key)).ToList();
        return brief with { First = visible.FirstOrDefault(), Owe = visible.Skip(1).ToList(), QuestionScan = scanned,
            VerifiedSlackFollowUps = states["Slack"].Replies.Values.Where(r => r.RepliedAt >= Now.AddDays(-91))
                .OrderByDescending(r => r.RepliedAt).ThenBy(r => r.QuestionUrl, StringComparer.Ordinal).ToList(),
            Warnings = brief.Warnings.Concat(Warnings).Distinct().ToList() };
    }

    internal async Task SaveAsync(AppDbContext db, CancellationToken ct)
    {
        foreach (var (provider, state) in states)
        {
            var key = StorageKey(provider);
            var row = await db.AppSecrets.FindAsync([key], ct);
            if (row == null && state.Cursor == null && state.Open.Count == 0 && state.Answered.Count == 0) continue;
            var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(state));
            if (row == null) db.AppSecrets.Add(new AppSecret { Key = key, Value = value });
            else row.Value = value;
        }
    }

    internal static async Task ClearAsync(AppDbContext db, string source, CancellationToken ct)
    {
        if (source is not ("gmail" or "slack")) return;
        var row = await db.AppSecrets.FindAsync([StorageKey(source)], ct);
        if (row != null) db.AppSecrets.Remove(row);
        await WorkQuestionCompletion.ClearAsync(db, source, ct);
        await WorkOweItems.ClearAsync(source, db, ct);
    }
}
