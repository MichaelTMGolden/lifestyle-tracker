using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class OweItemChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly BriefItem ask = new(BriefEvidence.KeyFor("Gmail statement", "ab12:cd34"),
        "Confirm the design handoff", "Avery asked which design everyone should use.",
        [new("Original email", "https://mail.google.com/mail/u/?authuser=me%40example.org#all/ab12")])
        { IsTrackedQuestion = true, RequestedBy = "Avery", DirectRequestKind = "reply", AskedAt = DateTimeOffset.UtcNow.AddDays(-1) };

    private class Sources(Func<HttpRequestMessage, object> response) : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) => Task.FromResult("mock");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response(req)) });
    }

    private async Task<AssistantChatService> SeedAsync()
    {
        var brief = new WorkBriefResult(WorkBriefGenerator.Today, null, [ask], [], []) { WorkRefreshedAt = DateTimeOffset.UtcNow };
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = SecretCrypto.Encrypt(
            JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null))) });
        await db.SaveChangesAsync();
        var source = new Sources(_ => throw new InvalidOperationException("Explicit item actions must be local."));
        return new(source, new ConfigurationBuilder().Build(), db, source, new(db, new EphemeralDataProtectionProvider()));
    }

    private Task<ChatReply> Ask(AssistantChatService chat, string text, Guid? requestId = null) =>
        chat.ReplyAsync(new([new("user", text)], requestId ?? Guid.NewGuid(), ask.Key), new ClientClock(0), default);

    [Fact]
    public async Task Answer_is_grounded_and_compound_command_closes_only_the_question()
    {
        var chat = await SeedAsync();
        var why = await Ask(chat, "Why do I owe this?");
        Assert.Contains(ask.Reason, why.Reply);
        Assert.Contains(ask.Sources[0].Url, why.Reply);
        Assert.Null(why.AppliedKind);

        var id = Guid.NewGuid();
        const string cmd = "Mark this as handled and track my promise to send the deck Friday";
        Assert.Equal("owe_promise", (await Ask(chat, cmd, id)).AppliedKind);
        await Ask(chat, cmd, id);
        var item = await WorkOweItems.ReadAsync(ask.Key, db, default);
        Assert.Equal("handled", item!.Status);
        var promise = Assert.Single(item.Promises);
        Assert.Equal("send the deck Friday", promise.Title);
        Assert.Null(promise.CompletedAt);
        Assert.Empty(db.TodoItems);

        Assert.Equal("owe_promise", (await Ask(chat, "mark my promise done")).AppliedKind);
        Assert.Empty(await WorkOweItems.OpenPromisesAsync(db, default));
        Assert.Contains("already completed", (await Ask(chat, cmd, id)).Reply);
    }

    [Theory]
    [InlineData("Should I mark this handled?")]
    [InlineData("Don't mark this handled")]
    [InlineData("She wrote: mark this handled")]
    [InlineData("Track my promise to send this, but don't actually save it")]
    public async Task Discussion_does_not_change_the_question_or_create_a_promise(string text)
    {
        var chat = await SeedAsync();
        Assert.Null((await Ask(chat, text)).AppliedKind);
        var item = await WorkOweItems.ReadAsync(ask.Key, db, default);
        Assert.Equal("open", item!.Status);
        Assert.Empty(item.Promises);
    }

    [Fact]
    public async Task A_promise_suggestion_needs_owner_evidence_and_creates_nothing_until_selected()
    {
        await SeedAsync();
        const string quote = "I promised to send the deck Friday";
        const string title = "Send the deck Friday";
        var source = new Sources(req => req.RequestUri!.Host == "gmail.googleapis.com" ?
            new { messages = Array.Empty<object>() } :
            new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant",
                content = JsonSerializer.Serialize(new { unimplementedAction = false, reply = "You can track that promise here.",
                    promiseTitle = title, promiseQuote = quote }) } } } });
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "mock" }).Build();
        var chat = new AssistantChatService(source, config, db, source, new(db, new EphemeralDataProtectionProvider()));
        var supported = await Ask(chat, quote + ". Can you track it?");
        Assert.Equal(title, supported.SuggestedPromise);
        Assert.Null(supported.AppliedKind);
        var fabricated = await Ask(chat, "Can you find the promise in this conversation?");
        Assert.Null(fabricated.SuggestedPromise);
        Assert.Empty(await WorkOweItems.OpenPromisesAsync(db, default));
    }

    [Fact]
    public async Task Only_owner_sent_gmail_explicitly_replying_to_the_selected_question_is_eligible()
    {
        static object Mail(string id, int time, string text, string label, string parent) => new {
            id, internalDate = time.ToString(), labelIds = new[] { label }, snippet = text,
            payload = new { mimeType = "text/plain", headers = new[] {
                new { name = "Message-ID", value = $"<{id}@example.org>" }, new { name = "In-Reply-To", value = parent } } }
        };
        var sources = new Sources(req => {
            Assert.StartsWith("https://gmail.googleapis.com/gmail/v1/users/me/threads/ab12?", req.RequestUri!.AbsoluteUri);
            return new { messages = new[] {
                Mail("cd34", 100, "Which design?", "INBOX", ""), Mail("22", 102, "I will send the deck.", "SENT", "<cd34@example.org>"),
                Mail("44", 105, "I will send an unrelated report.", "SENT", "<other@example.org>"),
                Mail("66", 106, "I will send someone else's promise.", "INBOX", "<cd34@example.org>")
            }};
        });
        var detail = new WorkOweDetail(ask.Key, ask.Title, ask.Reason, "Avery", null, null, ask.Sources, "open", null, [], null);
        var excerpts = await new WorkBriefSources(sources.CreateClient("test"), new ConfigurationBuilder().Build())
            .SelectedOwnerRepliesAsync(detail, sources, default);
        Assert.Equal("I will send the deck.", Assert.Single(excerpts));
    }

    [Fact]
    public async Task Slack_promise_evidence_excludes_nearby_messages_from_the_owner_and_others()
    {
        const string url = "https://example.slack.com/archives/CTEST/p1795594808509919";
        static object Hit(string who, string time, string text) => new {
            team_id = "TTEST", channel_id = "CTEST", author_user_id = who, message_ts = time, content = text };
        var sources = new Sources(req => req.RequestUri!.AbsolutePath.EndsWith("auth.test") ?
            new { ok = true, user_id = "UTEST", team_id = "TTEST" } :
            new { ok = true, results = new { messages = new[] {
                Hit("UTEST", "1795594808.509919", "I'll send the comments Friday."),
                Hit("UOTHER", "1795594808.509919", "I'll send a file."),
                Hit("UTEST", "1795594808.509920", "I'll send my other document.")
            }}});
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["WORK_SLACK_TEAM_ID"] = "TTEST" }).Build();
        var detail = new WorkOweDetail(ask.Key, ask.Title, ask.Reason, "Avery", null, null, [], "answered",
            new(DateTimeOffset.UtcNow, url), [], null);
        var excerpts = await new WorkBriefSources(sources.CreateClient("test"), config).SelectedOwnerRepliesAsync(detail, sources, default);
        Assert.Equal("I'll send the comments Friday.", Assert.Single(excerpts));
    }

    public void Dispose() => db.Dispose();
}
