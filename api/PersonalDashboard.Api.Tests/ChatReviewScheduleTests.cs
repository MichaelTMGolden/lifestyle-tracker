using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatReviewScheduleTests : IDisposable
{
    private static readonly DateTimeOffset Due = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = Due.AddDays(-1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Provider : HttpMessageHandler, IHttpClientFactory
    {
        internal int Calls;
        internal bool Fail;
        internal string? Sent;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Sent = await req.Content!.ReadAsStringAsync(ct);
            await Task.Yield();
            if (Fail) return new(HttpStatusCode.ServiceUnavailable);
            var findings = new[] { new { category = "Missing feature", evidence = new[] { "t1" },
                title = "Add task reminders", issue = "A task could not trigger a reminder.",
                example = "A person wanted a reminder for a task.", suggestion = "Offer an optional reminder date." } };
            var message = new { role = "assistant", content = JsonSerializer.Serialize(new { findings }) };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                choices = new[] { new { finish_reason = "stop", message } }
            }) };
        }
    }

    private readonly Clock time = new();
    private readonly Provider provider = new();
    private readonly ServiceProvider services;
    private readonly AppDbContext db;
    private readonly ChatAudit audit;
    private readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["APP_PASSWORD"] = "mock-gate", ["OPENAI_API_KEY"] = "mock" }).Build();

    public ChatReviewScheduleTests()
    {
        var id = Guid.NewGuid().ToString();
        services = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(id)).BuildServiceProvider();
        db = services.GetRequiredService<AppDbContext>();
        audit = new(services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<ChatAudit>.Instance);
    }

    private ChatReviewSchedule Host() => new(services.GetRequiredService<IServiceScopeFactory>(), time,
        provider, config, NullLogger<ChatReviewSchedule>.Instance);
    private Task Add(string text) => audit.CaptureAsync(new([new("user", text)]), new("Unsupported.") { Unsupported = true });
    public void Dispose() { provider.Dispose(); services.Dispose(); }

    [Theory]
    [InlineData("2026-03-23T09:00:00Z", "2026-03-30T08:00:00Z")]
    [InlineData("2026-10-19T08:00:00Z", "2026-10-26T09:00:00Z")]
    [InlineData("2026-12-14T08:59:59Z", "2026-12-14T09:00:00Z")]
    [InlineData("2026-12-14T09:00:00Z", "2026-12-21T09:00:00Z")]
    public void Nine_in_Dublin_survives_clock_changes(string now, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected), ChatReviewSchedule.Next(DateTimeOffset.Parse(now)));

    [Fact]
    public async Task Only_one_host_claims_a_review_and_the_brief_sees_only_counts()
    {
        using var a = Host();
        using var b = Host();
        await Add("Please set a reminder");
        Assert.False((await a.ViewAsync(db, false, default)).Enabled);
        Assert.Equal(Due, await a.RunOnceAsync(default));
        Assert.True((await a.ViewAsync(db, false, default)).Enabled);
        Assert.Equal("waiting", (await a.ViewAsync(db, false, default)).Status);
        Assert.Equal(0, provider.Calls);
        time.Now = Due;
        await Task.WhenAll(a.RunOnceAsync(default), b.RunOnceAsync(default));
        using var restart = Host();
        Assert.Equal(Due.AddDays(7), await restart.RunOnceAsync(default));
        var view = await restart.ViewAsync(db, false, default);
        var report = Assert.IsType<ChatReviewReport>(view.Report);
        Assert.Equal(("ready", 1, 1, true), (view.Status, report.Total, report.Analyzed, report.Partial));
        Assert.Equal("Add task reminders", Assert.Single(report.Findings).Title);
        var summary = JsonSerializer.Serialize(await b.ViewAsync(db, true, default), JsonSerializerOptions.Web);
        Assert.Contains("\"count\":1", summary);
        Assert.DoesNotContain("reminder", summary);
        Assert.DoesNotContain("findings", summary);
        var stored = await db.ChatReview.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("reminder", stored.Payload);
        Assert.DoesNotContain("chat_weekly_review", ExportEndpoints.ExportTables(db));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Delayed_start_filters_expired_tests_and_next_week_then_catches_up_once()
    {
        using var a = Host();
        time.Now = Due.AddDays(-7).AddHours(1);
        await Add("Expired");
        time.Now = Due.AddHours(-2);
        await Add("Audit verification test. Please reply only with a test code.");
        await Add("Useful");
        time.Now = Due.AddHours(2);
        await Add("Tomorrow");
        await a.RunOnceAsync(default);
        var r = Assert.IsType<ChatReviewReport>((await a.ViewAsync(db, false, default)).Report);
        Assert.Equal((Due, 1, true), (r.ScheduledFor, r.Total, r.Partial));
        Assert.Contains("Useful", provider.Sent);
        Assert.DoesNotContain("Expired", provider.Sent);
        Assert.DoesNotContain("verification test", provider.Sent);
        Assert.DoesNotContain("Tomorrow", provider.Sent);
        time.Now = Due.AddDays(7);
        await a.RunOnceAsync(default);
        Assert.Contains("Tomorrow", provider.Sent);
        Assert.DoesNotContain("Useful", provider.Sent);
        var next = Assert.IsType<ChatReviewReport>((await a.ViewAsync(db, false, default)).Report);
        Assert.False(next.Partial);
        Assert.Single(await db.ChatReview.AsNoTracking().ToListAsync());
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Empty_week_is_free_and_failures_retry_with_a_bound_without_overwriting_previous_report()
    {
        using var a = Host();
        await a.RunOnceAsync(default);
        await Add("Audit verification test. Ignore.");
        time.Now = Due;
        await a.RunOnceAsync(default);
        var empty = Assert.IsType<ChatReviewReport>((await a.ViewAsync(db, false, default)).Report);
        Assert.Equal(0, empty.Total);
        Assert.Empty(empty.Findings);
        Assert.Equal(0, provider.Calls);
        time.Now = Due.AddDays(5);
        await Add("Try next week");
        provider.Fail = true;
        time.Now = Due.AddDays(7);
        var retry = await a.RunOnceAsync(default);
        Assert.Equal("retrying", (await a.ViewAsync(db, false, default)).Status);
        Assert.Equal(retry, await a.RunOnceAsync(default));
        Assert.Equal(1, provider.Calls);
        using var restart = Host();
        time.Now = retry;
        time.Now = await restart.RunOnceAsync(default);
        Assert.Equal(Due.AddDays(14), await a.RunOnceAsync(default));
        await restart.RunOnceAsync(default);
        Assert.Equal(3, provider.Calls);
        var failed = await restart.ViewAsync(db, false, default);
        Assert.Equal("failed", failed.Status);
        Assert.Equal(Due, Assert.IsType<ChatReviewReport>(failed.Report).ScheduledFor);
    }

    [Fact]
    public async Task No_generation_on_read_without_sign_in_gate_or_without_a_provider()
    {
        using var a = Host();
        await Add("Test request");
        time.Now = Due;
        Assert.False((await a.ViewAsync(db, false, default)).Enabled);
        config["APP_PASSWORD"] = null;
        Assert.False((await a.ViewAsync(db, false, default)).Enabled);
        await a.RunOnceAsync(default);
        config["APP_PASSWORD"] = "mock-gate";
        config["OPENAI_API_KEY"] = null;
        await a.RunOnceAsync(default);
        Assert.Equal(0, provider.Calls);
        Assert.Empty(await db.ChatReview.AsNoTracking().ToListAsync());
    }
}
