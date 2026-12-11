using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class SlackQuestionHistoryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_718_000_000);
    private const decimal Asked = 1_713_000_000.123456m;
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["WORK_SLACK_TEAM_ID"] = "TTEST", ["WORK_SLACK_USER_ID"] = "UOWNER"
    }).Build();

    [Fact]
    public async Task Discovery_verifies_later_replies_before_returning_older_questions_and_respects_conversation_boundaries()
    {
        const string question = "Which format should I use for the designs?";
        bool replied = false;
        using var http = Client(body => {
            var query = body.Str("query");
            if (query.StartsWith("with:")) return Results([Hit("DANA", Asked, question)]);
            if (query.StartsWith("<@")) return Results([
                Hit("CONE", Asked, "<@UOWNER> Could you choose the new layout?"),
                Hit("CTWO", Asked, "<@UOWNER> Could you sign off this design?"),
                Hit("CNOISE", Asked, "<@UOWNER> Please review the pull request.")]);
            if (query.Contains("DANA"))
            {
                var before = new[] { new { ts = Ts(Asked), user_id = "UANA", text = question } };
                return Results([Hit("DANA", replied ? Now.ToUnixTimeSeconds() + 4 : Asked + 30,
                    replied ? "Yes, use the larger format." : "FYI the coffee machine is broken.", "UOWNER", context: new { before })]);
            }
            if (query.Contains("CONE")) return Results([
                Hit("CONE", Asked + 30, "Yes", "UOWNER", Asked - 99),
                Hit("COTHER", Asked + 30, "Yes", "UOWNER", Asked),
                Hit("CONE", Asked + 30, "Yes", "UOTHER", Asked),
                Hit("CONE", Asked + 30, "Yes", "UOWNER", Asked, team: "TOTHER"),
                Hit("CONE", Asked - 30, "Earlier", "UOWNER", Asked)]);
            Assert.Contains("CTWO", query);
            return Results([Hit("CTWO", Asked + 30, "Yes", "UOWNER", Asked)]);
        });
        var sources = new WorkBriefSources(http, Config);
        var read = await sources.SlackQuestionsAsync("test", Request(), default);
        Assert.Equal(2, read.Evidence.Count);
        var direct = read.Evidence.Single(e => e.Link.Url.Contains("DANA")).DirectStatements.Single();
        Assert.Equal(Asked, direct.Pointer!.AskedAt);
        Assert.Contains(read.Evidence, e => e.Link.Url.Contains("CONE"));
        Assert.Single(read.AnsweredKeys);
        Assert.DoesNotContain("coffee", read.Cursor);
        Assert.DoesNotContain("layout", read.Cursor);
        replied = true;
        var next = await sources.SlackQuestionsAsync("test", Request(Now.AddSeconds(6), read.Cursor, [new(direct.Key, direct.Pointer)]), default);
        Assert.Contains(direct.Key, next.AnsweredKeys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Busy_owner_search_resumes_then_checks_new_replies_before_releasing_an_old_candidate(bool eventuallyAnswered)
    {
        int searches = 0;
        var bounds = new List<(long From, long To)>();
        using var http = Client(body => {
            if (body.Str("query").StartsWith("with:")) return Results([]);
            if (body.Str("query").StartsWith("<@")) return Results([Hit("CBUSY", Asked, "<@UOWNER> When can you share the draft?")]);
            var before = body.GetProperty("before").GetInt64();
            var after = body.GetProperty("after").GetInt64();
            bounds.Add((after, before));
            if (++searches == 1) return Results(Enumerable.Range(0, 20).Select(i =>
                Hit("CBUSY", Asked + 6000 + i, "An unrelated thread", "UOWNER", Asked - i - 1)), "another-page");
            if (searches == 2 && eventuallyAnswered) return Results([Hit("CBUSY", Asked + 10, "Tomorrow", "UOWNER", Asked)]);
            return Results([]);
        });
        var sources = new WorkBriefSources(http, Config);
        var first = await sources.SlackQuestionsAsync("test", Request(), default);
        Assert.Empty(first.Evidence);
        Assert.Contains(first.Warnings, w => w.Contains("continue"));
        var second = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(1), first.Cursor), default);
        Assert.Empty(second.Evidence);
        Assert.Equal(bounds[0].From, bounds[1].From);
        Assert.True(bounds[1].To < bounds[0].To);
        if (eventuallyAnswered) Assert.Single(second.AnsweredKeys);
        else
        {
            var third = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(2), second.Cursor), default);
            Assert.Single(third.Evidence);
            Assert.Equal(bounds[0].To - 1, bounds[2].From);
        }
    }

    [Fact]
    public async Task Failed_verification_preserves_watches_and_retries_the_same_frozen_discovery_window()
    {
        var ranges = new List<(long From, long To)>();
        bool fail = true;
        using var http = Client(body => {
            if (body.Str("query").StartsWith("with:")) return Results([]);
            if (body.Str("query").StartsWith("<@"))
            {
                ranges.Add((body.GetProperty("after").GetInt64(), body.GetProperty("before").GetInt64()));
                return Results([Hit("CONE", Asked, "<@UOWNER> Can you share the design?")]);
            }
            return fail ? new { ok = false, error = "internal_error" } : Results([]);
        });
        var sources = new WorkBriefSources(http, Config);
        var watch = new QuestionWatch("tracked", new("Slack", "TTEST:CONE:", Ts(Asked - 100), Asked - 100));
        var first = await sources.SlackQuestionsAsync("test", Request(open: [watch]), default);
        Assert.Empty(first.Evidence);
        Assert.Empty(first.AnsweredKeys);
        Assert.Contains(first.Warnings, w => w.Contains("could not be verified"));
        fail = false;
        var second = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(1), first.Cursor, [watch]), default);
        Assert.Single(second.Evidence);
        Assert.Equal(ranges[0], ranges[1]);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("?thread_ts=1712999999.000001&cid=CONE", true)]
    [InlineData("?thread_ts=1912999999.000001", false)]
    public async Task Durable_source_uses_the_canonical_message_and_thread_from_the_permalink_endpoint(string query, bool valid)
    {
        var pointer = new QuestionPointer("Slack", "TTEST:CONE:", Ts(Asked), Asked);
        var endpoint = $"https://example.slack.com/archives/CONE/p{Ts(Asked).Replace(".", "")}{query}";
        using var http = new HttpClient(new Handler(req => {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.EndsWith("/chat.getPermalink", req.RequestUri!.AbsolutePath);
            Assert.Contains("message_ts=1713000000.123456", req.RequestUri.Query);
            return Task.FromResult<object>(new { ok = true, channel = "CONE", permalink = endpoint });
        }));
        var sources = new WorkBriefSources(http, Config);
        if (!valid)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => sources.SlackQuestionBookmarkAsync("token", pointer, default));
            return;
        }
        var (bookmark, link) = await sources.SlackQuestionBookmarkAsync("token", pointer, default);
        Assert.Equal("Slack message", link.Label);
        Assert.Equal(endpoint, link.Url);
        Assert.Equal(Asked, bookmark.AskedAt);
        Assert.Equal(query.Length == 0 ? "TTEST:CONE:" : "TTEST:CONE:1712999999.000001", bookmark.ConversationId);
    }

    private static QuestionHistoryRequest Request(DateTimeOffset? now = null, string? cursor = null, QuestionWatch[]? open = null)
    {
        var time = now ?? Now;
        return new(time, time.AddDays(-90), cursor, open ?? []);
    }
    private static string Ts(decimal value) => value.ToString("0.000000", CultureInfo.InvariantCulture);
    private static object Hit(string channel, decimal time, string text, string author = "UANA", decimal parent = 0,
        string team = "TTEST", object? context = null) => new {
        channel_id = channel, team_id = team, author_user_id = author, author_name = author == "UANA" ? "Ana" : author,
        content = text, message_ts = Ts(time), thread_ts = parent > 0 ? Ts(parent) : "",
        permalink = $"https://example.slack.com/archives/{channel}/p{Ts(time).Replace(".", "")}",
        context_messages = context ?? new { }
    };
    private static object Results(IEnumerable<object> hits, string page = "") =>
        new { ok = true, results = new { messages = hits }, response_metadata = new { next_cursor = page } };
    private static HttpClient Client(Func<JsonElement, object> search) => new(new Handler(async req => {
        if (req.RequestUri!.AbsolutePath.EndsWith("/auth.test")) return new { ok = true, team_id = "TTEST", user_id = "UOWNER" };
        Assert.EndsWith("/assistant.search.context", req.RequestUri.AbsolutePath);
        var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
        return search(body);
    }));
    private sealed class Handler(Func<HttpRequestMessage, Task<object>> request) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(await request(req)) };
    }
}
