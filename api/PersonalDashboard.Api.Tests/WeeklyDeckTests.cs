using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Alerts;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WeeklyDeckTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"deck-tests-{Guid.NewGuid()}")
            .Options);

    [Fact]
    public async Task Deck_AutoClaims_Hevy_Runs_And_HabitLogs_And_Scales_In_TravelMode()
    {
        await using var db = NewDb();
        db.Habits.Add(new Habit { Name = "Guitar", TracksTime = true });
        await db.SaveChangesAsync();
        await SanctuarySeeder.SeedRealScaffoldAsync(db);

        var monday = new DateOnly(2026, 11, 16);
        var tuesday = monday.AddDays(1);
        var guitar = await db.Habits.FirstAsync(h => h.PillarKey == "guitar");
        var src = await WorkoutStore.SourceAsync(db, SourceKind.Hevy, "Hevy");

        db.Workouts.AddRange(
            new Workout
            {
                DataSourceId = src.Id, ExternalId = "p1", Type = "Strength", Title = "Push Session",
                StartedAt = new DateTimeOffset(tuesday.ToDateTime(new TimeOnly(8, 0)), TimeSpan.Zero),
                DurationMinutes = 55,
                Sets = [new WorkoutSet { ExerciseIndex = 0, Exercise = "Bench Press", SetIndex = 0, Kind = "normal", WeightKg = 80, Reps = 6 }],
            },
            new Workout
            {
                DataSourceId = src.Id, ExternalId = "r1", Type = "Run", Title = "Tempo 5K",
                StartedAt = new DateTimeOffset(tuesday.AddDays(1).ToDateTime(new TimeOnly(7, 0)), TimeSpan.Zero),
                DurationMinutes = 26, DistanceMeters = 5000,
            });
        db.HabitLogs.Add(new HabitLog { HabitId = guitar.Id, Date = tuesday, Completed = true, Minutes = 45 });
        await db.SaveChangesAsync();

        var normalDeck = await WeeklyDeckEndpoints.BuildDeckAsync(db, monday, WorkoutStore.OwnDay);
        Assert.Equal("normal", normalDeck.Mode);
        Assert.Equal(1, normalDeck.Cards.First(c => c.AutoMatchKind == "hevy_push").AutoClaimedCount);
        Assert.Equal(1, normalDeck.Cards.First(c => c.AutoMatchKind == "run").AutoClaimedCount);
        Assert.Equal(1, normalDeck.Cards.First(c => c.HabitId == guitar.Id).AutoClaimedCount);
        var pushNormalTarget = normalDeck.Cards.First(c => c.AutoMatchKind == "hevy_push").EffectiveTarget;

        // Enable Travel Week mode
        db.WeeklyDeckWeeks.Add(new WeeklyDeckWeek { WeekStart = monday, Mode = "travel", ManualClaimsJson = "{}" });
        await db.SaveChangesAsync();

        var travelDeck = await WeeklyDeckEndpoints.BuildDeckAsync(db, monday, WorkoutStore.OwnDay);
        Assert.Equal("travel", travelDeck.Mode);
        var pushTravelTarget = travelDeck.Cards.First(c => c.AutoMatchKind == "hevy_push").EffectiveTarget;
        Assert.True(pushTravelTarget <= pushNormalTarget);
        Assert.True(travelDeck.TotalTargetSessions < normalDeck.TotalTargetSessions);
    }

    [Fact]
    public async Task Travel_And_Deload_Modes_Suppress_StreakBreak_And_GoalOffPace_Alerts()
    {
        await using var db = NewDb();
        var today = new DateOnly(2026, 11, 20);
        var weekStart = HabitCadencePolicy.WeekStart(today);

        // Habit with a broken 10-day streak (ended 2 days ago)
        var habit = new Habit { Name = "Guitar", Cadence = "daily", TracksTime = true };
        db.Habits.Add(habit);
        await db.SaveChangesAsync();
        for (var i = 11; i >= 2; i--)
            db.HabitLogs.Add(new HabitLog { HabitId = habit.Id, Date = today.AddDays(-i), Completed = true, Minutes = 30 });
        await db.SaveChangesAsync();

        var ctx = new AlertContext(db, today, DateTimeOffset.UtcNow);
        var normalAlerts = (await new StreakBreakDetector().DetectAsync(ctx)).ToList();
        Assert.Contains(normalAlerts, a => a.Kind == "StreakBreak");

        // Switch current week to travel mode
        db.WeeklyDeckWeeks.Add(new WeeklyDeckWeek { WeekStart = weekStart, Mode = "travel", ManualClaimsJson = "{}" });
        await db.SaveChangesAsync();

        var travelAlerts = (await new StreakBreakDetector().DetectAsync(ctx)).ToList();
        Assert.Empty(travelAlerts);
        var travelGoalAlerts = (await new GoalOffPaceDetector().DetectAsync(ctx)).ToList();
        Assert.Empty(travelGoalAlerts);
    }
}
