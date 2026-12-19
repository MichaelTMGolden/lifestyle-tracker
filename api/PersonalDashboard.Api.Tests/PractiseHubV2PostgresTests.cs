using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.PractiseHubV2;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>Runs only when PD_V2_TEST_PG names a disposable Postgres server (never a real database).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PD_V2_TEST_PG")))
            Skip = "Set PD_V2_TEST_PG to a disposable Postgres connection string to run.";
    }
}

/// <summary>Uniqueness races and the owner lock on real Postgres, each test in a fresh migrated database.</summary>
public sealed class PractiseHubV2PostgresTests : IAsyncLifetime
{
    static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    readonly string? server = Environment.GetEnvironmentVariable("PD_V2_TEST_PG");
    readonly string name = "pdv2_test_" + Guid.NewGuid().ToString("N")[..12];
    string Conn => $"{server};Database={name}";
    AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Conn).Options);

    public async Task InitializeAsync()
    {
        if (server is null) return;
        await using var db = Db();
        await db.Database.MigrateAsync();
        db.Habits.AddRange(new Habit { Name = "Singing", TracksTime = true }, new Habit { Name = "Songwriting", TracksTime = true });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (server is null) return;
        await using var db = Db();
        await db.Database.EnsureDeletedAsync();
    }

    static CommandEnvelope Env(PracticeAccess a, string kind, Guid entity, object payload, Guid? op = null, string device = "phone-1") =>
        new(op ?? Guid.NewGuid(), device, 2, a.GrantVersion, kind, entity, 0, Now, "2026-12-11", "Europe/Dublin",
            JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web), null);

    async Task<CommandResult[]> Race(Func<CommandEnvelope> envelope, int n = 6)
    {
        PracticeAccess access;
        await using (var db = Db()) access = await PracticeOwner.OwnerAccessAsync(db);
        var envs = Enumerable.Range(0, n).Select(_ => envelope()).ToList();
        return await Task.WhenAll(envs.Select(async e =>
        {
            await using var db = Db();
            return await PracticeCommands.ExecuteAsync(db, access, e, Now);
        }));
    }

    [PostgresFact]
    public async Task The_same_operation_sent_concurrently_applies_once_and_replays_the_receipt()
    {
        PracticeAccess a;
        await using (var db = Db()) a = await PracticeOwner.OwnerAccessAsync(db);
        var op = Guid.NewGuid();
        var session = Guid.NewGuid();
        var env = Env(a, "session.save", session, new SessionSavePayload("ghostie", "voice", null, null, 600, false, null), op);
        var results = await Race(() => env);
        Assert.All(results, r => Assert.Equal(200, r.HttpStatus));
        Assert.Single(results, r => r.Receipt!.Status == V2Protocol.Status.Applied);
        await using var check = Db();
        Assert.Equal(1, await check.PracticeOperations.CountAsync(o => o.OperationId == op));
        Assert.Equal(10, (await check.HabitLogs.SingleAsync()).Minutes);
    }

    [PostgresFact]
    public async Task Two_devices_completing_one_step_concurrently_make_one_completion()
    {
        PracticeAccess a;
        Guid run = Guid.NewGuid(), step = Guid.NewGuid();
        await using (var db = Db())
        {
            a = await PracticeOwner.OwnerAccessAsync(db);
            var start = Env(a, "run.start", run, new RunStartPayload("prog", "v1", "Restart", "programme", Guid.NewGuid(),
                [new StepSnapshot(step, 1, 0, "rhythm_prosody", 10, "Stop", null, null, "p.0", "Write.")]));
            Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, a, start, Now)).HttpStatus);
        }
        var device = 0;
        var results = await Race(() => Env(a, "step.complete", Guid.NewGuid(),
            new StepCompletePayload(run, step, 1, 0, "paper", null, null), device: $"device-{device++}"));
        Assert.All(results, r => Assert.Equal(200, r.HttpStatus));
        await using var check = Db();
        Assert.Equal(1, await check.PracticeCompletions.CountAsync());
    }

    [PostgresFact]
    public async Task Concurrent_reminder_passes_claim_one_delivery()
    {
        Guid id = Guid.NewGuid();
        await using (var db = Db())
        {
            var a = await PracticeOwner.OwnerAccessAsync(db);
            var agree = Env(a, "commitment.agree", id, new CommitmentAgreePayload(null, "Verse", "Photo", "Open", Now.AddMinutes(10), "UTC", "push", null));
            Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, a, agree, Now)).HttpStatus);
            await CommitmentReminders.SaveSettingsAsync(db, new(true, "push", 10));
        }
        var notifier = new CountingNotifier();
        var sent = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var db = Db();
            return await CommitmentReminders.RunOnceAsync(db, notifier, Now.AddMinutes(1));
        }));
        Assert.Equal(1, sent.Sum());
        Assert.Equal(1, notifier.Count);
        await using var check = Db();
        Assert.Equal(1, await check.PracticeReminderDeliveries.CountAsync());
    }

    sealed class CountingNotifier : ICommitmentNotifier
    {
        int count;
        public int Count => count;
        public Task<bool> SendAsync(AppDbContext db, PersonalDashboard.Api.Push.PushSender.Note note, CancellationToken ct)
        {
            Interlocked.Increment(ref count);
            return Task.FromResult(true);
        }
    }
}
