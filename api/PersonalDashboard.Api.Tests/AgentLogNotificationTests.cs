using System.Data;
using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class AgentLogNotificationTests
{
    [PostgresFact]
    public async Task Listener_only_signals_committed_writes_and_releases_connection_on_disconnect()
    {
        var server = Environment.GetEnvironmentVariable("PD_V2_TEST_PG")!;
        var connection = new NpgsqlConnectionStringBuilder(server)
        {
            Database = "pd_log_test_" + Guid.NewGuid().ToString("N"), Pooling = false
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            await using var listener = new AppDbContext(options);
            using var disconnect = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = disconnect.Token;
            var pipe = new Pipe();
            await using var output = pipe.Writer.AsStream();
            using var input = new StreamReader(pipe.Reader.AsStream());
            var context = new DefaultHttpContext();
            context.Response.Body = output;
            var stream = AgentLogNotifications.StreamAsync(context, listener, ct);
            try
            {
                Assert.Equal("data: ready", await input.ReadLineAsync(ct));
                Assert.Equal("", await input.ReadLineAsync(ct));
                Assert.Equal("text/event-stream", context.Response.ContentType);

                // Dashboard actions own the transaction, which can still roll back
                // after the writer returns. Listen before either attempted write.
                var change = input.ReadLineAsync(ct).AsTask();
                var entry = new AgentLogInput(Guid.NewGuid(), Guid.NewGuid(), "Test handoff", "Writer",
                    "started", null, DateTimeOffset.UtcNow);
                await using (var tx = await db.Database.BeginTransactionAsync(ct))
                {
                    Assert.Equal(204, (await AgentLogStore.RecordAsync(db, entry, ct)).StatusCode);
                    await tx.RollbackAsync(ct);
                }
                db.ChangeTracker.Clear();
                await using (var tx = await db.Database.BeginTransactionAsync(ct))
                {
                    Assert.Equal(204, (await AgentLogStore.RecordAsync(db, entry, ct)).StatusCode);
                    await Assert.ThrowsAsync<TimeoutException>(() => change.WaitAsync(TimeSpan.FromMilliseconds(250)));
                    await tx.CommitAsync(ct);
                }
                Assert.Equal("data: changed", await change.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal("", await input.ReadLineAsync(ct));
                await using var peer = new AppDbContext(options);
                Assert.Equal(entry.TaskId, Assert.Single((await AgentLogStore.TodayAsync(peer, ct)).Tasks).TaskId);

                // A direct agent write commits inside RecordAsync. The same listener
                // must still be active and the new handoff visible to another agent.
                var update = entry with { EventId = Guid.NewGuid(), Status = "update", Note = "Ready to review",
                    Actor = "Second agent", OccurredAt = DateTimeOffset.UtcNow };
                Assert.Equal(204, (await AgentLogStore.RecordAsync(db, update, ct)).StatusCode);
                Assert.Equal("data: changed", await input.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
                var task = Assert.Single((await AgentLogStore.TodayAsync(peer, ct)).Tasks);
                Assert.Equal((update.Actor, update.Note), (task.Actor, task.Note));
            }
            finally
            {
                disconnect.Cancel();
                try { await stream.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) when (disconnect.IsCancellationRequested) { }
            }
            Assert.Equal(ConnectionState.Closed, listener.Database.GetDbConnection().State);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
