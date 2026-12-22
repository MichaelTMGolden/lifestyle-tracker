using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.Goals;

public record GoalSourceDto(int HabitId, string Name, int Minutes);

/// <summary>
/// A goal plus its computed pacing/projection. Returned by GET /api/goals and
/// reused by the GoalOffPace alert detector. Pace fields are null when the goal
/// has no TargetDate (plain ETA projection only).
/// </summary>
public record GoalPacing(
    int Id, string Name, int TargetMinutes, string? ColorHex,
    DateOnly? StartDate, DateOnly? TargetDate,
    int AccumulatedMinutes, double Progress, int RemainingMinutes, int WeeklyMinutes,
    double DailyRateMinutes, double LifetimeDailyRateMinutes,
    DateOnly? ProjectedDate,
    double? RequiredDailyRateMinutes, string? PaceStatus, double? PaceDeltaMinutesPerDay,
    double? ExpectedFraction, int? ProjectedVsTargetDays, int? PaceGapDays,
    string State, DateOnly? CompletedOn, bool Archived, bool CountAllTime,
    List<GoalSourceDto> Sources, bool SetupPending = false, bool Pinned = false, int SevenDayMinutes = 0);

/// <summary>The same inclusive date filter used by goal pacing. Positive minutes only are loaded by the caller.</summary>
public static class GoalMinuteFilter
{
    public static int SumOnOrAfter(IEnumerable<(DateOnly Date, int Minutes)> logs, DateOnly fromInclusive) =>
        logs.Where(l => l.Date >= fromInclusive).Sum(l => l.Minutes);
}

