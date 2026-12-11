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
            if (body.Str("query").Contains(" in:") && !body.Str("query").StartsWith("from:")) return Results([]);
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

    [Fact]
    public async Task Ordinary_channel_response_can_answer_the_choice_and_separately_supply_a_recent_promise()
    {
        const string question = "Do you want to send your comments <@UOWNER> versus joining?";
        const string response = "Yes will add my comments directly and please add me to a call tomorrow if required.";
        var ask = Now.AddDays(-1).ToUnixTimeSeconds() + .123456m;
        var watch = new QuestionWatch("channel-ask", new("Slack", "TTEST:CWORK:", Ts(ask), ask), "Choose whether to send comments or join the call");
        using var http = Client(body => {
            var query = body.Str("query");
            if (!query.StartsWith("from:")) return Results([]);
            Assert.DoesNotContain("threads:replies", query);
            var before = new[] { new { ts = Ts(ask), user_id = "UANA", text = question } };
            return Results([Hit("CWORK", ask + 6, response, "UOWNER", context: new { before })]);
        });
        var result = await new WorkBriefSources(http, Config).SlackQuestionsAsync("test", Request(open: [watch]), default);
        Assert.Equal(watch.Key, Assert.Single(result.AnsweredKeys));
        Assert.Equal(ask + 6, result.ReplyPointers[watch.Key].AskedAt);
        var commitment = Assert.Single(result.FollowUpCommitments);
        Assert.True(Assert.Single(commitment.DirectStatements).IsOwner);
        Assert.Contains(Ts(ask + 6).Replace(".", ""), commitment.Link.Url);
        Assert.DoesNotContain("comments", result.Cursor);
    }

    [Fact]
    public async Task Reviews_later_unthreaded_answers_in_pages_and_revisits_legacy_threads_only_checkpoints()
    {
        const string topic = "Choose a layout for the discharge form";
        const string original = "<@UOWNER> Which layout should the discharge form use?";
        const string relevant = "Circling back on the discharge form, landscape is the one to use.";
        var watch = new QuestionWatch("old-ask", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked), topic);
        var legacy = JsonSerializer.Serialize(new { Account = "TTEST:UOWNER", Lower = (long)Asked,
            Upper = Now.AddDays(-7).ToUnixTimeSeconds(), Dms = new { Before = 0, Done = true }, Mentions = new { Before = 0, Done = true },
            Checks = new Dictionary<string, object> { [watch.Key] = new { After = (long)Asked + 600_000, Through = 0L,
                Position = (string?)null, Touched = Now.ToUnixTimeSeconds(), Answered = false } } });
        var bounds = new List<(long From, long To)>();
        var pages = new List<int>();
        using var http = Client(body => {
            if (body.Str("query").StartsWith("<@") && body.Str("query").Contains(" in:")) return Results([Hit("CWORK", Asked, original)]);
            if (!body.Str("query").StartsWith("from:")) return Results([]);
            Assert.DoesNotContain("threads:replies", body.Str("query"));
            bounds.Add((body.GetProperty("after").GetInt64(), body.GetProperty("before").GetInt64()));
            return Results(Enumerable.Range(0, 10).Select(i => Hit("CWORK", Asked + 3 * 86400 + i,
                i == 0 ? relevant : $"I updated the meal plan number {i}.", "UOWNER",
                context: new { before = new[] { new { ts = Ts(Asked + 2 * 86400), text = "Lunch is ready.", user_id = "UANA" } } })));
        }, pairs => {
            pages.Add(pairs.GetArrayLength());
            return pairs.EnumerateArray().ToDictionary(p => p.Str("id"), p => {
                var match = p.Str("laterOwnerMessage") == relevant;
                Assert.Equal(original, p.Str("question"));
                return new { answered = match, askQuote = match ? "discharge form" : "", replyQuote = match ? "landscape is the one to use" : "" };
            });
        });
        var sources = new WorkBriefSources(http, ReviewConfig);
        var first = await sources.SlackQuestionsAsync("test", Request(cursor: legacy, open: [watch]), default);
        Assert.Empty(first.AnsweredKeys);
        Assert.DoesNotContain("discharge", first.Cursor);
        var second = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(1), first.Cursor, [watch]), default);
        Assert.Equal(watch.Key, Assert.Single(second.AnsweredKeys));
        Assert.Equal(Asked + 3 * 86400, second.ReplyPointers[watch.Key].AskedAt);
        Assert.Empty(second.FollowUpCommitments);
        Assert.Equal([8, 2], pages);
        Assert.Equal((long)Asked - 1, bounds[0].From);
        Assert.Equal(bounds[0], bounds[1]);
    }

    [Fact]
    public async Task Different_questions_in_one_thread_do_not_close_on_the_same_generic_reply()
    {
        var question1 = new QuestionWatch("first", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked), "Can you post the report?");
        var question2 = new QuestionWatch("second", new("Slack", $"TTEST:CWORK:{Ts(Asked)}", Ts(Asked + 10), Asked + 10), "Can you share the new release?");
        using var http = Client(body => {
            if (!body.Str("query").StartsWith("from:")) return Results([]);
            var before = new[] { new { ts = Ts(Asked + 10), user_id = "UANA", text = question2.Topic, thread_ts = Ts(Asked) } };
            return Results([Hit("CWORK", Asked + 11, "Yes", "UOWNER", Asked, context: new { before })]);
        });
        var result = await new WorkBriefSources(http, Config).SlackQuestionsAsync("test",
            Request(open: [question1, question2]), default);
        Assert.Equal(question2.Key, Assert.Single(result.AnsweredKeys));
    }

    [Fact]
    public async Task Model_failure_preserves_a_witnessed_answer_and_retries_the_unverified_one()
    {
        const string firstAsk = "Can you send your comments directly?";
        const string secondAsk = "<@UOWNER> Which layout should we use for the export?";
        const string later = "Circling back on the export layout, use landscape.";
        var direct = new QuestionWatch("direct", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked), firstAsk);
        var delayed = new QuestionWatch("delayed", new("Slack", "TTEST:CWORK:", Ts(Asked + 10), Asked + 10), secondAsk);
        var before = new[] { new { ts = Ts(Asked), user_id = "UANA", text = firstAsk } };
        bool fail = true;
        using var http = Client(body => {
            if (body.Str("query").StartsWith("<@") && body.Str("query").Contains(" in:")) return Results([Hit("CWORK", Asked + 10, secondAsk)]);
            if (!body.Str("query").StartsWith("from:")) return Results([]);
            return Results([Hit("CWORK", Asked + 1, "Yes", "UOWNER", context: new { before }), Hit("CWORK", Asked + 86400, later, "UOWNER")]);
        }, pairs => fail ? new { unknown = true } : pairs.EnumerateArray().ToDictionary(p => p.Str("id"), p => {
            var match = p.Str("question") == secondAsk;
            return new { answered = match, askQuote = match ? "export" : "", replyQuote = match ? "export layout" : "" };
        }));
        var sources = new WorkBriefSources(http, ReviewConfig);
        var first = await sources.SlackQuestionsAsync("test", Request(open: [direct, delayed]), default);
        Assert.Equal(direct.Key, Assert.Single(first.AnsweredKeys));
        Assert.Contains(first.Warnings, w => w.Contains("retry"));
        fail = false;
        var second = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(1), first.Cursor, [delayed]), default);
        Assert.Equal(delayed.Key, Assert.Single(second.AnsweredKeys));
        Assert.Equal(Asked + 86400, second.ReplyPointers[delayed.Key].AskedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rechecks_legacy_question_at_exact_source_before_paging_a_busy_room(bool correctRequester)
    {
        const string question = "Do you want to send your comments <@UOWNER> versus joining?";
        const string reply = "Yes will add my comments directly and please add me to a call tomorrow if required.";
        var watch = new QuestionWatch("legacy-ask", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked),
            "Choose whether to join the meeting", correctRequester ? "Ana" : "Another person");
        var cursor = JsonSerializer.Serialize(new { Account = "TTEST:UOWNER", Lower = (long)Asked,
            Upper = (long)Asked + 10, Dms = new { Before = 0, Done = true }, Mentions = new { Before = 0, Done = true } });
        int exactReads = 0, ownerPages = 0;
        var after = new[] { new { ts = Ts(Asked + 10), text = reply, user_id = "UOWNER" } };
        using var http = Client(body => {
            var query = body.Str("query");
            if (query.StartsWith("<@") && query.Contains("in:<#CWORK>"))
            {
                exactReads++;
                Assert.Equal((long)Asked - 1, body.GetProperty("after").GetInt64());
                Assert.Equal((long)Asked + 1, body.GetProperty("before").GetInt64());
                return Results([Hit("CWORK", Asked, question, context: new { after }, team: "TOTHER"),
                    Hit("COTHER", Asked, question, context: new { after }), Hit("CWORK", Asked + .01m, question, context: new { after }),
                    Hit("CWORK", Asked, question, context: new { after })]);
            }
            if (!query.StartsWith("from:")) return Results([]);
            ownerPages++;
            return Results(Enumerable.Range(0, 20).Select(i => Hit("CWORK", Asked + 7 * 86400 + i, "FYI lunch is ready.", "UOWNER")), "older");
        });
        var result = await new WorkBriefSources(http, Config).SlackQuestionsAsync("test", Request(cursor: cursor, open: [watch]), default);
        Assert.Equal(1, exactReads);
        Assert.Equal(correctRequester ? 0 : 1, ownerPages);
        if (correctRequester) Assert.Equal(Asked + 10, result.ReplyPointers[watch.Key].AskedAt);
        else Assert.Empty(result.ReplyPointers);
        Assert.DoesNotContain("comments", result.Cursor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_source_does_not_authorize_a_summary_match_or_block_a_later_confirmed_reply(bool restoreSource)
    {
        const string question = "<@UOWNER> Do you want to send your comments directly or join the call?";
        const string callback = "Circling back on my comments for the call, I'll add them directly.";
        const string immediate = "Yes will add my comments directly.";
        var watch = new QuestionWatch("saved", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked),
            "This is a generated paraphrase, never quote it", "Ana");
        bool second = false;
        int reviews = 0;
        var old = Asked + 5 * 86400;
        var recent = Now.AddHours(18).ToUnixTimeSeconds();
        using var http = Client(body => {
            var query = body.Str("query");
            if (query.StartsWith("<@") && query.Contains(" in:"))
                return second && restoreSource ? Results([Hit("CWORK", Asked, question)]) : Results([]);
            if (!query.StartsWith("from:")) return Results([]);
            var lower = body.GetProperty("after").GetInt64();
            var upper = body.GetProperty("before").GetInt64();
            if (old >= lower && old < upper) return Results([Hit("CWORK", old, callback, "UOWNER")]);
            var before = new[] { new { ts = Ts(Asked), text = question, user_id = "UANA" } };
            return second && recent >= lower && recent < upper
                ? Results([Hit("CWORK", recent, immediate, "UOWNER", context: new { before })]) : Results([]);
        }, pairs => {
            reviews++;
            var pair = Assert.Single(pairs.EnumerateArray());
            Assert.Equal(question, pair.Str("question"));
            Assert.Equal(callback, pair.Str("laterOwnerMessage"));
            return new { p1 = new { answered = true, askQuote = "send your comments", replyQuote = "I'll add them directly" } };
        });
        var sources = new WorkBriefSources(http, ReviewConfig);
        var first = await sources.SlackQuestionsAsync("test", Request(open: [watch]), default);
        Assert.Empty(first.AnsweredKeys);
        Assert.Equal(0, reviews);
        second = true;
        var next = await sources.SlackQuestionsAsync("test", Request(Now.AddDays(1), first.Cursor, [watch]), default);
        Assert.Equal(restoreSource ? old : recent, next.ReplyPointers[watch.Key].AskedAt);
        Assert.Equal(restoreSource ? 1 : 0, reviews);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task One_direct_reply_cannot_also_close_an_older_request_from_another_person(
        bool directWatch, bool witnessedOtherQuestion, bool reservedInEarlierRefresh)
    {
        const string olderAsk = "<@UOWNER> Could you send comments on the archive draft?";
        const string newerAsk = "Do you want to send your comments <@UOWNER> versus joining?";
        const string answer = "Yes will add my comments directly and please add me to a call tomorrow if required.";
        var newerAt = Asked + 3 * 86400;
        var responseAt = newerAt + 5;
        var older = new QuestionWatch("older", new("Slack", "TTEST:CWORK:", Ts(Asked), Asked), RequestedBy: "Ana");
        var newer = new QuestionWatch("newer", new("Slack", "TTEST:CWORK:", Ts(newerAt), newerAt), RequestedBy: "UNEW");
        var newerMessage = new { ts = Ts(newerAt), text = newerAsk, user_id = "UNEW" };
        var ownerMessage = new { ts = Ts(responseAt), text = answer, user_id = "UOWNER" };
        var legacy = JsonSerializer.Serialize(new { Version = 2, Account = "TTEST:UOWNER", Lower = (long)Asked,
            Upper = Now.AddDays(-7).ToUnixTimeSeconds(), Dms = new { Before = 0, Done = true }, Mentions = new { Before = 0, Done = true },
            Checks = new Dictionary<string, object> { [older.Key] = new { After = 0, Through = 0, Position = (string?)null,
                Touched = Now.ToUnixTimeSeconds(), Reply = new QuestionPointer("Slack", "TTEST:CWORK:", Ts(responseAt), responseAt) } } });
        using var http = Client(body => {
            var query = body.Str("query");
            if (query.StartsWith("<@") && query.Contains(" in:"))
                return body.GetProperty("after").GetInt64() == (long)Asked - 1
                    ? Results([Hit("CWORK", Asked, olderAsk)])
                    : Results([Hit("CWORK", newerAt, newerAsk, "UNEW", context: new { after = new[] { ownerMessage } })]);
            if (query.StartsWith("from:")) return Results([Hit("CWORK", responseAt, answer, "UOWNER", context:
                witnessedOtherQuestion ? new { before = new[] { newerMessage } } : null)]);
            return Results([]);
        }, _ => throw new Exception("A reply tied to another person must never be offered to the model for this question."));
        var path = $"/archives/CWORK/p{Ts(responseAt).Replace(".", "")}";
        var tracking = Request(cursor: legacy, open: directWatch ? [older, newer] : [older]) with {
            ReservedReplies = reservedInEarlierRefresh ? new() { [path] = newer.Key } : []
        };
        var result = await new WorkBriefSources(http, ReviewConfig).SlackQuestionsAsync("test", tracking, default);
        Assert.DoesNotContain(older.Key, result.AnsweredKeys);
        if (directWatch) Assert.Equal(responseAt, result.ReplyPointers[newer.Key].AskedAt);
        else Assert.Empty(result.ReplyPointers);
    }

    private static readonly IConfiguration ReviewConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["WORK_SLACK_TEAM_ID"] = "TTEST", ["WORK_SLACK_USER_ID"] = "UOWNER", ["OPENAI_API_KEY"] = "test"
    }).Build();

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
    private static HttpClient Client(Func<JsonElement, object> search, Func<JsonElement, object>? review = null) => new(new Handler(async req => {
        if (req.RequestUri!.Host == "api.openai.com")
        {
            Assert.NotNull(review);
            var payload = await req.Content!.ReadFromJsonAsync<JsonElement>();
            using var pairs = JsonDocument.Parse(payload.Array("messages").Last().Str("content"));
            return new { choices = new[] { new { finish_reason = "stop", message = new {
                role = "assistant", content = JsonSerializer.Serialize(review(pairs.RootElement))
            } } } };
        }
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
