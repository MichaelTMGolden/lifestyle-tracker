using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Goals;

public record GoalPreviewRequest(int? GoalId, List<int>? HabitIds, bool CountAllTime, DateOnly? StartDate, int TargetMinutes);

public record GoalPreviewResult(
    int TotalMinutes, int RecentMinutes, int RemainingMinutes, double Progress,
    List<GoalSourceDto> Sources);

public static class HourGoalPins
{
    public static async Task<bool> SetAsync(AppDbContext db, int goalId, bool pinned, CancellationToken ct = default)
    {
        if (!await db.Goals.AsNoTracking().AnyAsync(g => g.Id == goalId, ct)) return false;
        var pin = await db.HourGoalPins.FirstOrDefaultAsync(p => p.GoalId == goalId, ct);
        if (pinned && pin == null)
        {
            var order = (await db.HourGoalPins.MaxAsync(p => (int?)p.SortOrder, ct) ?? 0) + 1;
            db.HourGoalPins.Add(new HourGoalPin { GoalId = goalId, SortOrder = order, UpdatedAt = DateTimeOffset.UtcNow });
        }
        else if (!pinned && pin != null)
        {
            db.HourGoalPins.Remove(pin);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }
}

public static class GoalPreview
{
    /// <summary>
    /// Unsaved contribution total. Reads logs and returns. Does not insert, stamp
    /// completion, or save.
    /// </summary>
    public static async Task<GoalPreviewResult> ComputeAsync(AppDbContext db, GoalPreviewRequest input, DateOnly today, CancellationToken ct = default)
    {
        var ids = (input.HabitIds ?? []).Where(id => id > 0).Distinct().ToList();
        var habits = ids.Count == 0
            ? []
            : await db.Habits.AsNoTracking().Where(h => ids.Contains(h.Id)).Select(h => new { h.Id, h.Name }).ToListAsync(ct);
        if (habits.Count != ids.Count)
            throw new ArgumentException("Choose habits from this dashboard.");

        var countFrom = input.CountAllTime ? DateOnly.MinValue : input.StartDate ?? today;
        var weekAgo = today.AddDays(-6);
        var logs = ids.Count == 0
            ? []
            : await db.HabitLogs.AsNoTracking()
                .Where(l => ids.Contains(l.HabitId) && l.Minutes > 0)
                .Select(l => new { l.HabitId, l.Date, l.Minutes })
                .ToListAsync(ct);
        var byHabit = logs.GroupBy(l => l.HabitId).ToDictionary(g => g.Key, g => g.Select(x => (x.Date, x.Minutes)).ToList());
        var names = habits.ToDictionary(h => h.Id, h => h.Name);
        var sources = ids.Select(id =>
        {
            var rows = byHabit.GetValueOrDefault(id) ?? [];
            return new GoalSourceDto(id, names[id], GoalMinuteFilter.SumOnOrAfter(rows, countFrom));
        }).OrderByDescending(s => s.Minutes).ToList();
        var total = sources.Sum(s => s.Minutes);
        var recent = ids.Sum(id => GoalMinuteFilter.SumOnOrAfter(
            (byHabit.GetValueOrDefault(id) ?? []).Where(l => l.Date >= countFrom), weekAgo));
        var target = Math.Max(0, input.TargetMinutes);
        var remaining = Math.Max(0, target - total);
        var progress = target > 0 ? Math.Min(1.0, total / (double)target) : 0;
        return new GoalPreviewResult(total, recent, remaining, progress, sources);
    }
}