public static class GoalPacingService
{
    /// <summary>
    /// Compute pacing for every non-archived goal as of <paramref name="today"/>.
    /// dailyRate uses a trailing 28-day window; lifetimeDailyRate uses days since
    /// the plan start. (Thresholds like the 28-day window could become tunable later.)
    /// </summary>
    public static async Task<List<GoalPacing>> ComputeAsync(AppDbContext db, DateOnly today)
    {
        // Reads can stamp or clear CompletedOn. Serialize with edits and retirement.
        await using var tx = await HourGoalWrites.LockAsync(db);
        var since28 = today.AddDays(-28);
        // Existing clients include the same weekday a week ago in weeklyMinutes.
        // The dashboard explicitly labels its separate window as seven dates.
        var weekAgo = today.AddDays(-7);
        var sevenDayStart = today.AddDays(-6);

        var goals = await db.Goals
            .Include(g => g.Sources).ThenInclude(s => s.Habit)
            .OrderByDescending(g => g.TargetMinutes)
            .ToListAsync();

        var pinnedIds = (await db.HourGoalPins.AsNoTracking().Select(p => p.GoalId).ToListAsync()).ToHashSet();
        var feederHabitIds = goals.SelectMany(g => g.Sources).Select(s => s.HabitId).Distinct().ToList();
        var logRows = feederHabitIds.Count == 0
            ? []
            : await db.HabitLogs.AsNoTracking()
                .Where(l => feederHabitIds.Contains(l.HabitId) && l.Minutes > 0)
                .Select(l => new { l.HabitId, l.Date, l.Minutes })
                .ToListAsync();
        var logsByHabit = logRows
            .GroupBy(l => l.HabitId)
            .ToDictionary(grp => grp.Key, grp => grp.Select(x => (x.Date, x.Minutes)).ToList());

        var result = new List<GoalPacing>();
        var newlyCompleted = false;
        foreach (var g in goals)
        {
            // The goal's own timeline start (drives the on-track pace); defaults to creation.
            var start = g.StartDate ?? today;
            // Where minutes start counting toward the target:
            //   Total      → all-time (every feeder minute ever logged counts).
            //   Additional → only minutes logged on/after the start date.
            var countFrom = g.CountAllTime ? DateOnly.MinValue : start;
            var feeders = g.Sources.Where(s => s.Habit is not null).ToList();
            var sources = feeders
                .Select(s =>
                {
                    var hLogs = logsByHabit.GetValueOrDefault(s.HabitId);
                    var mins = hLogs is null ? 0 : GoalMinuteFilter.SumOnOrAfter(hLogs, countFrom);
                    return new GoalSourceDto(s.HabitId, s.Habit!.Name, mins);
                })
                .OrderByDescending(s => s.Minutes)
                .ToList();

            var accumulated = sources.Sum(s => s.Minutes);
            var remaining = Math.Max(0, g.TargetMinutes - accumulated);
            var progress = g.TargetMinutes > 0 ? Math.Min(1.0, accumulated / (double)g.TargetMinutes) : 0;

            var logs = feeders
                .SelectMany(s => logsByHabit.GetValueOrDefault(s.HabitId) ?? [])
                .Where(l => l.Date >= countFrom)
                .ToList();
            var weekly = GoalMinuteFilter.SumOnOrAfter(logs, weekAgo);
            var sevenDays = logs.Where(l => l.Date >= sevenDayStart && l.Date <= today).Sum(l => l.Minutes);
            var dailyRate = GoalMinuteFilter.SumOnOrAfter(logs, since28) / 28.0;

            // Lifetime rate spans since the goal started (additional) or since the
            // earliest counted log (total).
            var earliest = logs.Count > 0 ? logs.Min(l => l.Date) : (DateOnly?)null;
            var rateStart = g.CountAllTime ? (earliest ?? start) : start;
            var daysActive = Math.Max(1, today.DayNumber - rateStart.DayNumber);
            var lifetimeDailyRate = accumulated / (double)daysActive;

            var daysToGo = dailyRate > 0 ? Math.Ceiling(remaining / dailyRate) : double.PositiveInfinity;
            DateOnly? projectedDate = remaining == 0 ? today
                : daysToGo <= DateOnly.MaxValue.DayNumber - today.DayNumber ? today.AddDays((int)daysToGo) : null;

            double? requiredDaily = null, paceDelta = null, expectedFraction = null;
            string? paceStatus = null;
            int? projectedVsTarget = null, paceGapDays = null;
            if (g.SetupPending) projectedDate = null;
            if (g.TargetDate is DateOnly target && !g.SetupPending)
            {
                var daysUntil = Math.Max(1, target.DayNumber - today.DayNumber);
                requiredDaily = remaining / (double)daysUntil;
                paceStatus = dailyRate >= requiredDaily ? "ahead" : "behind";
                paceDelta = dailyRate - requiredDaily.Value;
                // Expected-progress is measured from when the goal started (its start date).
                var span = target.DayNumber - start.DayNumber;
                expectedFraction = span > 0 ? Math.Clamp((today.DayNumber - start.DayNumber) / (double)span, 0, 1) : 1;
                if (projectedDate is DateOnly pd) projectedVsTarget = pd.DayNumber - target.DayNumber;
                // Schedule-relative pace for the on-track pill: how many plan-days actual
                // progress trails (+) or leads (-) the straight-line expected progress.
                // Bounded by the goal span, so a brand-new goal reads "on pace" instead of
                // extrapolating its full remaining target into an alarming projection.
                if (span > 0) paceGapDays = (int)Math.Round((expectedFraction.Value - progress) * span);
            }

            // Stamp the completion date the first time the target is reached, so the
            // achievement (and how long it took) is preserved even as feeders keep logging.
            if (g.SetupPending) { /* no target yet: never complete, never pace */ }
            else if (remaining == 0 && g.CompletedOn is null) { g.CompletedOn = today; newlyCompleted = true; }
            else if (remaining > 0 && g.CompletedOn is not null && !g.Archived) { g.CompletedOn = null; newlyCompleted = true; }

            var state = g.SetupPending ? "setup"
                : g.CompletedOn is not null ? "complete"
                : g.TargetDate is DateOnly t && t < today ? "overdue"
                : dailyRate == 0 ? "stalled"
                : "active";

            result.Add(new GoalPacing(
                g.Id, g.Name, g.TargetMinutes, g.ColorHex, g.StartDate, g.TargetDate,
                accumulated, progress, remaining, weekly,
                Math.Round(dailyRate, 2), Math.Round(lifetimeDailyRate, 2),
                projectedDate,
                requiredDaily is double rd ? Math.Round(rd, 2) : null, paceStatus,
                paceDelta is double pdm ? Math.Round(pdm, 2) : null,
                expectedFraction is double ef ? Math.Round(ef, 4) : null, projectedVsTarget, paceGapDays,
                state, g.CompletedOn, g.Archived, g.CountAllTime, sources, g.SetupPending, pinnedIds.Contains(g.Id), sevenDays));
        }
        if (newlyCompleted) await db.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();
        return result;
    }
}
