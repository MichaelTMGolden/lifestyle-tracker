using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class AgentLogIngestTests
{
    private const string TestKey = "fixture-agent-write-key";
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["AGENT_LOG_KEY_SHA256"] =
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(TestKey))) }).Build();

    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed record Event(Guid EventId, Guid TaskId, string Title, string Agent, string Status,
        string? Ticket, string OccurredAt);

    private static Event Started() => new(Guid.NewGuid(), Guid.NewGuid(), "Verify the fixture", "Codex", "started",
        "BAE-123", "2026-03-29T12:05:01.1234567+01:00");

    private static async Task<int?> Send(AppDbContext db, byte[] bytes, string key = TestKey)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {key}";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(bytes); // no Content-Length, as in a chunked request
        var response = await AgentLogStore.Ingest(context.Request, Config, db, default);
        Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
        return Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode;
    }

    private static Task<int?> Send(AppDbContext db, Event input, string key = TestKey) =>
        Send(db, JsonSerializer.SerializeToUtf8Bytes(input, new JsonSerializerOptions(JsonSerializerDefaults.Web)), key);

    private static async Task<(int Status, IHeaderDictionary Headers, byte[] Body)> Read(AppDbContext db,
        string? ifNoneMatch = null, string key = TestKey, string accept = "application/json", bool gzip = false)
    {
        using var services = new ServiceCollection().AddLogging().AddResponseCompression().BuildServiceProvider();
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Headers.Authorization = $"Bearer {key}";
        context.Request.Headers.Accept = accept;
        if (gzip) context.Request.Headers.AcceptEncoding = "gzip";
        if (ifNoneMatch != null) context.Request.Headers.IfNoneMatch = ifNoneMatch;
        context.Response.Body = body;
        var app = new ApplicationBuilder(services);
        app.UseResponseCompression();
        app.Run(async ctx =>
        {
            var result = await AgentLogStore.ReadToday(ctx.Request, Config, db, ctx.RequestAborted);
            await result.ExecuteAsync(ctx);
        });
        await app.Build()(context);
        Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
        return (context.Response.StatusCode, context.Response.Headers, body.ToArray());
    }

    [Fact]
    public async Task Unchanged_log_sends_no_body_and_a_new_handoff_invalidates_the_tag()
    {
        await using var db = Database();
        var start = new AgentLogInput(Guid.NewGuid(), Guid.NewGuid(), "Check handoff", "Codex", "started",
            null, DateTimeOffset.UtcNow);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, start, default)).StatusCode);
        var first = await Read(db);
        Assert.Equal(200, first.Status);
        Assert.StartsWith("application/json", first.Headers.ContentType.ToString());
        var tag = first.Headers.ETag.ToString();
        Assert.Equal($"W/\"{Convert.ToHexStringLower(SHA256.HashData(first.Body))}\"", tag);
        var gzip = await Read(db, gzip: true);
        Assert.Equal(tag, gzip.Headers.ETag.ToString());
        Assert.Equal("gzip", gzip.Headers.ContentEncoding.ToString());
        using var stream = new GZipStream(new MemoryStream(gzip.Body), CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        await stream.CopyToAsync(decoded);
        Assert.Equal(first.Body, decoded.ToArray());

        foreach (var validator in new[] { tag, $"\"stale\", {tag[2..]}", "*" })
        {
            var unchanged = await Read(db, validator, gzip: true);
            Assert.Equal(304, unchanged.Status);
            Assert.Equal(tag, unchanged.Headers.ETag.ToString());
            Assert.Empty(unchanged.Body);
        }

        var update = start with { EventId = Guid.NewGuid(), Status = "update", Actor = "Claude", Note = "Ready" };
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, update, default)).StatusCode);
        var changed = await Read(db, tag);
        Assert.Equal(200, changed.Status);
        Assert.NotEqual(tag, changed.Headers.ETag.ToString());
        using var json = JsonDocument.Parse(changed.Body);
        Assert.Equal("Ready", json.RootElement.GetProperty("tasks")[0].GetProperty("note").GetString());
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/event-stream")]
    public async Task Authorization_precedes_log_validation_and_notifications(string accept)
    {
        await using var db = Database();
        var denied = await Read(db, "*", "wrong-key", accept);
        Assert.Equal(401, denied.Status);
        Assert.False(denied.Headers.ContainsKey("ETag"));
        Assert.Empty(denied.Body);
    }

    [Fact]
    public void Independent_installations_can_be_enrolled_and_revoked_individually()
    {
        static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        var both = Hash("first") + ", " + Hash("second");
        Assert.True(AgentLogStore.Authorized("Bearer first", both));
        Assert.True(AgentLogStore.Authorized("Bearer second", both));
        Assert.False(AgentLogStore.Authorized("Bearer third", both));
        Assert.False(AgentLogStore.Authorized("Bearer first", Hash("second")));
        Assert.False(AgentLogStore.Authorized("Bearer first", both + ",malformed"));
        Assert.False(AgentLogStore.Authorized("Bearer first", string.Join(',', Enumerable.Repeat(Hash("first"), 33))));
    }

    [Fact]
    public async Task Out_of_order_retries_preserve_finished_state_and_stable_task_identity()
    {
        await using var db = Database();
        var start = Started();
        var finish = start with { EventId = Guid.NewGuid(), Status = "finished", OccurredAt = "2026-03-29T12:35:12Z" };
        Assert.Equal(204, await Send(db, finish));
        Assert.Equal(204, await Send(db, start));
        Assert.Equal(204, await Send(db, start));
        Assert.Equal(204, await Send(db, finish));
        Assert.Equal(409, await Send(db, finish with { TaskId = Guid.NewGuid() }));
        Assert.Equal(409, await Send(db, start with { EventId = Guid.NewGuid() }));
        Assert.Equal(409, await Send(db, start with { Title = "Different task" }));
        Assert.Equal(409, await Send(db, start with { OccurredAt = finish.OccurredAt }));
        Assert.Equal(2, await db.AgentLogEvents.CountAsync());
        var entry = Assert.Single(await AgentLogStore.LatestAsync(db, default));
        Assert.Equal("finished", entry.Status);
        Assert.Equal(start.TaskId, entry.TaskId);
        Assert.Equal(start.Ticket, entry.Ticket);
        Assert.Equal(DateTimeOffset.Parse(finish.OccurredAt), entry.OccurredAt);
    }

    [Fact]
    public async Task History_window_preserves_active_tasks_and_relevant_finishes_without_resurrecting_old_starts()
    {
        await using var db = Database();
        var old = Started();
        Assert.Equal(204, await Send(db, old));
        Assert.Equal(204, await Send(db, old with { EventId = Guid.NewGuid(), Status = "finished" }));
        var active = Started() with { Ticket = null };
        Assert.Equal(204, await Send(db, active));
        var cutoff = DateTimeOffset.Parse("2026-04-30T00:00:00Z");
        Assert.Equal(active.TaskId, Assert.Single(await AgentLogStore.LatestAsync(db, default, cutoff)).TaskId);
        var included = await AgentLogStore.LatestAsync(db, default, cutoff, ["BAE-123"]);
        Assert.Equal(2, included.Count);
        Assert.Contains(included, e => e.TaskId == old.TaskId && e.Status == "finished");
    }

    [Fact]
    public async Task Independent_ticketless_tasks_can_share_a_title()
    {
        await using var db = Database();
        var first = Started() with { Ticket = null };
        var second = first with { EventId = Guid.NewGuid(), TaskId = Guid.NewGuid(), Agent = "Claude" };
        Assert.Equal(204, await Send(db, first));
        Assert.Equal(204, await Send(db, second));
        Assert.Equal(2, (await AgentLogStore.LatestAsync(db, default)).Count);
    }

    [Fact]
    public async Task Hosted_confirmation_checks_for_a_finish_from_another_agent_before_updating()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var chat = new AppDbContext(options);
        await using var other = new AppDbContext(options);
        var start = new AgentLogInput(Guid.NewGuid(), Guid.NewGuid(), "Review task", "Dashboard", "started", null,
            DateTimeOffset.UtcNow);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(chat, start, default)).StatusCode);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(other, start with { EventId = Guid.NewGuid(), Status = "finished" }, default)).StatusCode);
        var preview = start with { EventId = Guid.NewGuid(), Status = "update", Note = "Stale handoff" };
        Assert.Equal(409, (await AgentLogStore.RecordAsync(chat, preview, default, requireOpen: true)).StatusCode);
        Assert.Equal(2, await AgentLogStore.RevisionAsync(chat, default));
    }

    [Fact]
    public async Task Todays_log_includes_carried_work_and_ordered_updates_from_different_agents()
    {
        await using var db = Database();
        var today = WorkBriefGenerator.Today;
        var midnight = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin));
        var start = new AgentLogInput(Guid.NewGuid(), Guid.NewGuid(), "Carry ticket", "Codex", "started", null,
            midnight.AddHours(-2), "Waiting for review");
        var first = start with { EventId = Guid.NewGuid(), Status = "update", OccurredAt = midnight.AddHours(1),
            Note = "Checked the change", Actor = "Claude" };
        var second = first with { EventId = Guid.NewGuid(), OccurredAt = midnight.AddHours(2), Note = "Ready for review" };
        var finish = second with { EventId = Guid.NewGuid(), Status = "finished", OccurredAt = midnight.AddHours(3), Note = null };
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, second, default)).StatusCode);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, start, default)).StatusCode);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, first, default)).StatusCode);
        var day = await AgentLogStore.TodayAsync(db, default);
        Assert.Equal(today, day.Day);
        Assert.Equal(new[] { first.EventId, second.EventId }, day.Events.Select(e => e.EventId));
        var current = Assert.Single(day.Tasks);
        Assert.Equal("started", current.Status);
        Assert.Equal(start.OccurredAt, current.StartedAt);
        Assert.Equal(second.Note, current.Note);
        Assert.Equal("Claude", current.Actor);
        Assert.Equal("Codex", current.Agent);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, finish, default, requireOpen: true)).StatusCode);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, finish, default, requireOpen: true)).StatusCode);
        var late = second with { EventId = Guid.NewGuid(), OccurredAt = finish.OccurredAt.AddHours(1), Note = "Late upload" };
        Assert.Equal(409, (await AgentLogStore.RecordAsync(db, late, default, requireOpen: true)).StatusCode);
        Assert.Equal(204, (await AgentLogStore.RecordAsync(db, late, default)).StatusCode);
        day = await AgentLogStore.TodayAsync(db, default);
        var closed = Assert.Single(day.Tasks);
        Assert.Equal("finished", closed.Status);
        Assert.Equal(second.Note, closed.Note);
        Assert.Equal(finish.OccurredAt, closed.OccurredAt);
    }

    [Fact]
    public async Task Ingest_rejects_bad_auth_invalid_data_and_oversized_chunked_requests()
    {
        await using var db = Database();
        var input = Started();
        Assert.Equal(401, await Send(db, input, "wrong-key"));
        Assert.Equal(413, await Send(db, new byte[AgentLogStore.MaxBodyBytes + 1]));
        Assert.Equal(400, await Send(db, input with { Status = "ready" }));
        Assert.Equal(400, await Send(db, input with { OccurredAt = "2026-03-29T11:00:00" }));
        Assert.Equal(400, await Send(db, input with { Title = new string('x', 161) }));
        Assert.Equal(400, await Send(db, input with { Ticket = "ticket-url" }));
        var withExtraData = JsonSerializer.Serialize(input).TrimEnd('}') + ",\"noteBody\":\"not-accepted\"}";
        Assert.Equal(400, await Send(db, Encoding.UTF8.GetBytes(withExtraData)));
        Assert.Empty(await db.AgentLogEvents.ToListAsync());
    }
}
