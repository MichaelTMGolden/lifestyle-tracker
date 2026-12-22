using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Goals;
using PersonalDashboard.Api.OpenQuestions;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ContrastGoalAndPromotionTests
{
    static AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public async Task Pacing_keeps_the_seven_date_week_and_28_day_rate()
    {
        await using var db = Db();
        var habit = new Habit { Name = "Guitar", TracksTime = true };
        db.Habits.Add(habit);
        await db.SaveChangesAsync();
        foreach (var offset in new[] { 0, -6, -7, -8, -27, -28, -29, -366 })
            db.HabitLogs.Add(new HabitLog { HabitId = habit.Id, Date = Today.AddDays(offset), Minutes = 28, Completed = offset != -8 });
        db.Goals.Add(new Goal
        {
            Name = "Hours", TargetMinutes = 30_000, CountAllTime = true, StartDate = Today.AddYears(-2),
            Sources = [new GoalSource { HabitId = habit.Id }],
        });
        await db.SaveChangesAsync();

        var pacing = Assert.Single(await GoalPacingService.ComputeAsync(db, Today));
        Assert.Equal(224, pacing.AccumulatedMinutes);
        Assert.Equal(56, pacing.WeeklyMinutes);
        Assert.Equal(6, pacing.DailyRateMinutes);
        Assert.Null(pacing.CompletedOn);
        Assert.False(pacing.Pinned);
    }

    [Fact]
    public async Task Preview_matches_pacing_and_does_not_stamp_completion()
    {
        await using var db = Db();
        var habit = new Habit { Name = "Guitar", TracksTime = true };
        db.Habits.Add(habit);
        await db.SaveChangesAsync();
        db.HabitLogs.Add(new HabitLog { HabitId = habit.Id, Date = Today.AddDays(-1), Minutes = 30, Completed = false });
        var goal = new Goal
        {
            Name = "Short", TargetMinutes = 30, CountAllTime = true, StartDate = Today.AddDays(-10),
            Sources = [new GoalSource { HabitId = habit.Id }],
        };
        db.Goals.Add(goal);
        await db.SaveChangesAsync();

        var before = goal.CompletedOn;
        var preview = await GoalPreview.ComputeAsync(db, new GoalPreviewRequest(goal.Id, [habit.Id], true, goal.StartDate, 30), Today);
        Assert.Equal(30, preview.TotalMinutes);
        Assert.Equal(0, preview.RemainingMinutes);
        await db.Entry(goal).ReloadAsync();
        Assert.Equal(before, goal.CompletedOn);

        var paced = Assert.Single(await GoalPacingService.ComputeAsync(db, Today));
        Assert.Equal(preview.TotalMinutes, paced.AccumulatedMinutes);
        Assert.Equal(Today, paced.CompletedOn);
    }

    [Fact]
    public async Task Pin_is_idempotent_and_does_not_change_sources()
    {
        await using var db = Db();
        var habit = new Habit { Name = "Guitar", TracksTime = true };
        db.Habits.Add(habit);
        var goal = new Goal { Name = "Hours", TargetMinutes = 60, Sources = [new GoalSource { HabitId = habit.Id }] };
        db.Goals.Add(goal);
        await db.SaveChangesAsync();
        var before = await db.GoalSources.Select(s => s.HabitId).ToListAsync();
        Assert.True(await HourGoalPins.SetAsync(db, goal.Id, true));
        Assert.True(await HourGoalPins.SetAsync(db, goal.Id, true));
        Assert.Equal(1, await db.HourGoalPins.CountAsync());
        Assert.Equal(before, await db.GoalSources.Select(s => s.HabitId).ToListAsync());
        Assert.True((await GoalPacingService.ComputeAsync(db, Today)).Single().Pinned);
        Assert.True(await HourGoalPins.SetAsync(db, goal.Id, false));
        Assert.Empty(await db.HourGoalPins.ToListAsync());
    }

    [Fact]
    public async Task Promote_lands_one_task_on_today_and_a_repeat_does_not_duplicate_it()
    {
        await using var db = Db();
        var question = new OpenQuestion
        {
            QuestionKey = "slack:C:1", Provider = "slack", Title = "Confirm the window", SenderName = "Aoife",
            Status = "open", AskedAt = DateTimeOffset.UtcNow, LastActivityAt = DateTimeOffset.UtcNow,
            SourceUrl = "https://example.test/thread", Scope = "work",
        };
        db.OpenQuestions.Add(question);
        await db.SaveChangesAsync();
        var request = Guid.NewGuid();
        var first = await OpenQuestionPromotionService.PromoteAsync(db, question.Id, new PromoteTodayRequest(request, question.UpdatedAt), Today, default);
        var second = await OpenQuestionPromotionService.PromoteAsync(db, question.Id, new PromoteTodayRequest(request, null), Today, default);
        Assert.Equal("created", first!.Outcome);
        Assert.Equal("existing", second!.Outcome);
        Assert.Equal(first.TodoId, second.TodoId);
        var todo = await db.TodoItems.SingleAsync();
        Assert.Equal(Today, todo.PlannedFor);
        Assert.Equal("work", todo.Scope);
        Assert.Equal("promised_followup", (await db.OpenQuestions.SingleAsync()).Status);

        await OpenQuestionPromotionService.UndoAsync(db, question.Id, default);
        Assert.Empty(await db.TodoItems.ToListAsync());
        Assert.Equal("open", (await db.OpenQuestions.SingleAsync()).Status);
    }

    [Fact]
    public async Task Legacy_inbox_create_still_clears_a_planned_date()
    {
        await using var db = Db();
        var todo = new TodoItem { Title = "Inbox", PlannedFor = Today, Scope = "personal" };
        await PersonalDashboard.Api.Endpoints.ApiEndpoints.CreateInboxTodoAsync(db, todo);
        Assert.Null(todo.PlannedFor);
    }

    [Fact]
    public void Minute_filter_includes_an_unticked_log_on_the_start_date()
    {
        var logs = new (DateOnly Date, int Minutes)[] { (Today, 15), (Today, 0), (Today.AddDays(-1), 40) };
        Assert.Equal(15, GoalMinuteFilter.SumOnOrAfter(logs.Where(l => l.Minutes > 0), Today));
    }
}
