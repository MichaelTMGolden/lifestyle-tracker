using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkQuestionClassifierTests
{
    private const string Question = "Which design would you choose?";
    private static readonly DateOnly Day = new(2026, 12, 11);
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "test" }).Build();

    private static BriefEvidence Source(int index, string text = Question)
    {
        var link = new BriefSource("Gmail", $"https://mail.google.com/mail/u/0/#all/{index:x}");
        var pointer = new QuestionPointer("Gmail", $"thread{index}", $"message{index}", 1787400000000);
        return BriefEvidence.Create("Gmail", $"source{index}", $"{text}\nSubsequent human context", link) with {
            DirectStatements = [new("Maya", text, false, $"ask{index}") { Pointer = pointer }],
            Conversation = new("direct", "other", false, false, false, true)
        };
    }

    [Fact]
    public async Task Rechecks_only_unverified_rows_and_preserves_input_order_and_sources()
    {
        int calls = 0;
        using var handler = new Model((keys, decisions) => {
            calls++;
            if (calls == 1) decisions["q1"] = new { kind = "reply", title = "Reply about the design", reason = Question, anchor = Question };
            else Assert.Equal(new[] { "q1" }, keys);
        });
        using var client = new HttpClient(handler);
        var sources = new[] { Source(31), Source(32) };
        var items = await WorkQuestionClassifier.ClassifyAsync(client, Config, sources, [], Day, default);
        Assert.Equal(2, calls);
        Assert.Equal(new[] { "ask31", "ask32" }, items.Select(i => i.Key));
        Assert.Equal(sources.Select(s => s.Link), items.Select(i => Assert.Single(i.Sources)));
    }

    [Fact]
    public async Task More_than_ten_candidates_have_individual_required_decisions_and_no_model_supplied_source()
    {
        var evidence = Enumerable.Range(1, 13).Select(i => Source(i)).ToArray();
        using var handler = new Model((keys, decisions) => {
            Assert.Equal(13, keys.Length);
            decisions["q3"] = new { kind = "skip", title = "", reason = "", anchor = "" };
        });
        using var client = new HttpClient(handler);
        var items = await WorkQuestionClassifier.ClassifyAsync(client, Config, evidence, [], Day, default);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(12, items.Count);
        Assert.DoesNotContain(items, i => i.Key == "ask3");
        var last = Assert.Single(items, i => i.Key == "ask13");
        Assert.Equal("Maya", last.RequestedBy);
        Assert.True(last.IsTrackedQuestion);
        Assert.Equal(evidence[^1].Link, Assert.Single(last.Sources));
        Assert.Equal(evidence[^1].DirectStatements[0].Pointer!.AskedOn, last.AskedAt);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("invented")]
    [InlineData("copied")]
    public async Task Incomplete_or_uncited_classification_retries_the_batch(string mode)
    {
        using var handler = new Model((_, rows) => {
            if (mode == "missing") rows.Remove("q2");
            else if (mode == "unknown") rows["q99"] = rows["q2"];
            else if (mode == "copied") rows["q2"] = new { kind = "reply", title = "Reply about the design", reason = Question, anchor = Question };
            else rows["q2"] = new { kind = "reply", title = "Reply about the design", reason = "Maya asked.", anchor = "Fabricated anchor!" };
        });
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<WorkBriefException>(() => WorkQuestionClassifier.ClassifyAsync(client, Config,
            [Source(1), Source(2)], [], Day, default));
    }

    [Fact]
    public async Task Alerts_and_code_reviews_are_held_back_even_if_the_model_wants_a_reply()
    {
        const string review = "Could you review the PR for deployment?";
        using var handler = new Model((_, rows) => rows["q1"] = new { kind = "reply", title = "Reply to Maya", reason = "Maya asked.", anchor = review });
        using var client = new HttpClient(handler);
        Assert.Empty(await WorkQuestionClassifier.ClassifyAsync(client, Config, [Source(1, review)], [], Day, default));
        Assert.Empty(await WorkQuestionClassifier.ClassifyAsync(client, Config, [Source(2)],
            [new("once", "item", "ask2", "Already handled.")], Day, default));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class Model(Action<string[], Dictionary<string, object>> change) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            var payload = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
            var schema = payload["response_format"]!["json_schema"]!["schema"]!;
            var ids = schema["required"]!.AsArray().Select(s => s!.GetValue<string>()).ToArray();
            Assert.Equal(ids.Length, schema["properties"]!.AsObject().Count);
            Assert.InRange(payload["max_completion_tokens"]!.GetValue<int>(), 2000 + ids.Length * 200, 20000);
            var user = payload["messages"]![1]!["content"]!.GetValue<string>();
            Assert.DoesNotContain("https://mail.google.com", user);
            Assert.DoesNotContain("thread1", user);
            Assert.False(payload["store"]!.GetValue<bool>());
            var decisions = ids.ToDictionary(id => id, _ => (object)new {
                kind = "decision", title = "Choose a design for Maya", reason = "Maya is waiting for your decision.", anchor = Question
            });
            change(ids, decisions);
            return new(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new {
                choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = JsonSerializer.Serialize(decisions) } } }
            }) };
        }
    }
}
