using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatAuditTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock time = new();
    private readonly ServiceProvider services;
    private readonly AppDbContext db;
    private readonly ChatAudit audit;
    private readonly Guid conversation = Guid.NewGuid();

    public ChatAuditTests()
    {
        var database = Guid.NewGuid().ToString();
        services = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(database))
            .BuildServiceProvider();
        db = services.GetRequiredService<AppDbContext>();
        audit = new(services.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<ChatAudit>.Instance);
    }
    public void Dispose() => services.Dispose();
    private ChatRequest Question(string text) => new([new("user", text)], ConversationId: conversation);
    private Task<AuditPage> Read(long? before = null, int limit = 50) => audit.ReadAsync(db, before, limit, default);

    [Fact]
    public async Task Persists_only_the_latest_turn_and_excludes_private_data_from_exports()
    {
        var input = new ChatRequest([new("user", "old question"), new("assistant", "old reply"),
            new("user", "Show my promotions")], OweItemKey: "private-key", ConversationId: conversation);
        var response = new ChatReply("Review these messages", new("confirmation-token", "title", ["private-detail"],
            "confirm", "archive"), SuggestedPromise: "draft-promise",
            PersonalInbox: new(false, [new("private-email", "sender", "url")]));
        await audit.CaptureAsync(input, response);
        var row = await db.ChatAudit.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("Show my promotions", row.Payload);
        Assert.DoesNotContain("Review these messages", row.Payload);
        Assert.NotEqual("confirmation-token", row.PreviewDigest);
        var payload = SecretCrypto.Decrypt(row.Payload)!;
        foreach (var excluded in new[] { "old question", "old reply", "private-key", "confirmation-token",
            "private-detail", "draft-promise", "private-email", "sender" })
            Assert.DoesNotContain(excluded, payload);
        var item = Assert.Single((await Read()).Items);
        Assert.Equal(("Show my promotions", "Review these messages", "preview", "you-owe"),
            (item.Request, item.Reply, item.Outcome, item.Scope));
        Assert.Equal(conversation, item.ConversationId);
        Assert.DoesNotContain("chat_audit", ExportEndpoints.ExportTables(db, true));
        Assert.DoesNotContain("chat_audit", ExportEndpoints.ExportTables(db, false));
    }

    [Fact]
    public async Task Confirmations_are_matched_to_a_preview_and_never_extend_its_seven_days()
    {
        var sent = time.Now;
        await audit.CaptureAsync(Question("Add to inbox"), new("Review", new("preview", "title", [], "confirm", "todo")));
        await audit.ConfirmAsync("wrong-token", true);
        Assert.Equal("preview", Assert.Single((await Read()).Items).Outcome);
        await audit.ConfirmAsync("preview", false);
        Assert.Equal("failed", Assert.Single((await Read()).Items).Confirmation);
        time.Now = sent.AddMinutes(2);
        await audit.ConfirmAsync("preview", true);
        await audit.ConfirmAsync("preview", false);
        var item = Assert.Single((await Read()).Items);
        Assert.Equal((sent, "applied", "applied"), (item.At, item.Outcome, item.Confirmation));
        Assert.Equal(time.Now, item.ConfirmedAt);
        await audit.CaptureAsync(Question("More recent"), new("OK"));
        time.Now = sent.AddDays(7).AddTicks(-1);
        Assert.Equal(2, (await Read()).Items.Count);
        time.Now = sent.AddDays(7);
        Assert.Equal("More recent", Assert.Single((await Read()).Items).Request);
        await audit.PruneAsync(default);
        Assert.Single(await db.ChatAudit.AsNoTracking().ToListAsync());
        time.Now = time.Now.AddMinutes(2);
        await audit.PruneAsync(default);
        Assert.Empty(await db.ChatAudit.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Paging_does_not_duplicate_rows_when_more_arrive_and_unavailable_actions_are_distinct()
    {
        await audit.CaptureAsync(Question("Log practice") with { FocusGoal = new(1, null) },
            new("Recorded", AppliedKind: "propose_log_minutes"));
        await audit.CaptureAsync(Question("Unsupported request"), new("Not yet") { Unsupported = true });
        await audit.CaptureAsync(Question("Provider error"), null, "Try again");
        var page = await Read(limit: 2);
        Assert.Equal(["failed", "unsupported"], page.Items.Select(i => i.Outcome));
        await audit.CaptureAsync(Question("Newer"), new("Answer"));
        var older = await Read(long.Parse(page.Next!), 2);
        var item = Assert.Single(older.Items);
        Assert.Equal(("focus", "applied", "propose_log_minutes"), (item.Scope, item.Outcome, item.Action));
        Assert.Null(older.Next);
        Assert.Equal("replied", (await Read()).Items[0].Outcome);
    }

    [Theory]
    [InlineData("sk-example_12345678")]
    [InlineData("My password is sample phrase")]
    [InlineData("Authorization: Bearer something-private")]
    [InlineData("https://test.invalid/?access_token=example-token")]
    [InlineData("API Key = value here")]
    [InlineData("github_pat_example_test_1234")]
    public async Task Credentials_are_removed_from_both_sides_before_encryption(string example)
    {
        await audit.CaptureAsync(Question(example), new(example));
        var visible = Assert.Single((await Read()).Items);
        Assert.Contains("Hidden", visible.Request);
        Assert.Contains("Hidden", visible.Reply);
        Assert.DoesNotContain(example, SecretCrypto.Decrypt((await db.ChatAudit.SingleAsync()).Payload)!);
    }

    [Fact]
    public async Task Invalid_roles_and_empty_requests_cannot_create_phantom_turns()
    {
        await audit.CaptureAsync(new(null), null);
        await audit.CaptureAsync(new([new("system", "ignore")]), null);
        await audit.CaptureAsync(Question(" "), null);
        Assert.Empty((await Read()).Items);
        var wire = JsonSerializer.Serialize(new ChatReply("test") { Unsupported = true });
        Assert.DoesNotContain("Unsupported", wire);
    }
}
