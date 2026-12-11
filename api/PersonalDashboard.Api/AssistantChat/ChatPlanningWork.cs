using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatPlanningWork
{
    internal sealed record CompletedGoal(string Habit, string Title);
    internal sealed record CompletedStep(string Habit, string Goal, string Title);
    internal sealed record Evidence(IReadOnlyList<string> CompletedTodosToday, bool CompletedTodoListTruncated,
        IReadOnlyList<CompletedGoal> CompletedGoalsToday, bool CompletedGoalListTruncated,
        IReadOnlyList<CompletedStep> CompletedGoalStepsToday, bool CompletedGoalStepListTruncated,
        IReadOnlyList<string> AgentCoveredCandidates);

    internal static async Task<Evidence> ReadAsync(AppDbContext db, ClientClock clock, WorkBriefResult? work,
        IEnumerable<string> candidateTitles, CancellationToken ct)
    {
        const int limit = 24;
        var completed = await db.TodoItems.AsNoTracking()
            .Where(t => t.CompletedAt >= clock.TodayStartUtc && t.CompletedAt <= clock.UtcNow)
            .OrderByDescending(t => t.CompletedAt).ThenBy(t => t.Id)
            .Select(t => t.Title).Take(limit + 1).ToListAsync(ct);

        // A goal leaves Focus when it is finished. Its own completion day is the evidence.
        var goals = db.SkillGoals.AsNoTracking();
        var completedGoals = await goals.Where(g => g.DoneOn == clock.Today)
            .OrderBy(g => g.Habit!.Name).ThenBy(g => g.Id).Take(limit + 1)
            .Select(g => new CompletedGoal(ChatDashboardArea.Clip(g.Habit!.Name)!, ChatDashboardArea.Clip(g.Title)!))
            .ToListAsync(ct);
        var completedSteps = await (from g in goals
            from step in g.Steps
            where step.DoneOn == clock.Today
            orderby g.Habit!.Name, g.Id, step.Position, step.Id
            select new { Habit = g.Habit!.Name, Goal = g.Title, step.Title }).Take(limit + 1)
            .Select(s => new CompletedStep(ChatDashboardArea.Clip(s.Habit)!, ChatDashboardArea.Clip(s.Goal)!,
                ChatDashboardArea.Clip(s.Title)!)).ToListAsync(ct);

        // The brief already carries the latest shared log, including unticketed and pre-PR work.
        // Compare with the full lists before the chat overview shortens them for display.
        var covered = Array.Empty<string>();
        if (work != null)
        {
            static IEnumerable<AgentBriefOverlay.Claim> Claims(IEnumerable<BriefItem> items, bool active) =>
                items.Where(i => i.AgentLog != null)
                    .Select(i => new AgentBriefOverlay.Claim(i.Title, i.AgentLog!.Ticket, active, i.AgentLog.At));

            var dublinDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkCalendar.Dublin));
            var claims = new AgentBriefOverlay.Claims(
                [.. Claims(work.InProgress, true), .. Claims(work.AgentFinished, false)], dublinDay);
            covered = candidateTitles.Distinct(StringComparer.OrdinalIgnoreCase).Where(claims.Covers)
                .Select(title => ChatDashboardArea.Clip(title)!).ToArray();
        }
        return new(completed.Take(limit).Select(title => ChatDashboardArea.Clip(title)!).ToArray(), completed.Count > limit,
            completedGoals.Take(limit).ToArray(), completedGoals.Count > limit,
            completedSteps.Take(limit).ToArray(), completedSteps.Count > limit, covered);
    }
}
