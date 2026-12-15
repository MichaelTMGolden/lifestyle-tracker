using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Challenges;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatDashboardStats
{
    internal static async Task<object> ReadAsync(AppDbContext db, DateOnly today, CancellationToken ct, string query = "", int offset = 0)
    {
        // Stats uses twelve calendar months for year totals, and 53 Monday-based weeks for best week.
        var yearStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
        var thisMonday = HabitCadencePolicy.WeekStart(today);
        var firstMonday = thisMonday.AddDays(-52 * 7);
        var lastSunday = thisMonday.AddDays(6);
        var completed = db.HabitLogs.AsNoTracking().Where(l => !l.Habit!.Archived && l.Completed);
        var dates = await completed.Where(l => l.Date >= firstMonday && l.Date <= lastSunday)
            .GroupBy(l => l.Date).Select(g => new { Date = g.Key, HabitDays = g.Count(), Minutes = g.Sum(l => (long)l.Minutes) })
            .ToListAsync(ct);
        var bestWeek = dates.GroupBy(d => HabitCadencePolicy.WeekStart(d.Date))
            .Select(g => new { StartsOn = g.Key, HabitDays = g.Sum(d => d.HabitDays), Minutes = g.Sum(d => d.Minutes) })
            .OrderByDescending(w => w.HabitDays).ThenByDescending(w => w.StartsOn).FirstOrDefault();
        var year = completed.Where(l => l.Date >= yearStart && l.Date <= today);
        var activeDays = await year.Select(l => l.Date).Distinct().CountAsync(ct);
        var totals = await year.GroupBy(l => l.HabitId)
            .Select(g => new { HabitId = g.Key, Days = g.Count(), Minutes = g.Sum(l => (long)l.Minutes) })
            .ToDictionaryAsync(r => r.HabitId, ct);
        var habits = await ApiEndpoints.HabitRowsAsync(db, today);
        // Match levelsFor in the Stats UI. Rewards can differ by goal tier.
        var rewards = await db.SkillGoals.AsNoTracking().Where(g => !g.Habit!.Archived)
            .Select(g => new { g.HabitId, GoalXp = g.DoneOn.HasValue ? g.RewardXp : 0, Steps = g.Steps.Count(s => s.DoneOn.HasValue) })
            .ToListAsync(ct);
        var bonuses = rewards.GroupBy(g => g.HabitId).ToDictionary(g => g.Key, g => g.Sum(r => (long)r.GoalXp + 15L * r.Steps));
        var rows = habits.Select(h =>
        {
            var totalsForHabit = totals.GetValueOrDefault(h.Id);
            var weekly = h.Cadence == "weekly";
            var practiceXp = h.TracksTime ? h.TotalMinutes + 10L * h.TotalCompletions : 30L * h.TotalCompletions;
            var xp = Math.Max(0, practiceXp + (weekly ? 20L : 5L) * h.BestStreak) + bonuses.GetValueOrDefault(h.Id);
            var expected = weekly ? h.TargetPerPeriod * 30.0 / 7 : 30;
            return new
            {
                Habit = h.Name.Length <= 120 ? h.Name : h.Name[..120],
                DaysPractised = totalsForHabit?.Days ?? 0, Minutes = totalsForHabit?.Minutes ?? 0,
                h.CurrentStreak, h.BestStreak, StreakUnit = weekly ? "weeks" : "days",
                Last30DaysConsistencyPercent = (int)Math.Round(100 * Math.Min(1, h.Last30Completed / Math.Max(1, expected)), MidpointRounding.AwayFromZero),
                Xp = xp, Level = LevelOf(xp)
            };
        }).ToList();
        var longest = rows.MaxBy(h => h.StreakUnit == "weeks" ? h.BestStreak * 7 : h.BestStreak);
        var challengesForXp = await db.Challenges.AsNoTracking().Where(c => !c.Archived).Include(c => c.Entries).ToListAsync(ct);
        var finishedChallengesXp = challengesForXp.Sum(c =>
            ChallengeProgress.Compute(c, today).IsComplete
                ? (c.Mode == ChallengeMode.Daily && c.Target >= 60 ? 600L : 250L)
                : 0L);
        var totalXp = rows.Sum(h => h.Xp) + finishedChallengesXp;
        var matches = rows.Where(r => r.Habit.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Skip(offset).Take(ChatDashboardArea.PageSize + 1).ToList();
        return new
        {
            From = yearStart, Through = today, DaysPractised = activeDays, HabitDays = totals.Values.Sum(r => r.Days),
            TotalMinutes = totals.Values.Sum(r => r.Minutes), BestWeekFrom = firstMonday, BestWeek = bestWeek,
            LongestRun = longest == null ? null : new { longest.Habit, longest.BestStreak, longest.StreakUnit },
            PlayerXp = totalXp, PlayerLevel = LevelOf(totalXp), HabitCount = rows.Count,
            Habits = ChatDashboardArea.Slice(matches, offset)
        };
    }

    static int LevelOf(long xp) => 1 + (int)Math.Floor(Math.Sqrt(xp / 50.0));
}
