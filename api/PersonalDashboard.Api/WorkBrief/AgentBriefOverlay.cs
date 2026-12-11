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
        if (revision == 0) return saved;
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

    // Apply after loading or persisting the base snapshot. A finish can then withdraw a
    // synthetic in-progress item immediately without writing over the model's source data.
    internal static WorkBriefResult Apply(WorkBriefResult? saved, IReadOnlyList<AgentLogEntry> tasks, DateOnly today)
    {
        var brief = saved ?? new WorkBriefResult(today, null, [], [], []);
        if (tasks.Count == 0) return brief;
        var since = RecentSince(today);
        var active = tasks.Where(t => t.Status == "started").ToList();
        var finished = tasks.Where(t => t.Status == "finished" && t.OccurredAt >= since).Select(LogItem).ToList();
        var activeTickets = active.Select(t => t.Ticket).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tasksByTitle = tasks.ToLookup(t => TaskTitle(t.Title), StringComparer.OrdinalIgnoreCase);

        bool SameScope(AgentLogEntry task, HashSet<string> tickets) =>
            task.Ticket != null && tickets.Count > 0 ? tickets.Contains(task.Ticket) :
            task.Status == "started" || task.OccurredAt >= since;

        bool StillActionable(BriefItem item)
        {
            if (item.IsRequestedReview) return true;
            var tickets = Tickets(item);
            var title = TaskTitle(item.Title);
            // A finish closes this agent task only. The Jira ticket can still have other work.
            if (title.Length > 0 && tasksByTitle[title].Any(t => SameScope(t, tickets)))
                return false;
            // Replies, decisions and approvals can remain due while implementation is in progress.
            return tickets.Count != 1 || !activeTickets.Contains(tickets.Single()) || SeparateObligation().IsMatch(item.Title.Trim());
        }

        var actions = Actions(brief).Where(StillActionable).ToList();
        var progress = active.Select(LogItem).ToList();
        foreach (var existing in brief.InProgress)
        {
            var title = TaskTitle(existing.Title);
            var tickets = Tickets(existing);
            if (title.Length > 0 && tasksByTitle[title].Any(t => t.Status == "finished" && SameScope(t, tickets)) &&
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
        var result = TicketKey().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (result.Count > 0) return result;
        foreach (var source in item.Sources.Where(s => s.Label.StartsWith("Jira · ", StringComparison.Ordinal)))
            foreach (Match match in TicketKey().Matches(source.Label)) result.Add(match.Value);
        return result;
    }
}
