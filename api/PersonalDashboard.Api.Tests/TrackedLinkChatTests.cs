using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class TrackedLinkChatTests : IDisposable
{
    private const string Slack = "https://team.slack.com/archives/C12345/p1797000000123456";
    private const string Parent = "1796999999.123456";
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private sealed class Offline : IHttpClientFactory, IWorkTokenSource
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Saving a link does not need the network.");
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) => throw new InvalidOperationException();
    }

    private Task<ChatReply> Say(string text, Guid? requestId = null, params ChatMessage[] history)
    {
        var offline = new Offline();
        var chat = new AssistantChatService(offline, new ConfigurationBuilder().Build(), db, offline,
            new(db, new EphemeralDataProtectionProvider()));
        return chat.ReplyAsync(new([.. history, new("user", text)], requestId ?? Guid.NewGuid()), new(0), default);
    }

    [Fact]
    public async Task Slack_reply_links_keep_the_thread_context_and_deduplicate_across_copy_variants()
    {
        var reply = await Say($"Track this important Slack message: {Slack}?cid=C12345&thread_ts={Parent}&utm_source=copy — Discuss the handoff");
        Assert.Equal("tracked_link", reply.AppliedKind);
        Assert.Contains("Tracked links", reply.Reply);
        await Say("Save " + Slack);
        var item = Assert.Single(await WorkTrackedLinks.OpenAsync(db, default));
        Assert.Equal("Discuss the handoff", item.Title);
        Assert.Equal($"{Slack}?thread_ts={Parent}&cid=C12345", item.Url);
        Assert.Contains(item.Title, (await Say("Show my tracked links")).Reply);
        Assert.DoesNotContain(await db.AppSecrets.ToListAsync(), x => x.Value.Contains("Discuss the handoff") || x.Value.Contains("slack.com"));
    }

    [Fact]
    public async Task Bare_links_need_intent_but_pasting_after_an_explicit_request_does_not_need_another_confirmation()
    {
        var prompt = await Say(Slack);
        Assert.Null(prompt.AppliedKind);
        Assert.Empty(await WorkTrackedLinks.OpenAsync(db, default));
        var tracked = await Say("Track it as Ask Lee about the handoff", null, new("user", Slack), new("assistant", prompt.Reply));
        Assert.Equal("tracked_link", tracked.AppliedKind);
        var other = Slack.Replace("123456", "234567");
        var paste = await Say("Can you save this Slack message?");
        var saved = await Say(other, null, new("user", "Can you save this Slack message?"), new("assistant", paste.Reply));
        Assert.Equal("tracked_link", saved.AppliedKind);
        Assert.Equal(2, (await WorkTrackedLinks.OpenAsync(db, default)).Count);
    }

    [Fact]
    public async Task Retries_do_not_resurrect_closed_links_and_stale_completion_does_not_close_a_new_instance()
    {
        const string url = "https://docs.example.com/handoff?view=open#next";
        const string instruction = "Save " + url + " as Handoff doc";
        var receipt = Guid.NewGuid();
        await Say(instruction, receipt);
        var old = Assert.Single(await WorkTrackedLinks.OpenAsync(db, default));
        Assert.Equal(url, old.Url);
        await WorkTrackedLinks.CompleteAsync(old.Id, db, default);
        await Say(instruction, receipt);
        Assert.Empty(await WorkTrackedLinks.OpenAsync(db, default));
        var conflict = await Say("Track " + Slack, receipt);
        Assert.Null(conflict.AppliedKind);
        Assert.Empty(await WorkTrackedLinks.OpenAsync(db, default));
        await Say(instruction);
        await WorkTrackedLinks.CompleteAsync(old.Id, db, default);
        Assert.NotEqual(old.Id, Assert.Single(await WorkTrackedLinks.OpenAsync(db, default)).Id);
    }

    [Theory]
    [InlineData("Track https://user:name@team.slack.com/archives/C12345/p1797000000123456")]
    [InlineData("Track this Slack message: https://team.slack.com.attacker.test/archives/C12345/p1797000000123456")]
    [InlineData("Track https://team.slack.com/apps/A123")]
    [InlineData("Track https://team.slack.com/archives/C12345/p1797000000123456?thread_ts=1898999999.123456")]
    [InlineData("Track javascript:alert(1)")]
    [InlineData("Track http://example.com/doc")]
    [InlineData("Track https://example.com/first and https://example.com/second")]
    public async Task Unsafe_or_ambiguous_link_instructions_do_not_save(string text)
    {
        Assert.Null((await Say(text)).AppliedKind);
        Assert.Empty(await WorkTrackedLinks.OpenAsync(db, default));
    }

    [Theory]
    [InlineData("If I say track this {0}, what happens?")]
    [InlineData("Don't track {0}")]
    [InlineData("Track {0} if the release is approved")]
    [InlineData("Track {0} and log 10 minutes of guitar")]
    public async Task Mentions_quoted_or_conditional_directions_cannot_write(string template)
    {
        // No provider is configured, so unsupported discussion may fall through to normal chat.
        try { Assert.Null((await Say(string.Format(template, Slack))).AppliedKind); }
        catch (ChatException error) { Assert.Equal(503, error.StatusCode); }
        Assert.Empty(await WorkTrackedLinks.OpenAsync(db, default));
    }

    public void Dispose() => db.Dispose();
}
