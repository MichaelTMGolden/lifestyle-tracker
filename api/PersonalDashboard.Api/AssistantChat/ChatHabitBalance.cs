using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatHabitBalance
{
    private const int Limit = 30;

    internal static async Task<object> ReadAsync(AppDbContext db, DateOnly today, CancellationToken ct)
    {
        var weekStart = HabitCadencePolicy.WeekStart(today);
        var lastSeven = today.AddDays(-6);
        var previousSeven = lastSeven.AddDays(-7);
        var seasons = await db.Seasons.AsNoTracking()
            .Where(s => s.StartsOn <= today && (s.EndsOn == null || s.EndsOn >= previousSeven))
            .OrderByDescending(s => s.StartsOn).ToListAsync(ct);
        var current = seasons.FirstOrDefault(s => !s.EndsOn.HasValue || s.EndsOn >= today);
        var habits = await db.Habits.AsNoTracking().Where(h => !h.Archived)
            .Select(h => new {
                h.Id, h.Name, h.TracksTime, h.Cadence, h.TargetPerPeriod,
                firstLoggedOn = h.Logs.Where(l => l.Date <= today && (l.Completed || l.Minutes > 0)).Min(l => (DateOnly?)l.Date),
                lastLoggedOn = h.Logs.Where(l => l.Date <= today && (l.Completed || l.Minutes > 0)).Max(l => (DateOnly?)l.Date)
            }).ToListAsync(ct);
        var recent = (await db.HabitLogs.AsNoTracking()
            .Where(l => !l.Habit!.Archived && l.Date >= previousSeven && l.Date <= today && (l.Completed || l.Minutes > 0))
            .Select(l => new { l.HabitId, l.Date, l.Completed, l.Minutes }).ToListAsync(ct)).ToLookup(l => l.HabitId);
        var goals = await db.SkillGoals.AsNoTracking()
            .Where(g => g.Placement == "focus" && g.DoneOn == null && !g.Habit!.Archived)
            .Select(g => new {
                g.HabitId, title = ChatDashboardArea.Clip(g.Title), g.Horizon, g.CountValue, g.CountTarget,
                countUnit = ChatDashboardArea.Clip(g.CountUnit), g.InvestedMinutes,
                nextStep = ChatDashboardArea.Clip(g.Steps.Where(s => s.DoneOn == null)
                    .OrderBy(s => s.Position).ThenBy(s => s.Id).Select(s => s.Title).FirstOrDefault()),
                stepsCompletedToday = g.Steps.Count(s => s.DoneOn == today)
            }).ToDictionaryAsync(g => g.HabitId, ct);

        var candidates = habits.Select(h => {
            var logs = recent[h.Id].ToArray();
            var todayLog = logs.FirstOrDefault(l => l.Date == today);
            var weekCount = logs.Count(l => l.Date >= weekStart && l.Completed);
            var periodMet = h.Cadence == "weekly" ? weekCount >= h.TargetPerPeriod : todayLog?.Completed == true;
            bool ExpectedOn(DateOnly date)
            {
                var season = seasons.FirstOrDefault(s => s.StartsOn <= date && (s.EndsOn == null || date <= s.EndsOn));
                return h.firstLoggedOn <= date && (season == null || season.HabitIds.Contains(h.Id));
            }
            // Only past days from the first recorded activity and within seasonal focus can be missed.
            var pastDays = Enumerable.Range(1, 7).Select(daysAgo => today.AddDays(-daysAgo)).Where(ExpectedOn).ToArray();
            return new {
                habit = ChatDashboardArea.Clip(h.Name, 120), h.TracksTime, h.Cadence, h.TargetPerPeriod,
                inSeasonToday = current == null || current.HabitIds.Contains(h.Id),
                focusedGoal = goals.GetValueOrDefault(h.Id), h.firstLoggedOn, h.lastLoggedOn,
                completedToday = todayLog?.Completed == true, minutesToday = h.TracksTime ? (int?) (todayLog?.Minutes ?? 0) : null,
                completedDaysThisWeek = weekCount, periodTargetMet = periodMet,
                daysWithLogsLast7 = logs.Count(l => l.Date >= lastSeven),
                daysWithLogsPrevious7 = logs.Count(l => l.Date < lastSeven),
                minutesLast7 = h.TracksTime ? (long?)logs.Where(l => l.Date >= lastSeven).Sum(l => (long)l.Minutes) : null,
                minutesPrevious7 = h.TracksTime ? (long?)logs.Where(l => l.Date < lastSeven).Sum(l => (long)l.Minutes) : null,
                past7DaysInFocusSinceFirstLog = pastDays.Length,
                completedOnThoseDays = logs.Count(l => l.Completed && pastDays.Contains(l.Date))
            };
        }).OrderByDescending(h => h.inSeasonToday)
          .ThenBy(h => h.periodTargetMet || h.minutesToday > 0)
          .ThenByDescending(h => h.focusedGoal != null)
          .ThenBy(h => h.lastLoggedOn == null)
          .ThenBy(h => h.lastLoggedOn).ThenBy(h => h.habit, StringComparer.OrdinalIgnoreCase)
          .Take(Limit).ToArray();

        // A Hub entry can be recorded even when no habit received its minutes. Linked entries
        // already feed HabitLogs, so use session counts as separate evidence and never add time twice.
        var hubDays = await db.PractiseSessions.AsNoTracking()
            .Where(s => s.RecordedOn >= previousSeven && s.RecordedOn <= today)
            .GroupBy(s => new { s.Instrument, s.RecordedOn, s.HabitId })
            .Select(g => new { g.Key.Instrument, g.Key.RecordedOn, g.Key.HabitId, sessions = g.Count() })
            .ToListAsync(ct);
        var habitNames = habits.ToDictionary(h => h.Id, h => ChatDashboardArea.Clip(h.Name, 120));
        var instrumentPractice = hubDays.GroupBy(r => r.Instrument).OrderBy(g => g.Key)
            .Select(g => new {
                instrument = ChatDashboardArea.Clip(g.Key, 60), lastSessionOn = g.Max(r => r.RecordedOn),
                sessionsToday = g.Where(r => r.RecordedOn == today).Sum(r => r.sessions),
                sessionsThisWeek = g.Where(r => r.RecordedOn >= weekStart).Sum(r => r.sessions),
                daysThisWeek = g.Where(r => r.RecordedOn >= weekStart).Select(r => r.RecordedOn).Distinct().Count(),
                sessionsCreditedToHabitsToday = g.Where(r => r.RecordedOn == today && r.HabitId.HasValue).Sum(r => r.sessions),
                creditedHabitsInWindow = g.Where(r => r.HabitId.HasValue).Select(r => habitNames.GetValueOrDefault(r.HabitId!.Value))
                    .OfType<string>().Distinct().Order().ToArray()
            }).ToArray();

        return new {
            weekStartsOn = weekStart, last7StartsOn = lastSeven, previous7StartsOn = previousSeven,
            season = current == null ? null : new { name = ChatDashboardArea.Clip(current.Name), current.StartsOn, current.EndsOn },
            habits = candidates, omittedHabits = habits.Count - candidates.Length, practiseHubInstrumentsLast14Days = instrumentPractice
        };
    }
}
