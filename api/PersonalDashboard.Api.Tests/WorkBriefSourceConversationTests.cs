using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class WorkBriefSourceConversationTests
{
    private const string Owner = "michael@example.test";
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["WORK_GMAIL_ACCOUNT"] = Owner, ["WORK_SLACK_TEAM_ID"] = "TTEST", ["WORK_SLACK_USER_ID"] = "UOWNER"
    }).Build();

    [Fact]
    public async Task Mail_quotes_only_current_direct_messages_and_possible_outbound_commitments()
    {
        var asked = Mail("1000", "Ana <ana@example.test>", Owner, "Can you review the screen?");
        var answered = Mail("2000", Owner, "ana@example.test", "I sent the screen.", sent: true);
        var reopened = Mail("3000", "Ana <ana@example.test>", Owner, "Please design the error state as well.");
        var full = await ReadMail([asked, answered, reopened]);
        Assert.True(full.Conversation!.OwnerReplied);
        Assert.True(full.Conversation.LatestAfterOwner);
        Assert.Equal("direct", full.Conversation.Audience);
        var current = Assert.Single(full.DirectStatements, s => !s.IsOwner);
        Assert.Equal(("Ana", "Please design the error state as well."), (current.Actor, current.Text));
        var earlier = await ReadMail([asked]);
        Assert.NotEqual(Assert.Single(earlier.DirectStatements).Key, current.Key);
        Assert.Equal(current.Key, Assert.Single((await ReadMail([asked, answered, reopened])).DirectStatements, s => !s.IsOwner).Key);
        Assert.DoesNotContain(current.Key, JsonSerializer.Serialize(full));
        var replied = await ReadMail([asked, answered]);
        Assert.Equal("owner", replied.Conversation!.LatestAuthor);
        Assert.True(Assert.Single(replied.DirectStatements).IsOwner);

        var commitment = await ReadMail([asked, Mail("2000", Owner, "ana@example.test", "I will send the designs tomorrow.", sent: true)]);
        Assert.Contains("send the designs", Assert.Single(commitment.DirectStatements).Text);
    }

    [Fact]
    public async Task Mail_excludes_automatic_alerts_and_ambient_recipients_but_recognises_a_named_recipient()
    {
        var alert = await ReadMail([Mail("1000", "Cloud <monitoring-noreply@example.test>", Owner, "Please investigate this production alarm.")]);
        Assert.True(alert.Conversation!.AutomatedOnly);
        Assert.Empty(alert.DirectStatements);
        var cc = await ReadMail([Mail("1000", "Ana <ana@example.test>", "colleague@example.test", "Can you send some designs?", cc: Owner)]);
        Assert.Equal("copied", cc.Conversation!.Audience);
        Assert.Empty(cc.DirectStatements);
        var group = await ReadMail([Mail("1000", "Ana <ana@example.test>", "team@example.test", "Can you send some designs?")]);
        Assert.Empty(group.DirectStatements);
        var named = await ReadMail([Mail("1000", "Ana <ana@example.test>", Owner + ", ana@example.test", "Michael, could you send the designs?")]);
        Assert.Single(named.DirectStatements);
    }

    [Fact]
    public async Task Slack_scopes_replies_to_the_direct_conversation_or_thread_and_identifies_visible_gaps()
    {
        var later = new { user_id = "UOWNER", ts = "1710000002.000001", text = "Yes, I have sent that." };
        var newAsk = new { user_id = "UANA", ts = "1710000003.000001", text = "Can you send a new design too?" };
        var hits = new[] {
            Hit("DANA", "Can you send me the first design?", after: [later, newAsk]),
            Hit("GTEAM", "Can someone deal with the alarms?", after: []),
            Hit("CCHAN", "<@UOWNER> Can you send the screen?", after: [later], thread: "1710000000.000001"),
            Hit("CALONE", "<@UOWNER> Check the plan.", after: [later]),
            Hit("DBOT", "Please restart the service.", after: [], bot: true)
        };
        var followupNowSearchHit = false;
        using var http = new HttpClient(new Handler(async r => {
            if (r.RequestUri!.AbsolutePath.EndsWith("/auth.test")) return new { ok = true, user_id = "UOWNER", team_id = "TTEST" };
            Assert.EndsWith("/assistant.search.context", r.RequestUri.AbsolutePath);
            var body = await r.Content!.ReadFromJsonAsync<JsonElement>();
            var dm = body.GetProperty("channel_types")[0].GetString() == "im";
            var matches = hits.Where(h => h.channel_id.StartsWith('C') != dm);
            if (dm && followupNowSearchHit)
                matches = matches.Append(Hit("DANA", newAsk.text, []) with {
                    message_ts = newAsk.ts, permalink = "https://example.slack.com/archives/DANA/p1710000003000001"
                });
            return new { ok = true, results = new { messages = matches } };
        }));
        var sources = await new WorkBriefSources(http, Config).SlackAsync("test", DateTimeOffset.UtcNow, [], default);
        Assert.Equal(4, sources.Count);
        var dm = sources.Single(s => s.Link.Url.Contains("DANA"));
        Assert.True(dm.Conversation!.Partial);
        Assert.True(dm.Conversation.LatestAfterOwner);
        var followup = Assert.Single(dm.DirectStatements, s => !s.IsOwner);
        Assert.Equal(("Ana", "Can you send a new design too?"), (followup.Actor, followup.Text));
        var threaded = sources.Single(s => s.Link.Url.Contains("CCHAN"));
        Assert.True(Assert.Single(threaded.DirectStatements).IsOwner);
        var mention = sources.Single(s => s.Link.Url.Contains("CALONE"));
        Assert.False(Assert.Single(mention.DirectStatements).IsOwner);
        Assert.DoesNotContain("Yes, I have sent", mention.Excerpt);
        Assert.Empty(sources.Single(s => s.Link.Url.Contains("GTEAM")).DirectStatements);
        followupNowSearchHit = true;
        var again = (await new WorkBriefSources(http, Config).SlackAsync("test", DateTimeOffset.UtcNow, [], default))
            .Single(s => s.Link.Url.Contains("DANA"));
        Assert.NotEqual(dm.Key, again.Key);
        Assert.Equal(followup.Key, Assert.Single(again.DirectStatements, s => !s.IsOwner).Key);
    }

    [Theory]
    [InlineData("CPLANS")]
    [InlineData("GROOM")]
    public async Task Unthreaded_directed_question_can_be_answered_in_the_room_with_a_new_commitment(string channel)
    {
        var ask = Hit(channel, "Do you want to send your comments <@UOWNER> versus joining?", [
            new { user_id = "UOWNER", ts = "1710000541.000012", text = "Yes will add my comments directly and can join a call if required." },
            new { user_id = "UOTHER", ts = "1710000543.000013", text = "Who ordered the coffee?" }
        ]);
        var item = Assert.Single(await ReadSlack(ask));
        Assert.Equal("owner", item.Conversation!.LatestAuthor);
        var commitment = Assert.Single(item.DirectStatements);
        Assert.True(commitment.IsOwner);
        Assert.Contains("add my comments", commitment.Text);
        var proof = Assert.Single(item.VerifiedSlackReplies);
        Assert.Equal("1710000541.000012", proof.Value.MessageId);
        Assert.Equal($"TTEST:{channel}:", proof.Value.ConversationId);
        Assert.DoesNotContain("coffee", item.Excerpt);
        Assert.DoesNotContain(proof.Value.MessageId, JsonSerializer.Serialize(item));
    }

    [Fact]
    public async Task Nearby_unrelated_replies_and_competing_asks_do_not_clear_a_channel_question()
    {
        var ask = Hit("CPLANS", "Can you approve the launch <@UOWNER>?", [
            new { user_id = "UX", ts = "1710000010.000002", text = "Can you approve the lunch order <@UOWNER>?" },
            new { user_id = "UOWNER", ts = "1710000012.000002", text = "Yes" }
        ]);
        var item = Assert.Single(await ReadSlack(ask));
        Assert.Empty(item.VerifiedSlackReplies);
        Assert.False(Assert.Single(item.DirectStatements).IsOwner);
        Assert.DoesNotContain("lunch", item.Excerpt);
        Assert.DoesNotContain("Yes", item.Excerpt);
    }

    [Fact]
    public async Task Replies_from_other_threads_channels_or_workspaces_do_not_enter_a_channel_question()
    {
        const string answer = "I will send the launch comments.";
        var ask = Hit("CPLANS", "Can you send your launch comments <@UOWNER>?", [
            new { user_id = "UOWNER", ts = "1710000050.000010", text = answer, thread_ts = "1710000000.000001" },
            new { user_id = "UOWNER", ts = "1710000051.000011", text = answer, team_id = "TOTHER" },
            new { user_id = "UOWNER", ts = "1710000052.000012", text = answer, channel_id = "COTHER" }
        ]);
        var item = Assert.Single(await ReadSlack(ask));
        Assert.Empty(item.VerifiedSlackReplies);
        Assert.DoesNotContain(answer, item.Excerpt);
        Assert.False(Assert.Single(item.DirectStatements).IsOwner);
    }

    [Fact]
    public async Task Recent_review_pairs_a_later_answer_with_the_right_question_and_reuses_the_verdict_until_an_edit()
    {
        const string channel = "CPROPOSALS";
        const string deck = "Which typeface should we use for the launch deck <@UOWNER>?";
        const string budget = "When will the travel budget be ready <@UOWNER>?";
        var answer = "Circling back to the deck, the slab serif version is right.";
        int calls = 0;
        using var http = new HttpClient(new Handler(async r => {
            if (r.RequestUri!.AbsolutePath.EndsWith("/auth.test")) return new { ok = true, user_id = "UOWNER", team_id = "TTEST" };
            var body = await r.Content!.ReadFromJsonAsync<JsonElement>();
            if (r.RequestUri.Host == "api.openai.com")
            {
                calls++;
                var input = JsonSerializer.Deserialize<JsonElement>(body.GetProperty("messages")[1].Str("content"));
                Assert.Equal(2, input.GetArrayLength());
                var responses = input.EnumerateArray().ToDictionary(p => p.Str("id"), p => {
                    var matched = p.Str("question") == deck && answer.Contains("slab serif");
                    return new { answered = matched, askQuote = matched ? "typeface" : "", replyQuote = matched ? "slab serif" : "" };
                });
                return new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = JsonSerializer.Serialize(responses) } } } };
            }
            var groupQuestion = new { user_id = "UANA", ts = "1710000010.000002", text = budget };
            var laterAnswer = new { user_id = "UOWNER", ts = "1710259210.000002", text = answer };
            var asks = new[] {
                Hit(channel, deck, [groupQuestion, laterAnswer]),
                Hit(channel, budget, [laterAnswer]) with { message_ts = groupQuestion.ts,
                    permalink = $"https://example.slack.com/archives/{channel}/p1710000010000002" }
            };
            return new { ok = true, results = new { messages = body.GetProperty("channel_types")[0].GetString() == "im" ? [] : asks } };
        }));
        var config = new ConfigurationBuilder().AddConfiguration(Config).AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = "test", ["OPENAI_MODEL"] = "recent-context-test"
        }).Build();
        var sources = new WorkBriefSources(http, config);
        for (var read = 0; read < 2; read++)
        {
            var result = await sources.SlackAsync("test", DateTimeOffset.UtcNow, [], default);
            Assert.Equal(1, calls);
            var resolved = Assert.Single(result, item => item.Excerpt.Contains(deck));
            Assert.Equal("1710259210.000002", Assert.Single(resolved.VerifiedSlackReplies).Value.MessageId);
            Assert.DoesNotContain(resolved.DirectStatements, s => !s.IsOwner);
            var open = Assert.Single(result, item => item.Excerpt.Contains(budget));
            Assert.Empty(open.VerifiedSlackReplies);
            Assert.Equal(budget, Assert.Single(open.DirectStatements).Text);
        }
        answer = "Circling back to the deck, I still need to look at it.";
        var edited = await sources.SlackAsync("test", DateTimeOffset.UtcNow, [], default);
        Assert.All(edited, item => Assert.Empty(item.VerifiedSlackReplies));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Busy_inbox_reserves_direct_threads_without_exceeding_the_detail_cap()
    {
        int lists = 0, details = 0;
        using var http = new HttpClient(new Handler(r => {
            if (r.RequestUri!.AbsolutePath.EndsWith("/threads"))
            {
                Interlocked.Increment(ref lists);
                var ids = Uri.UnescapeDataString(r.RequestUri.Query).Contains("to:me")
                    ? ["abdc", "0"] : Enumerable.Range(0, 20).Select(i => i.ToString("x")).ToArray();
                return Task.FromResult<object>(new { threads = ids.Select(id => new { id }) });
            }
            Interlocked.Increment(ref details);
            return Task.FromResult<object>(new { messages = new[] { Mail("1000", "Ana <ana@example.test>", Owner, "Can you check this design?") } });
        }));
        var records = await new WorkBriefSources(http, Config).GmailAsync("test", DateTimeOffset.UtcNow, [], default);
        Assert.Equal(2, lists);
        Assert.Equal(20, details);
        Assert.Equal(20, records.DistinctBy(e => e.Key).Count());
        Assert.Contains(records, e => e.Link.Url.EndsWith("#all/abdc"));
    }

    private static object Mail(string ts, string from, string to, string text, string? cc = null, bool sent = false) => new {
        id = "message-" + ts, internalDate = ts, labelIds = new[] { sent ? "SENT" : "INBOX" }, snippet = text,
        payload = new { mimeType = "text/plain", headers = new[] { new { name = "From", value = from }, new { name = "To", value = to },
            new { name = "Subject", value = "Design review" }, new { name = "Cc", value = cc ?? "" } } }
    };

    private static async Task<BriefEvidence> ReadMail(object[] messages)
    {
        using var http = new HttpClient(new Handler(r => Task.FromResult<object>(r.RequestUri!.AbsolutePath.EndsWith("/threads")
            ? new { threads = new[] { new { id = "abcd" } } } : new { messages })));
        return Assert.Single(await new WorkBriefSources(http, Config).GmailAsync("test", DateTimeOffset.UtcNow, [], default));
    }

    private sealed record SlackHit(string team_id, string channel_id, string author_user_id, string author_name,
        string content, string message_ts, string thread_ts, string permalink, bool is_author_bot, object context_messages);
    private static SlackHit Hit(string channel, string message, object[] after, string thread = "", bool bot = false) =>
        new("TTEST", channel, "UANA", "Ana", message, "1710000001.000001", thread,
            $"https://example.slack.com/archives/{channel}/p1710000001000001", bot, new { after });

    private static async Task<List<BriefEvidence>> ReadSlack(SlackHit hit)
    {
        using var http = new HttpClient(new Handler(async r => {
            if (r.RequestUri!.AbsolutePath.EndsWith("/auth.test")) return new { ok = true, user_id = "UOWNER", team_id = "TTEST" };
            var search = await r.Content!.ReadFromJsonAsync<JsonElement>();
            var direct = search.GetProperty("channel_types")[0].GetString() == "im";
            return new { ok = true, results = new { messages = direct == !hit.channel_id.StartsWith('C') ? new[] { hit } : [] } };
        }));
        return await new WorkBriefSources(http, Config).SlackAsync("test", DateTimeOffset.UtcNow, [], default);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<object>> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(await respond(req)) };
    }
}
