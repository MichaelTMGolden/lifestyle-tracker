using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.PersonalInbox;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class PersonalInboxChatTests : IDisposable
{
    readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    readonly GmailFixture gmail = new();
    readonly ClientClock clock = new(0) { UtcNow = new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc) };
    readonly ChatActions actions;
    readonly AssistantChatService chat;

    public PersonalInboxChatTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["PERSONAL_GOOGLE_ACCOUNT"] = "owner@example.test", ["WORK_GMAIL_ACCOUNT"] = "work@example.test"
        }).Build();
        actions = new(db, new EphemeralDataProtectionProvider(), config, new GmailInbox(gmail, gmail, config));
        chat = new(gmail, config, db, gmail, actions);
    }

    Task<ChatReply> Ask(string text) => chat.ReplyAsync(new([new("user", text)], Guid.NewGuid()), clock, default);

    [Theory]
    [InlineData("Can you clean up my personal email", "cleanup", 30)]
    [InlineData("Clean up my inbox.", "cleanup", 30)]
    [InlineData("Archive promotional emails older than 60 days.", "cleanup", 60)]
    [InlineData("Please archive promotions older than 30 days", "cleanup", 30)]
    [InlineData("Find subscriptions I should unsubscribe from.", "subscriptions", 90)]
    [InlineData("Show me important emails I’ve missed.", "important", 30)]
    [InlineData("What important emails did I miss?", "important", 30)]
    public void Explicit_inbox_commands_resolve_without_a_model(string text, string kind, int days) =>
        Assert.Equal(new InboxRequest(kind, days), InboxRequest.Parse(text));

    [Theory]
    [InlineData("Clean up my work Gmail")]
    [InlineData("Never clean up my personal email")]
    [InlineData("What happens if I say clean up my personal email?")]
    [InlineData("Add clean up my inbox to my to-do list")]
    [InlineData("Archive everything")]
    [InlineData("Clean up my inbox and delete the rest")]
    [InlineData("Archive promotions except the gym")]
    public void Unrelated_or_qualified_text_does_not_initiate_a_mailbox_read(string text) =>
        Assert.Null(InboxRequest.Parse(text));

    [Fact]
    public async Task Missing_grant_gives_a_direct_connection_prompt_and_no_archive_action()
    {
        gmail.Connected = false;
        var reply = await Ask("Can you clean up my personal email?");
        Assert.True(reply.PersonalInbox?.Connect);
        Assert.Null(reply.Action);
        Assert.Equal(0, gmail.Requests);
    }

    [Fact]
    public async Task Only_confirmed_rows_are_archived_even_on_repeat_and_private_headers_stay_out_of_chat_and_storage()
    {
        var review = await Ask("Clean up my personal email");
        var action = Assert.IsType<ChatActionPreview>(review.Action);
        Assert.Equal("personal_gmail_archive", action.Kind);
        Assert.False(ChatActions.Supports(action.Kind));
        Assert.Equal(2, review.PersonalInbox!.Rows.Count);
        Assert.Contains("Summer special", review.PersonalInbox.Rows[0].Title);
        Assert.DoesNotContain("Summer special", review.Reply);
        Assert.DoesNotContain("Summer special", JsonSerializer.Serialize(action));
        Assert.Empty(gmail.Posts);
        foreach (var selection in new int[]?[] { null, [], [-1], [0, 0], [2] })
            Assert.Equal(400, (await Assert.ThrowsAsync<ChatException>(() =>
                actions.ConfirmAsync(action.Token, clock, default, selection))).StatusCode);
        Assert.Empty(gmail.Posts);
        for (int i = 0; i < 2; i++)
        {
            var result = await actions.ConfirmAsync(action.Token, clock, default, [1]);
            Assert.Contains("Archived 1 of 1", JsonSerializer.Serialize(((IValueHttpResult)result).Value));
        }
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() =>
            actions.ConfirmAsync(action.Token, clock, default, [0]))).StatusCode);
        Assert.Equal(["bb"], gmail.Posts);
        Assert.DoesNotContain("Summer special", Assert.Single(db.AppSecrets).Value);
        Assert.Empty(db.AgentLogEvents);
    }

    [Fact]
    public async Task Expired_preview_and_changed_important_label_cannot_modify_mail()
    {
        var preview = (await Ask("Clean up my inbox")).Action!;
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(preview.Token,
            clock with { UtcNow = clock.UtcNow.AddMinutes(16) }, default, [0]))).StatusCode);
        gmail.Protected = true;
        var result = await actions.ConfirmAsync(preview.Token, clock, default, [0, 1]);
        Assert.Contains("Skipped 2", JsonSerializer.Serialize(((IValueHttpResult)result).Value));
        Assert.Empty(gmail.Posts);
    }

    [Fact]
    public async Task Read_only_reviews_have_no_confirmation_or_write_path()
    {
        gmail.Protected = true;
        var important = await Ask("Show me important emails I’ve missed");
        var subscriptions = await Ask("Find subscriptions I should unsubscribe from");
        Assert.Null(important.Action);
        Assert.Null(subscriptions.Action);
        Assert.Equal(2, important.PersonalInbox!.Rows.Count);
        Assert.Contains("2 messages", Assert.Single(subscriptions.PersonalInbox!.Rows).Subtitle);
        Assert.Empty(gmail.Posts);
    }

    public void Dispose() => db.Dispose();

    sealed class GmailFixture : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        public bool Connected = true;
        public bool Protected;
        public int Requests;
        public readonly List<string> Posts = [];

        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct)
        {
            Assert.Equal("personal-gmail", source);
            if (!Connected) throw new WorkConnectionException(409, "Connect Gmail");
            return Task.FromResult("mock-personal");
        }

        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            Assert.Equal("gmail.googleapis.com", req.RequestUri!.Host);
            Assert.Equal("mock-personal", req.Headers.Authorization!.Parameter);
            var path = req.RequestUri.AbsolutePath;
            static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
            if (path.EndsWith("/profile")) return Reply(new { emailAddress = "owner@example.test" });
            if (path.EndsWith("/messages")) return Reply(new { messages = new[] { new { id = "aa" }, new { id = "bb" } } });
            if (req.Method == HttpMethod.Post)
            {
                Assert.EndsWith("/modify", path);
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal("INBOX", Assert.Single(Assert.Single(body.EnumerateObject()).Value.EnumerateArray()).GetString());
                Assert.Equal("removeLabelIds", body.EnumerateObject().Single().Name);
                var target = path.Split('/')[^2];
                Posts.Add(target);
                return Reply(new { id = target, labelIds = new[] { "CATEGORY_PROMOTIONS" } });
            }
            var id = path.Split('/')[^1];
            var date = new DateTimeOffset(2026, Protected ? 12 : 10, 4, 10, 0, 0, TimeSpan.Zero);
            return Reply(new {
                id, threadId = id, internalDate = date.ToUnixTimeMilliseconds().ToString(), historyId = "111",
                labelIds = Protected ? new[] { "INBOX", "IMPORTANT", "UNREAD", "CATEGORY_PROMOTIONS" } : ["INBOX", "CATEGORY_PROMOTIONS"],
                payload = new { headers = new[] {
                    new { name = "From", value = "Offers <offers@example.test>" },
                    new { name = "Subject", value = "Summer special " + id },
                    new { name = "List-Unsubscribe", value = "<mailto:leave@example.test>" }
                } }
            });
        }
    }
}
