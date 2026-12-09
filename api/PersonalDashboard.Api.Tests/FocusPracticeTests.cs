using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class FocusPracticeTests
{
    static readonly DateTimeOffset Start = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);
    static readonly DateOnly Today = DateOnly.FromDateTime(Start.UtcDateTime);

    static async Task<(AppDbContext Db, Habit Habit, SkillGoal Active, SkillGoal Next)> Setup()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var habit = new Habit { Name = "Practice" };
        var first = new SkillGoal { Habit = habit, Title = "First", CreatedOn = Today, Placement = "focus", CountTarget = 5, CountUnit = "lessons" };
        var next = new SkillGoal { Habit = habit, Title = "Next", CreatedOn = Today, Placement = "next" };
        db.SkillGoals.AddRange(first, next);
        await db.SaveChangesAsync();
        return (db, habit, first, next);
    }

    [Fact]
    public async Task Starting_or_stopping_again_preserves_the_original_goal_and_logs_once()
    {
        var (db, habit, first, next) = await Setup();
        await using var disposable = db;
        await FocusPractice.StartAsync(db, habit.Id, false, null, Start);
        var timer = await db.HabitTimers.SingleAsync();
        first.Placement = "next"; first.Title = "Renamed"; next.Placement = "focus";
        await db.SaveChangesAsync();
        await FocusPractice.StartAsync(db, habit.Id, false, next.Id, Start.AddMinutes(2));
        await FocusPractice.StopAsync(db, habit.Id, timer.Id, Start.AddMinutes(5), Today);
        await FocusPractice.StartAsync(db, habit.Id, false, next.Id, Start.AddMinutes(6));
        await FocusPractice.StopAsync(db, habit.Id, timer.Id, Start.AddMinutes(8), Today);
        var session = await db.FocusSessions.SingleAsync();
        Assert.Equal("First", session.GoalTitle);
        Assert.Equal(first.Id, session.SkillGoalId);
        Assert.Equal(5, session.Minutes);
        Assert.Equal(5, (await db.HabitLogs.SingleAsync()).Minutes);
        Assert.Equal(5, first.InvestedMinutes); Assert.Equal(0, next.InvestedMinutes); Assert.Equal(0, first.CountValue);
        Assert.Equal(next.Id, (await db.HabitTimers.SingleAsync()).SkillGoalId);
    }

    [Fact]
    public async Task Manual_practice_is_replay_safe_and_general_practice_never_adds_goal_minutes()
    {
        var (db, habit, first, next) = await Setup();
        await using var disposable = db;
        var request = new ManualFocusInput(12, Guid.NewGuid(), first.Id);
        await FocusPractice.LogAsync(db, habit.Id, request, Start, Today);
        first.Placement = "next"; next.Placement = "focus"; await db.SaveChangesAsync();
        await FocusPractice.LogAsync(db, habit.Id, request, Start, Today);
        var stale = await FocusPractice.LogAsync(db, habit.Id, request with { RequestId = Guid.NewGuid() }, Start, Today);
        Assert.Equal(409, ((IStatusCodeHttpResult)stale).StatusCode);
        await FocusPractice.LogAsync(db, habit.Id, new(3, Guid.NewGuid(), null), Start.AddMinutes(3), Today);
        await FocusPractice.StartAsync(db, habit.Id, true, null, Start.AddMinutes(4));
        await FocusPractice.StopAsync(db, habit.Id, null, Start.AddMinutes(6), Today);
        Assert.Equal(17, (await db.HabitLogs.SingleAsync()).Minutes);
        Assert.Equal(12, first.InvestedMinutes); Assert.Equal(0, first.CountValue); Assert.Equal(0, next.InvestedMinutes);
        Assert.Equal(2, await db.FocusSessions.CountAsync(s => s.SkillGoalId == null));
        Assert.Single(await db.FocusSessions.Where(s => s.SkillGoalId == first.Id).ToListAsync());
    }

    [Fact]
    public async Task Stale_start_is_rejected_and_short_sessions_keep_their_actual_timestamps()
    {
        var (db, habit, first, next) = await Setup();
        await using var disposable = db;
        var stale = await FocusPractice.StartAsync(db, habit.Id, false, next.Id, Start);
        Assert.Equal(409, ((IStatusCodeHttpResult)stale).StatusCode);
        Assert.Empty(await db.HabitTimers.ToListAsync());
        await FocusPractice.StartAsync(db, habit.Id, false, first.Id, Start);
        await FocusPractice.StopAsync(db, habit.Id, null, Start.AddSeconds(4), Today);
        var session = await db.FocusSessions.SingleAsync();
        Assert.Equal(Start, session.StartedAt); Assert.Equal(Start.AddSeconds(4), session.EndedAt);
        Assert.Equal(0, session.Minutes); Assert.Equal(0, first.InvestedMinutes);
        Assert.Empty(await db.HabitLogs.ToListAsync());
    }
}
