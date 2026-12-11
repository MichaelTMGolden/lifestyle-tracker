using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

[Collection("Question refresh")]
public sealed class SlackFollowUpRefreshTests
{
    private const string Layout = "<@UOWNER> Which layout should the export team use?";
    private const string Deadline = "<@UOWNER> What date should the export team deliver the handoff?";
    private const string Answer = "Circling back on the export layout: my choice is the landscape version.";
    private const string Status = "We posted the export team attendance figures for the workshop.";
    private const string LayoutTitle = "Choose a layout for the export team";
    private const string DeadlineTitle = "Confirm the export handoff date";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Top_level_callback_days_later_clears_only_the_answered_question_and_is_searchable_in_chat_after_restart(bool interrupted)
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = "mock", ["WORK_SLACK_TEAM_ID"] = "TTEST", ["WORK_SLACK_USER_ID"] = "UOWNER"
        }).Build();
        using var provider = new Provider();
        DailyBriefRefresh Service(AppDbContext db) => new(db, new WorkBriefGenerator(provider, provider, config), config, provider, provider);
        async Task<JsonElement> Chat(AppDbContext db, string section, string query)
        {
            var args = JsonSerializer.SerializeToElement(new { section, query, offset = 0 });
            return JsonSerializer.SerializeToElement(await ChatWorkItems.ReadAsync(db, provider, config, args, default), Json);
        }

        await using (var first = new AppDbContext(dbOptions))
        {
            var discovered = await Service(first).RefreshAsync(false, default);
            Assert.Equal(2, ChatDayOverview.YouOwe(discovered).Count);
            Assert.Empty(discovered.VerifiedSlackFollowUps);
        }
        provider.ReleaseReply();
        if (interrupted)
        {
            provider.FailNextReview = true;
            await using var partial = new AppDbContext(dbOptions);
            var incomplete = await Service(partial).RefreshAsync(false, default);
            Assert.Equal(2, ChatDayOverview.YouOwe(incomplete).Count);
            Assert.Empty(incomplete.VerifiedSlackFollowUps);
        }
        await using (var second = new AppDbContext(dbOptions))
        {
            var refreshed = await Service(second).RefreshAsync(false, default);
            Assert.Equal(DeadlineTitle, Assert.Single(ChatDayOverview.YouOwe(refreshed)).Title);
            var followUp = Assert.Single(refreshed.VerifiedSlackFollowUps);
            Assert.Equal(LayoutTitle, followUp.Question);
            Assert.Equal("Maya", followUp.RequestedBy);
            Assert.True(followUp.RepliedAt > followUp.AskedAt.AddDays(3));
            Assert.Equal(Provider.Link(provider.LayoutAt), followUp.QuestionUrl);
            Assert.Equal(Provider.Link(provider.ReplyAt), followUp.ReplyUrl);
            Assert.Contains(provider.Compared, pair => pair == (Layout, Answer));
            Assert.Contains(provider.Compared, pair => pair == (Deadline, Answer));
            Assert.Contains(provider.Compared, pair => pair == (Deadline, Status));
        }
        await using var reopened = new AppDbContext(dbOptions);
        var history = await Chat(reopened, "answered", "Maya");
        Assert.Equal(1, history.GetProperty("totalMatches").GetInt32());
        var record = Assert.Single(history.GetProperty("items").EnumerateArray()).GetProperty("item");
        Assert.Equal(Provider.Link(provider.ReplyAt), record.Str("replyUrl"));
        Assert.Equal(Provider.Link(provider.LayoutAt), record.Str("questionUrl"));
        Assert.Equal(0, (await Chat(reopened, "owe", "layout")).GetProperty("totalMatches").GetInt32());
        Assert.Equal(1, (await Chat(reopened, "owe", "handoff date")).GetProperty("totalMatches").GetInt32());
    }

    private sealed class Provider : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource, IHostApplicationLifetime
    {
        internal decimal LayoutAt { get; } = DateTimeOffset.UtcNow.AddDays(-20).ToUnixTimeSeconds() + .123456m;
        private decimal DeadlineAt => LayoutAt + 600;
        internal decimal ReplyAt { get; private set; }
        internal bool FailNextReview { get; set; }
        internal List<(string, string)> Compared { get; } = [];
        internal void ReleaseReply() => ReplyAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000m;
        internal static string Link(decimal at) => $"https://example.slack.com/archives/CTEST/p{Ts(at).Replace(".", "")}";
        private static string Ts(decimal at) => at.ToString("0.000000", CultureInfo.InvariantCulture);
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            source == "slack" ? Task.FromResult("mock") : throw new WorkConnectionException(409, "Source unavailable.");
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com")
            {
                var payload = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                var roleInput = payload.GetProperty("messages")[1].Str("content");
                using var input = JsonDocument.Parse(roleInput);
                var name = payload.GetProperty("response_format").GetProperty("json_schema").Str("name");
                var decisions = new Dictionary<string, object>();
                if (name == "older_work_questions")
                    foreach (var candidate in input.RootElement.GetProperty("candidates").EnumerateArray())
                    {
                        var question = candidate.Str("statement");
                        Assert.True(question == Layout || question == Deadline);
                        decisions[candidate.Str("id")] = new { kind = "decision", title = question == Layout ? LayoutTitle : DeadlineTitle,
                            reason = "Maya needs your decision to schedule the handoff.", anchor = question };
                    }
                else
                {
                    Assert.Equal("slack_answer_evidence", name);
                    if (FailNextReview)
                    {
                        FailNextReview = false;
                        return new(HttpStatusCode.ServiceUnavailable);
                    }
                    foreach (var pair in input.RootElement.EnumerateArray())
                    {
                        var question = pair.Str("question");
                        var reply = pair.Str("laterOwnerMessage");
                        Compared.Add((question, reply));
                        Assert.False(pair.GetProperty("adjacent").GetBoolean());
                        Assert.False(pair.GetProperty("inSameThread").GetBoolean());
                        bool relates = question == Layout && reply == Answer;
                        decisions[pair.Str("id")] = new { answered = relates, askQuote = relates ? "Which layout" : "",
                            replyQuote = relates ? "my choice is the landscape version" : "" };
                    }
                }
                return Response(new { choices = new[] { new { finish_reason = "stop",
                    message = new { role = "assistant", content = JsonSerializer.Serialize(decisions) } } } });
            }
            Assert.Equal("slack.com", uri.Host);
            if (uri.AbsolutePath.EndsWith("/auth.test")) return Response(new { ok = true, user_id = "UOWNER", team_id = "TTEST" });
            if (uri.AbsolutePath.EndsWith("/chat.getPermalink"))
            {
                var at = decimal.Parse(QueryHelpers.ParseQuery(uri.Query)["message_ts"].ToString(), CultureInfo.InvariantCulture);
                return Response(new { ok = true, channel = "CTEST", permalink = Link(at) });
            }
            Assert.EndsWith("/assistant.search.context", uri.AbsolutePath);
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var filter = body.Str("query");
            var after = body.GetProperty("after").GetInt64();
            var before = body.TryGetProperty("before", out var ceiling) ? ceiling.GetInt64() : long.MaxValue;
            var hits = new List<object>();
            if (filter.StartsWith("<@"))
                foreach (var (ask, at) in new[] { (Layout, LayoutAt), (Deadline, DeadlineAt) })
                    if (at >= after && at < before) hits.Add(Hit(ask, at, false));
            if (filter.StartsWith("from:") && ReplyAt > 0)
            {
                // Both replies are unthreaded and follow unrelated team messages; neither has the ask immediately before it.
                Assert.DoesNotContain("threads:replies", filter);
                if (ReplyAt >= after && ReplyAt < before) hits.Add(Hit(Answer, ReplyAt, true));
                if (ReplyAt + .000001m >= after && ReplyAt + .000001m < before) hits.Add(Hit(Status, ReplyAt + .000001m, true));
            }
            return Response(new { ok = true, results = new { messages = hits } });
        }

        private static object Hit(string text, decimal at, bool owner) => new { author_user_id = owner ? "UOWNER" : "UMAYA",
            author_name = owner ? "Owner" : "Maya", team_id = "TTEST", channel_id = "CTEST", message_ts = Ts(at), content = text,
            permalink = Link(at), context_messages = new { before = owner
                ? new[] { new { ts = Ts(at - 10), user_id = "USAM", text = "Lunch is ready." } } : [] } };
        private static HttpResponseMessage Response(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
