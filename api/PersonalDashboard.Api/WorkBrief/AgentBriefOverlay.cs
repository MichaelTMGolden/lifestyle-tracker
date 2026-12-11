using System.Text.RegularExpressions;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.WorkBrief;

internal static partial class AgentBriefOverlay
{
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])([A-Z][A-Z0-9_]*-[1-9][0-9]*)(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TicketKey();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex Punctuation();

    [GeneratedRegex(@"^(?:start(?: work on)?|begin(?: work on)?|resume(?: work on)?|continue(?: work on)?|work on|pick up) ")]
    private static partial Regex StartPrefix();

    [GeneratedRegex(@"^(?:review|approve|reply|respond|confirm|decide|unblock|follow[ -]up|sign[ -]off)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeparateObligation();

    internal static async Task<WorkBriefResult?> ReadAsync(WorkBriefResult? saved, AppDbContext db, CancellationToken ct)
    {
        // Read revision first so a racing upload is either included now or picked up by
        // the next change check. Never claim a newer revision than the data we read.
        var revision = await AgentLogStore.RevisionAsync(db, ct);
        if (revision == 0) return saved == null ? null : DirectWorkActions.Filter(saved);
        var today = WorkBriefGenerator.Today;
        var relevant = saved == null ? [] : Actions(saved).Concat(saved.InProgress).SelectMany(Tickets)
            .Select(t => t.ToUpperInvariant()).Distinct().ToArray();
        var tasks = await AgentLogStore.LatestAsync(db, ct, RecentSince(today), relevant);
        var result = Apply(saved, tasks, today);
        return result with { AgentLogRevision = revision };
    }

    private static DateTimeOffset RecentSince(DateOnly today) =>
        TimeZoneInfo.ConvertTimeToUtc(today.AddDays(-6).ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin);

    private static IEnumerable<BriefItem> Actions(WorkBriefResult brief) =>
        brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First);

    internal sealed record Claim(string Title, string? Ticket, bool Active, DateTimeOffset At);

    // Use the same ownership rules for the work brief and for personal dashboard tasks.
    internal sealed class Claims
    {
        private readonly ILookup<string, Claim> byTitle;
        private readonly HashSet<string> activeTickets;
        private readonly DateTimeOffset since;

        internal Claims(IReadOnlyCollection<Claim> claims, DateOnly today)
        {
            byTitle = claims.ToLookup(t => TaskTitle(t.Title), StringComparer.OrdinalIgnoreCase);
            activeTickets = claims.Where(t => t.Active).Select(t => t.Ticket).OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            since = RecentSince(today);
        }

        internal bool Covers(BriefItem item) =>
            !(item.IsTrackedQuestion && DirectWorkActions.IsIndependent(item)) &&
            Covers(item.Title, Tickets(item), DirectWorkActions.IsIndependent(item));

        // A personal to-do is already an explicit owner instruction. Recognize distinct
        // replies and decisions, while any code review on the agent's ticket stays covered.
        internal bool Covers(string title) => Covers(title, TicketSet(title),
            SeparateObligation().IsMatch(title.Trim()) && !DirectWorkActions.IsExcludedTask(title, ""));

        private bool Covers(string title, HashSet<string> tickets, bool independent)
        {
            if (MatchesTitle(TaskTitle(title), tickets)) return true;
            // Replies, decisions and approvals can remain due while implementation is in progress.
            return tickets.Overlaps(activeTickets) && !independent;
        }

        internal bool MatchesTitle(string title, HashSet<string> tickets, bool finishedOnly = false) =>
            title.Length > 0 && byTitle[title].Any(t => (!finishedOnly || !t.Active) &&
                (t.Ticket != null && tickets.Count > 0 ? tickets.Contains(t.Ticket) : t.Active || t.At >= since));
    }

    // Apply after loading or persisting the base snapshot. A finish can then withdraw a
    // synthetic in-progress item immediately without writing over the model's source data.
    internal static WorkBriefResult Apply(WorkBriefResult? saved, IReadOnlyList<AgentLogEntry> tasks, DateOnly today)
    {
        var brief = saved == null ? new WorkBriefResult(today, null, [], [], []) : DirectWorkActions.Filter(saved);
        if (tasks.Count == 0) return brief;
        var since = RecentSince(today);
        var active = tasks.Where(t => t.Status == "started").ToList();
        var finished = tasks.Where(t => t.Status == "finished" && t.OccurredAt >= since).Select(LogItem).ToList();
        var claims = new Claims(tasks.Select(t => new Claim(t.Title, t.Ticket, t.Status == "started", t.OccurredAt)).ToList(), today);
        var actions = Actions(brief).Where(item => !claims.Covers(item)).ToList();
        var progress = active.Select(LogItem).ToList();
        foreach (var existing in brief.InProgress)
        {
            var title = TaskTitle(existing.Title);
            var tickets = Tickets(existing);
            if (claims.MatchesTitle(title, tickets, finishedOnly: true) &&
                !existing.Sources.Any(s => s.Label.StartsWith("Jira · ", StringComparison.Ordinal) || s.Label.StartsWith("GitHub", StringComparison.Ordinal)))
                continue;
            var same = title.Length == 0 ? -1 : progress.FindIndex(p => p.AgentLog != null && p.Sources.Count == 0 &&
                TaskTitle(p.Title) == title && (tickets.Count == 0 || p.AgentLog.Ticket == null || tickets.Contains(p.AgentLog.Ticket)));
            if (same < 0) progress.Add(existing);
            else progress[same] = existing with { AgentLog = progress[same].AgentLog };
        }
        return brief with { First = actions.FirstOrDefault(), Owe = actions.Skip(1).ToList(), InProgress = progress, AgentFinished = finished };
    }

    private static BriefItem LogItem(AgentLogEntry task) =>
        new($"agent_{task.TaskId:N}", task.Title,
            task.Status == "started" ? $"{task.Agent} is working on this task." : "Marked finished in the agent log.", [])
        { AgentLog = new(task.Agent, task.Ticket, task.OccurredAt, task.Note, task.Actor) };

    private static string TaskTitle(string title)
    {
        var normalized = Punctuation().Replace(TicketKey().Replace(title, " "), " ").Trim().ToLowerInvariant();
        return StartPrefix().Replace(normalized, "", 1);
    }

    private static HashSet<string> Tickets(BriefItem item)
    {
        // Prefer the candidate's actual tracker references and title. General email and
        // Slack sources can mention other tickets in the same thread.
        var text = item.Title + " " + string.Join(' ', item.TrackerReferences.Where(r => !r.Contains('#')));
        var result = TicketSet(text);
        if (result.Count > 0) return result;
        foreach (var source in item.Sources.Where(s => s.Label.StartsWith("Jira · ", StringComparison.Ordinal)))
            foreach (Match match in TicketKey().Matches(source.Label)) result.Add(match.Value);
        return result;
    }

    private static HashSet<string> TicketSet(string text) =>
        TicketKey().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
