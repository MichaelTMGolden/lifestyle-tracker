using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class ChatDashboardStatsTests
{
    [Fact]
    public async Task Uses_stats_year_counts_distinct_days_and_breaks_best_week_ties_by_latest()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var today = new DateOnly(2026, 12, 11);
        var writing = new Habit { Name = "Writing", TracksTime = true };
        var mobility = new Habit { Name = "Mobility" };
        var archived = new Habit { Name = "Retired", Archived = true };
        db.AddRange(writing, mobility, archived);
        void Log(Habit habit, DateOnly date, int minutes, bool done = true) =>
            db.HabitLogs.Add(new HabitLog { Habit = habit, Date = date, Minutes = minutes, Completed = done });
        for (var i = 0; i < 3; i++) Log(writing, new DateOnly(2025, 12, 8).AddDays(i), 5);
        Log(mobility, new DateOnly(2026, 1, 1), 0);
        Log(writing, today.AddDays(-1), 10);
        Log(writing, today, 20);
        Log(mobility, today, 0);
        Log(archived, today, 99);
        Log(writing, today.AddDays(-2), 0, false);
        db.SkillGoals.Add(new SkillGoal
        {
            Habit = writing, Title = "Complete a chapter", DoneOn = today, RewardXp = 500,
            Steps = [new SkillGoalStep { Title = "Draft", DoneOn = today }]
        });
        await db.SaveChangesAsync();

        var result = JsonSerializer.SerializeToElement(await ChatDashboardStats.ReadAsync(db, today, default), JsonSerializerOptions.Web);
        Assert.Equal("2026-01-01", result.GetProperty("from").GetString());
        Assert.Equal(3, result.GetProperty("daysPractised").GetInt32());
        Assert.Equal(4, result.GetProperty("habitDays").GetInt32());
        Assert.Equal(30, result.GetProperty("totalMinutes").GetInt32());
        Assert.Equal("2026-12-07", result.GetProperty("bestWeek").GetProperty("startsOn").GetString());
        Assert.Equal(3, result.GetProperty("bestWeek").GetProperty("habitDays").GetInt32());
        Assert.Equal(2, result.GetProperty("habitCount").GetInt32());
        var habit = result.GetProperty("habits").GetProperty("items").EnumerateArray().Single(h => h.GetProperty("habit").GetString() == "Writing");
        Assert.Equal(2, habit.GetProperty("currentStreak").GetInt32());
        Assert.Equal(3, habit.GetProperty("bestStreak").GetInt32());
        // All-time 45 minutes, 5 completed days, 3-day best, 500 goal XP, 1 completed step.
        Assert.Equal(625, habit.GetProperty("xp").GetInt32());
        Assert.Equal(4, habit.GetProperty("level").GetInt32());
    }
}
