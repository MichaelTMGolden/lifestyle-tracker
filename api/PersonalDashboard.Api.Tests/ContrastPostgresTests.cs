using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Goals;
using PersonalDashboard.Api.OpenQuestions;
using Xunit;

namespace PersonalDashboard.Api.Tests;

// Each run owns a randomly named database on the explicit disposable test server.
public sealed class ContrastPostgresTests : IAsyncLifetime
{
    static readonly DateOnly Day = new(2026, 12, 21);
    static readonly DateTimeOffset Stamp = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    readonly string name = "pd_contrast_test_" + Guid.NewGuid().ToString("N");

    AppDbContext Db(IInterceptor? interceptor = null)
    {
        var server = Environment.GetEnvironmentVariable("PD_V2_TEST_PG")
            ?? throw new InvalidOperationException("Set PD_V2_TEST_PG to a disposable server.");
        var connection = new NpgsqlConnectionStringBuilder(server) { Database = name, Pooling = false };
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString);
        if (interceptor != null) builder.AddInterceptors(interceptor);
        return new AppDbContext(builder.Options);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PD_V2_TEST_PG"))) return;
        await using var db = Db();
        await db.Database.EnsureDeletedAsync();
    }

    async Task<int> SeedQuestion()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var row = new OpenQuestion { QuestionKey = "slack:T:1", Title = "Discuss review", Provider = "slack",
            AskedAt = Stamp, UpdatedAt = Stamp, LastActivityAt = Stamp, OwnerAckNote = "Check on Monday" };
        db.OpenQuestions.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    [PostgresFact]
    public async Task Additive_upgrade_retains_records_and_pin_races_do_not_change_source_ids_or_logs()
    {
        await using var db = Db();
        await db.GetService<IMigrator>().MigrateAsync("20261219190014_AddPractiseHubV2");
        var habit = new Habit { Name = "Practice", TracksTime = true };
        db.Habits.Add(habit);
        await db.SaveChangesAsync();
        var goal = new Goal { Name = "Rehearsal", TargetMinutes = 95, StartDate = Day, ColorHex = null,
            Sources = [new GoalSource { HabitId = habit.Id }] };
        db.Goals.Add(goal);
        db.HabitLogs.Add(new HabitLog { HabitId = habit.Id, Date = Day, Minutes = 15, Completed = false });
        db.TodoItems.Add(new TodoItem { Title = "Existing", CreatedAt = Stamp, DueAt = Stamp.AddDays(1), IsPriority = true });
        db.OpenQuestions.Add(new OpenQuestion { QuestionKey = "legacy", Status = "promised_followup", OwnerAckAt = Stamp,
            AskedAt = Stamp, UpdatedAt = Stamp, LastActivityAt = Stamp, OwnerAckNote = "Added to Plan tasks" });
        await db.SaveChangesAsync();
        var sourceId = goal.Sources.Single().Id;
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        Assert.False(await db.HourGoalPins.AnyAsync());
        Assert.False(await db.OpenQuestionPromotions.AnyAsync());
        Assert.Equal("Added to Plan tasks", (await db.OpenQuestions.SingleAsync()).OwnerAckNote);
        var prior = await db.TodoItems.SingleAsync();
        Assert.True(prior.IsPriority);
        Assert.Equal(Stamp.AddDays(1), prior.DueAt);
        Assert.Contains("HourGoalPins", ExportEndpoints.ExportTables(db));
        Assert.DoesNotContain("OpenQuestionPromotions", ExportEndpoints.ExportTables(db));

        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var writer = Db();
            Assert.True(await HourGoalPins.SetAsync(writer, goal.Id, true));
        }));
        Assert.Single(await db.HourGoalPins.ToListAsync());
        var preview = await GoalPreview.ComputeAsync(db, new(goal.Id, [habit.Id, habit.Id], false, Day, 1), Day);
        Assert.Equal(15, preview.TotalMinutes);
        Assert.Null((await db.Goals.SingleAsync()).CompletedOn);
        Assert.Equal(sourceId, (await db.GoalSources.SingleAsync()).Id);
        var paced = Assert.Single(await GoalPacingService.ComputeAsync(db, Day));
        Assert.Equal(95, paced.TargetMinutes);
        Assert.Equal(15, paced.AccumulatedMinutes);
        Assert.True(paced.Pinned);
    }

    [PostgresFact]
    public async Task Concurrent_promotions_and_retries_create_one_link_and_undo_replays_as_reversed()
    {
        var id = await SeedQuestion();
        var key = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            await using var db = Db();
            return await OpenQuestionPromotionService.PromoteAsync(db, id, new(i < 3 ? key : Guid.NewGuid(), Stamp), Day, default);
        }));
        var created = Assert.Single(results, r => r?.Outcome == "created")!;
        Assert.All(results, r => Assert.Equal(created.TodoId, r!.TodoId));
        await using var read = Db();
        Assert.Equal(Day, (await read.TodoItems.SingleAsync()).PlannedFor);
        var request = (await read.OpenQuestionPromotions.AsNoTracking().SingleAsync()).RequestId;
        await OpenQuestionPromotionService.UndoAsync(read, id, default, created.TodoId);
        Assert.False(await read.TodoItems.AnyAsync());
        var replay = await OpenQuestionPromotionService.PromoteAsync(read, id, new(request, Stamp), Day.AddDays(1), default);
        Assert.Equal("reversed", replay!.Outcome);
        Assert.Equal("Check on Monday", (await read.OpenQuestions.SingleAsync()).OwnerAckNote);
    }

    [PostgresFact]
    public async Task Undo_waits_for_a_concurrent_due_date_edit_and_preserves_it()
    {
        var id = await SeedQuestion();
        await using var creator = Db();
        var receipt = await OpenQuestionPromotionService.PromoteAsync(creator, id, new(Guid.NewGuid(), Stamp), Day, default);
        await using var writer = Db();
        await using var tx = await writer.Database.BeginTransactionAsync();
        (await writer.TodoItems.SingleAsync()).DueAt = Stamp.AddDays(2);
        await writer.SaveChangesAsync();
        var undo = OpenQuestionPromotionService.UndoAsync(creator, id, default, receipt!.TodoId);
        await tx.CommitAsync();
        await Assert.ThrowsAsync<PromotionConflictException>(() => undo);
        await using var check = Db();
        Assert.Equal(Stamp.AddDays(2), (await check.TodoItems.SingleAsync()).DueAt);
        Assert.Null((await check.OpenQuestionPromotions.SingleAsync()).ReversedAt);
    }

    [PostgresFact]
    public async Task A_resolution_on_another_connection_wins_over_stale_cached_state()
    {
        var id = await SeedQuestion();
        await using var creator = Db();
        await creator.OpenQuestions.LoadAsync();
        await using var writer = Db();
        await using var tx = await writer.Database.BeginTransactionAsync();
        var source = await writer.OpenQuestions.SingleAsync();
        source.Status = "answered";
        source.ResolvedAt = source.UpdatedAt = Stamp.AddMinutes(2);
        await writer.SaveChangesAsync();
        var adding = OpenQuestionPromotionService.PromoteAsync(creator, id, new(Guid.NewGuid(), Stamp), Day, default);
        await tx.CommitAsync();
        await Assert.ThrowsAsync<PromotionConflictException>(() => adding);
        await using var check = Db();
        Assert.Equal("answered", (await check.OpenQuestions.SingleAsync()).Status);
        Assert.False(await check.TodoItems.AnyAsync());
    }

    sealed class FailReceipt : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<OpenQuestionPromotion>().Any(e => e.State == EntityState.Added))
                throw new DbUpdateException("Synthetic failure after the task write");
            return ValueTask.FromResult(result);
        }
    }

    [PostgresFact]
    public async Task A_failed_receipt_rolls_back_the_task_and_acknowledgement_before_a_retry()
    {
        var id = await SeedQuestion();
        var request = new PromoteTodayRequest(Guid.NewGuid(), Stamp);
        await using (var attempt = Db(new FailReceipt()))
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                OpenQuestionPromotionService.PromoteAsync(attempt, id, request, Day, default));
        await using var check = Db();
        Assert.False(await check.OpenQuestionPromotions.AnyAsync());
        Assert.False(await check.TodoItems.AnyAsync());
        Assert.Equal("open", (await check.OpenQuestions.SingleAsync()).Status);
        Assert.Equal("created", (await OpenQuestionPromotionService.PromoteAsync(check, id, request, Day, default))!.Outcome);
        Assert.Single(await check.TodoItems.ToListAsync());
    }
}
