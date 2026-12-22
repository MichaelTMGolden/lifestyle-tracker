using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using PersonalDashboard.Api.Endpoints;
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
    public async Task Edit_keeps_source_identity_and_legacy_minutes_and_rejects_stale_replacement()
    {
        await using var db = Db();
        var habits = new[] { "Guitar", "Singing", "Writing" }.Select(name => new Habit { Name = name, TracksTime = true }).ToArray();
        db.Habits.AddRange(habits);
        await db.SaveChangesAsync();
        int guitar = habits[0].Id, singing = habits[1].Id, writing = habits[2].Id;
        var goal = new Goal { Name = "Practice", ColorHex = "#abcdef", StartDate = Today.AddDays(-12), TargetMinutes = 75,
            Sources = [new GoalSource { HabitId = guitar }, new GoalSource { HabitId = singing }] };
        db.Goals.Add(goal);
        db.HabitLogs.Add(new HabitLog { HabitId = singing, Date = Today, Minutes = 10, Completed = true });
        await db.SaveChangesAsync();
        var keptId = goal.Sources.Single(s => s.HabitId == guitar).Id;
        var original = new GoalEditSnapshot(goal.Name, 75, goal.ColorHex, goal.StartDate, null, false, false, false, [singing, guitar]);
        var edit = new GoalInput(goal.Name, 1, goal.ColorHex, goal.StartDate, [guitar, writing, guitar], Expected: original);
        var saved = await ApiEndpoints.UpdateHourGoalAsync(goal.Id, edit, db);
        Assert.Equal(200, ((IStatusCodeHttpResult)saved).StatusCode);
        Assert.Equal(75, goal.TargetMinutes);
        Assert.Equal(keptId, goal.Sources.Single(s => s.HabitId == guitar).Id);

        var conflict = await ApiEndpoints.UpdateHourGoalAsync(goal.Id, edit with { SourceHabitIds = [singing] }, db);
        Assert.Equal(409, ((IStatusCodeHttpResult)conflict).StatusCode);
        Assert.Equal(new[] { guitar, writing }, await db.GoalSources.OrderBy(s => s.HabitId).Select(s => s.HabitId).ToArrayAsync());
        Assert.Equal(10, (await db.HabitLogs.SingleAsync()).Minutes);
    }

    [Fact]
    public async Task Pending_goal_requires_explicit_complete_setup_and_valid_sources()
    {
        await using var db = Db();
        var habit = new Habit { Name = "Voice" };
        db.Habits.Add(habit);
        var goal = new Goal { Name = "Practice", SetupPending = true, Sources = [new GoalSource { HabitId = habit.Id }] };
        db.Goals.Add(goal);
        await db.SaveChangesAsync();
        var setup = new GoalInput(goal.Name, 1, null, Today, [habit.Id, habit.Id]);
        foreach (var invalid in new[] { setup with { StartDate = null }, setup with { TargetHours = 0 },
            setup with { SourceHabitIds = [] }, setup with { SourceHabitIds = [habit.Id, 99999] } })
        {
            var result = await ApiEndpoints.UpdateHourGoalAsync(goal.Id, invalid, db);
            Assert.Equal(400, ((IStatusCodeHttpResult)result).StatusCode);
            Assert.True(goal.SetupPending);
            Assert.Null(goal.StartDate);
            Assert.Single(goal.Sources);
        }
        Assert.False(await HourGoalPins.SetAsync(db, goal.Id, true));
        var saved = await ApiEndpoints.UpdateHourGoalAsync(goal.Id, setup, db);
        Assert.Equal(200, ((IStatusCodeHttpResult)saved).StatusCode);
        Assert.Single(goal.Sources);
        Assert.False(goal.SetupPending);
        Assert.Equal(Today, goal.StartDate);
    }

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
        Assert.Equal(84, pacing.WeeklyMinutes);
        Assert.Equal(56, pacing.SevenDayMinutes);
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

    [Theory]
    [InlineData("due")]
    [InlineData("priority")]
    [InlineData("completed")]
    [InlineData("reordered")]
    [InlineData("moved")]
    [InlineData("notes")]
    [InlineData("scope")]
    public async Task Undo_keeps_task_edits(string change)
    {
        await using var db = Db();
        var source = new OpenQuestion { QuestionKey = "slack:T:1", Title = "Reply", Scope = "work" };
        db.OpenQuestions.Add(source);
        await db.SaveChangesAsync();
        var receipt = await OpenQuestionPromotionService.PromoteAsync(db, source.Id, new(Guid.NewGuid(), null), Today, default);
        var task = await db.TodoItems.SingleAsync();
        switch (change)
        {
            case "due": task.DueAt = DateTimeOffset.UtcNow.AddDays(1); break;
            case "priority": task.IsPriority = true; break;
            case "completed": task.CompletedAt = DateTimeOffset.UtcNow; break;
            case "reordered": task.SortOrder++; break;
            case "moved": task.PlannedFor = Today.AddDays(1); break;
            case "notes": task.Notes = "[weekly-review:xyz]"; break;
            case "scope": task.Scope = "personal"; break;
        }
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<PromotionConflictException>(() =>
            OpenQuestionPromotionService.UndoAsync(db, source.Id, default, receipt!.TodoId));
        Assert.Equal(task.Id, (await db.TodoItems.SingleAsync()).Id);
        Assert.Null((await db.OpenQuestionPromotions.SingleAsync()).ReversedAt);
    }

    [Fact]
    public async Task Stale_undo_cannot_remove_a_replacement_or_clear_a_later_resolution()
    {
        await using var db = Db();
        var source = new OpenQuestion { QuestionKey = "slack:T:1", Title = "Reply", OwnerAckNote = "Review after lunch" };
        db.OpenQuestions.Add(source);
        await db.SaveChangesAsync();
        var request = new PromoteTodayRequest(Guid.NewGuid(), source.UpdatedAt);
        var first = await OpenQuestionPromotionService.PromoteAsync(db, source.Id, request, Today, default);
        await OpenQuestionPromotionService.UndoAsync(db, source.Id, default, first!.TodoId);
        Assert.Equal("Review after lunch", source.OwnerAckNote);
        Assert.Null(source.OwnerAckAt);
        var second = await OpenQuestionPromotionService.PromoteAsync(db, source.Id, new(Guid.NewGuid(), null), Today, default);
        await Assert.ThrowsAsync<PromotionConflictException>(() =>
            OpenQuestionPromotionService.UndoAsync(db, source.Id, default, first.TodoId));
        Assert.Equal(second!.TodoId, (await db.TodoItems.SingleAsync()).Id);
        source.Status = "answered";
        source.ResolutionReason = "Answered elsewhere";
        source.ResolvedAt = source.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await OpenQuestionPromotionService.UndoAsync(db, source.Id, default, second.TodoId);
        Assert.Equal("answered", source.Status);
        Assert.NotNull(source.ResolvedAt);
        Assert.Equal("Answered elsewhere", source.ResolutionReason);
        Assert.Equal("reversed", (await OpenQuestionPromotionService.PromoteAsync(db, source.Id, request, Today, default))!.Outcome);
        Assert.False(await db.TodoItems.AnyAsync());
    }

    [Fact]
    public async Task Explicit_delete_reverses_the_link_without_losing_snooze_or_duplicating_on_retry()
    {
        await using var db = Db();
        var source = new OpenQuestion { QuestionKey = "slack:T:1", Title = "Reply" };
        db.OpenQuestions.Add(source);
        await db.SaveChangesAsync();
        var request = new PromoteTodayRequest(Guid.NewGuid(), source.UpdatedAt);
        var receipt = await OpenQuestionPromotionService.PromoteAsync(db, source.Id, request, Today, default);
        source.Status = "snoozed";
        source.SnoozedUntil = Today.AddDays(2);
        source.OwnerAckNote = "Waiting on file";
        await db.SaveChangesAsync();
        Assert.True(await OpenQuestionPromotionService.DeleteTaskAsync(db, receipt!.TodoId!.Value, default));
        Assert.Equal("snoozed", source.Status);
        Assert.Equal(Today.AddDays(2), source.SnoozedUntil);
        Assert.Equal("Waiting on file", source.OwnerAckNote);
        Assert.Null(source.OwnerAckAt);
        Assert.Equal("reversed", (await OpenQuestionPromotionService.PromoteAsync(db, source.Id, request, Today, default))!.Outcome);
        Assert.False(await db.TodoItems.AnyAsync());
    }

    [Fact]
    public async Task Rollback_server_deletion_can_be_reconciled_without_touching_a_legacy_promise()
    {
        await using var db = Db();
        var source = new OpenQuestion { QuestionKey = "slack:T:1", Title = "Reply" };
        var legacy = new OpenQuestion { QuestionKey = "slack:T:2", Title = "Reply", Status = "promised_followup",
            OwnerAckNote = "Added to Plan tasks", OwnerAckAt = DateTimeOffset.UtcNow };
        db.OpenQuestions.AddRange(source, legacy);
        await db.SaveChangesAsync();
        await OpenQuestionPromotionService.PromoteAsync(db, source.Id, new(Guid.NewGuid(), null), Today, default);
        var svc = new OpenQuestionSyncService(db, null!, null!, null!, null!, null!);
        await Assert.ThrowsAsync<ArgumentException>(() => svc.TriageAsync(source.Id, new("todo"), Today, default));
        db.TodoItems.Remove(await db.TodoItems.SingleAsync()); // Simulate older API.
        await db.SaveChangesAsync();
        await svc.TriageAsync(source.Id, new("reopen"), Today, default);
        Assert.Equal("open", source.Status);
        Assert.NotNull((await db.OpenQuestionPromotions.SingleAsync()).ReversedAt);
        Assert.Equal("promised_followup", legacy.Status);
        Assert.Equal("Added to Plan tasks", legacy.OwnerAckNote);
    }

    [Fact]
    public async Task Long_targets_with_a_low_rate_still_render_without_a_fabricated_date()
    {
        await using var db = Db();
        var h = new Habit { Name = "Practice" };
        db.Habits.Add(h);
        db.Goals.Add(new Goal { Name = "Long-term", TargetMinutes = int.MaxValue, Sources = [new GoalSource { HabitId = h.Id }] });
        db.HabitLogs.Add(new HabitLog { HabitId = h.Id, Date = Today, Minutes = 1 });
        await db.SaveChangesAsync();
        var goal = Assert.Single(await GoalPacingService.ComputeAsync(db, Today));
        Assert.Equal(1, goal.AccumulatedMinutes);
        Assert.Null(goal.ProjectedDate);
    }

    [Fact]
    public void Minute_filter_includes_an_unticked_log_on_the_start_date()
    {
        var logs = new (DateOnly Date, int Minutes)[] { (Today, 15), (Today, 0), (Today.AddDays(-1), 40) };
        Assert.Equal(15, GoalMinuteFilter.SumOnOrAfter(logs.Where(l => l.Minutes > 0), Today));
    }
}
