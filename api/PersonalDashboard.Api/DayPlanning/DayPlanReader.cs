using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.DayPlanning;

internal static partial class DayPlanReader
{
    internal static async Task<PlanInputs> ReadAsync(AppDbContext db, IHttpClientFactory clients,
        IConfiguration config, ClientClock clock, WorkBriefResult? brief, CancellationToken ct,
        IWorkTokenSource? tokens = null, ChatPlanningWindow.WorkCoverage? workMeetings = null)
    {
        var mode = await LightDayPlan.ReadModeAsync(db, clock.Today, ct);
        var day = clock.Today;
        var dublinDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkCalendar.Dublin));
        var timers = await db.HabitTimers.AsNoTracking().OrderBy(t => t.StartedAt)
            .Select(t => new { t.HabitId, t.Habit!.Name }).ToListAsync(ct);
        var (events, notice) = await CalendarAsync(db, clients, config, clock, brief, tokens, workMeetings, ct);

        // The caller supplies the visible snapshot (fresh agent overlay, checked-off items
        // removed). Reuse its ownership signals for local tasks that mention the same work.
        var claims = Coverage(brief, dublinDay);
        var candidates = new List<PlanCandidate>();
        await AddTasksAsync(db, day, candidates, claims, ct);
        var completed = await AddHabitsAsync(db, day, timers.Select(t => t.HabitId).ToHashSet(), candidates, claims, ct);
        if (brief != null) AddWork(brief, dublinDay, candidates, claims);
        var context = completed.Count == 0 ? null : "Already logged today: " + string.Join(", ", completed.Take(12));
        return new(candidates, events, mode, notice, context, timers.Count == 0 ? null : Clip(timers[0].Name));
    }

    private static AgentBriefOverlay.Claims Coverage(WorkBriefResult? brief, DateOnly day)
    {
        static IEnumerable<AgentBriefOverlay.Claim> Claims(IEnumerable<BriefItem> items, bool active) =>
            items.Where(i => i.AgentLog != null)
                .Select(i => new AgentBriefOverlay.Claim(i.Title, i.AgentLog!.Ticket, active, i.AgentLog.At));

        return brief == null ? new([], day) : new([.. Claims(brief.InProgress, true), .. Claims(brief.AgentFinished, false)], day);
    }

    private static async Task AddTasksAsync(AppDbContext db, DateOnly day, List<PlanCandidate> candidates,
        AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        // Plan uses UTC-anchored dates for deadlines, and local dates for scheduling.
        var tomorrow = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var tasks = await db.TodoItems.AsNoTracking()
            .Where(t => t.CompletedAt == null && (t.DueAt < tomorrow || t.PlannedFor <= day ||
                (t.IsPriority && t.PlannedFor == null)))
            .OrderByDescending(t => t.DueAt < tomorrow).ThenByDescending(t => t.IsPriority)
            .ThenByDescending(t => t.PlannedFor == day).ThenBy(t => t.Priority)
            .ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Title, t.DueAt, t.PlannedFor, t.IsPriority }).Take(36).ToListAsync(ct);
        foreach (var t in tasks.Where(t => !claims.Covers(t.Title)).Take(12))
        {
            var due = t.DueAt is { } deadline ? DateOnly.FromDateTime(deadline.UtcDateTime) : (DateOnly?)null;
            var detail = due == day ? "Due today" : due < day ? $"Overdue since {due:dd MMM}" :
                t.IsPriority ? "Priority task" : t.PlannedFor < day ? "Carried over" : "Planned for today";
            candidates.Add(new($"task-{t.Id}", "task", t.Id.ToString(), Clip(t.Title), detail, 15, Urgent: due <= day,
                Evidence: $"Due {due:yyyy-MM-dd}, planned {t.PlannedFor:yyyy-MM-dd}, priority {t.IsPriority}"));
        }
        var daily = await db.DailyTodos.AsNoTracking().Where(t => t.Date == day && !t.Done)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Title }).Take(36).ToListAsync(ct);
        foreach (var t in daily.Where(t => !claims.Covers(t.Title)).Take(12))
            candidates.Add(new($"daily-{t.Id}", "daily", t.Id.ToString(), Clip(t.Title), "Today’s checklist", 10));
    }

    private static async Task<List<string>> AddHabitsAsync(AppDbContext db, DateOnly day, HashSet<int> running,
        List<PlanCandidate> candidates, AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().Where(s => s.StartsOn <= day && (s.EndsOn == null || s.EndsOn >= day))
            .OrderByDescending(s => s.StartsOn).FirstOrDefaultAsync(ct);
        var goals = await db.SkillGoals.AsNoTracking()
            .Where(g => g.Placement == "focus" && g.DoneOn == null && !g.Habit!.Archived)
            .Select(g => new { g.Id, g.HabitId, g.Title, g.CountTarget, g.CountValue, g.CountUnit,
                Step = g.Steps.Where(s => s.DoneOn == null).OrderBy(s => s.Position).ThenBy(s => s.Id)
                    .Select(s => s.Title).FirstOrDefault() }).ToDictionaryAsync(g => g.HabitId, ct);
        var since = day.AddDays(-6);
        var monday = HabitCadencePolicy.WeekStart(day);
        var habits = await db.Habits.AsNoTracking().Where(h => !h.Archived)
            .Select(h => new {
                h.Id, h.Name, h.TracksTime, h.Cadence, h.TargetPerPeriod,
                Last = h.Logs.Where(l => l.Date <= day && (l.Completed || l.Minutes > 0)).Max(l => (DateOnly?)l.Date),
                Week = h.Logs.Count(l => l.Date >= monday && l.Date <= day && l.Completed),
                Recent = h.Logs.Count(l => l.Date >= since && l.Date <= day && (l.Completed || l.Minutes > 0)),
                Minutes = h.Logs.Where(l => l.Date >= since && l.Date <= day).Sum(l => (int?)l.Minutes) ?? 0,
                Today = h.Logs.Where(l => l.Date == day).Sum(l => (int?)l.Minutes) ?? 0
            }).ToListAsync(ct);
        var open = habits.Where(h => h.Last != day && !running.Contains(h.Id) &&
                (season == null || season.HabitIds.Contains(h.Id)) &&
                (h.Cadence != "weekly" || h.Week < h.TargetPerPeriod) && !claims.Covers(h.Name))
            .OrderByDescending(h => goals.ContainsKey(h.Id)).ThenBy(h => h.Recent).ThenBy(h => h.Last).ThenBy(h => h.Id);
        foreach (var h in open.Take(12))
        {
            var g = goals.GetValueOrDefault(h.Id);
            if (g != null && (claims.Covers(g.Title) || g.Step != null && claims.Covers(g.Step))) continue;
            var last = h.Last is { } date ? $"last logged {date:dd MMM}" : "no previous log";
            var target = h.Cadence == "weekly" ? $"{h.Week}/{h.TargetPerPeriod} days this week" : "Daily";
            var progress = g?.CountTarget == null ? "" : $", {g.CountValue}/{g.CountTarget} {g.CountUnit}";
            var detail = g == null ? $"{target} · {last}" : g.Step == null ? g.Title : $"{Clip(g.Title, 120)} · {g.Step}";
            candidates.Add(new($"habit-{h.Id}", "habit", h.Id.ToString(), Clip(h.Name), Clip(detail, 280),
                h.TracksTime ? (g == null ? 15 : 25) : 5, GoalId: g?.Id, TracksTime: h.TracksTime,
                Evidence: $"{target}, {last}, {h.Recent} days and {h.Minutes} min in the last 7 days{progress}"));
        }
        return habits.Where(h => h.Last == day).OrderBy(h => h.Id)
            .Select(h => Clip(h.Name, 60) + (h.Today > 0 ? $" ({h.Today} min)" : "")).ToList();
    }

    private static void AddWork(WorkBriefResult brief, DateOnly day, List<PlanCandidate> candidates, AgentBriefOverlay.Claims claims)
    {
        if (brief.Day == day)
        {
            var visible = DirectWorkActions.Filter(brief);
            var owed = visible.First == null ? visible.Owe : visible.Owe.Prepend(visible.First);
            foreach (var item in owed.DistinctBy(i => i.Key).Where(i => !claims.Covers(i)).Take(8))
            {
                var detail = item.RequestedBy is { Length: > 0 } who ? $"Requested by {who}" : "Direct request";
                candidates.Add(new($"brief-{item.Key}", "brief", item.Key, Clip(item.Title), Clip(detail),
                    item.DirectRequestKind == "deliverable" ? 25 : 10, Work: true, Evidence: Clip(item.Reason, 200)));
            }
        }
        // Promises outlive the snapshot that recorded the original question.
        foreach (var p in brief.Promises.Where(p => p.CompletedAt == null && !claims.Covers(p.Title) &&
                     !DirectWorkActions.IsExcludedTask(p.Title, "")).Take(4))
            candidates.Add(new($"promise-{p.Id}", "promise", p.Id, Clip(p.Title), "Open promise", 15,
                Work: true, Evidence: $"Promised {p.CreatedAt:yyyy-MM-dd} · {Clip(p.SourceTitle, 100)}"));
    }

    private static string Clip(string value, int limit = 180) =>
        value.Length <= limit ? value : value[..(limit - 1)] + "…";
}
