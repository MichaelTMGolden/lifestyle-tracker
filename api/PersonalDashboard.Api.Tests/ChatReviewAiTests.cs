using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatReviewAiTests
{
    private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "mock-secret", ["OPENAI_MODEL"] = "test-model" }).Build();
    private static readonly Guid Group = Guid.NewGuid();
    private static AuditItem Turn(int minute, string text = "Can I set a reminder?", string outcome = "unsupported") =>
        new($"private-row-{minute}", DateTimeOffset.UnixEpoch.AddMinutes(minute), text, "This action is unavailable.",
            outcome, "chat", Group, null, null, null);

    private static object Finding(string[] evidence, string title = "Add reminder times to tasks",
        string example = "The owner asked for a timed reminder.", string category = "Missing feature") =>
        new { title, category, evidence, example, issue = "A task can be added but its alert time cannot be set.",
            suggestion = "Offer an optional reminder time when adding a task." };

    private sealed class Model(params object[] findings) : HttpMessageHandler, IHttpClientFactory
    {
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        internal string? Raw { get; init; }
        internal int Calls { get; private set; }
        internal JsonElement Payload { get; private set; }
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("WorkBriefHttp", name);
            return new(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.openai.com/v1/chat/completions", req.RequestUri!.AbsoluteUri);
            Assert.Equal("mock-secret", req.Headers.Authorization?.Parameter);
            Payload = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var message = new { role = "assistant", content = Raw ?? JsonSerializer.Serialize(new { findings }) };
            return new(Status) { Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "stop", message } } }) };
        }
    }

    [Fact]
    public async Task Sends_masked_chronological_excerpts_to_configured_model_once_and_validates_evidence()
    {
        using var provider = new Model(Finding(["t1", "t1", "t2", "t3"]));
        var first = Turn(1, outcome: "failed");
        var third = Turn(3, "Ask Sarah Jones at info@example.test about BAE-123 and @sara. Follow up with Alex.") with
        {
            ConversationId = Guid.NewGuid(), Confirmation = "failed",
            Reply = "Visit https://test.example/path and call +353 123 456 789 with sk-private-token-1234"
        };
        var findings = await ChatReviewAi.AnalyzeAsync(provider, Config, [third, third, Turn(2), first], default);
        Assert.Equal(2, Assert.Single(findings).Requests);
        Assert.Equal(1, provider.Calls);
        var payload = provider.Payload;
        Assert.Equal("test-model", payload.GetProperty("model").GetString());
        Assert.False(payload.GetProperty("store").GetBoolean());
        Assert.False(payload.TryGetProperty("tools", out _));
        Assert.True(payload.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        var data = payload.GetProperty("messages")[1].GetProperty("content").GetString()!;
        foreach (var secret in new[] { "private-row", Group.ToString(), "Sarah", "Jones", "info@", "example.test",
            "BAE-123", "@sara", "Alex", "https:", "test.example", "353", "sk-private", "1970" })
            Assert.DoesNotContain(secret, data);
        using var turns = JsonDocument.Parse(data);
        var rows = turns.RootElement;
        Assert.Equal(3, rows.GetArrayLength());
        Assert.Equal("failed", rows[0].GetProperty("outcome").GetString());
        Assert.Equal("failed", rows[2].GetProperty("confirmation").GetString());
        Assert.Equal([1, 1, 2], rows.EnumerateArray().Select(t => t.GetProperty("chat").GetInt32()));
    }

    [Fact]
    public async Task Bounds_input_excerpts_and_returns_three_distinct_findings_in_priority_order()
    {
        using var provider = new Model(Finding(["t1"]), Finding(["t1"]), Finding(["t3"], "Second"),
            Finding(["t7"], "Third"), Finding(["t8"], "Fourth"));
        var items = Enumerable.Range(1, 155).Reverse().Select(i => Turn(i, "question" + new string('.', 3900))).ToList();
        var findings = await ChatReviewAi.AnalyzeAsync(provider, Config, items, default);
        Assert.Equal(["Add reminder times to tasks", "Second", "Third"], findings.Select(x => x.Title));
        using var data = JsonDocument.Parse(provider.Payload.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.Equal(150, data.RootElement.GetArrayLength());
        Assert.Equal(241, data.RootElement[0].GetProperty("request").GetString()!.Length);
    }

    [Fact]
    public async Task No_data_skips_model_and_no_findings_is_a_valid_result()
    {
        using var provider = new Model();
        Assert.Empty(await ChatReviewAi.AnalyzeAsync(provider, Config, [], default));
        Assert.Equal(0, provider.Calls);
        Assert.Empty(await ChatReviewAi.AnalyzeAsync(provider, Config, [Turn(1)], default));
        Assert.Equal(1, provider.Calls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ChatReviewAi.AnalyzeAsync(provider, Config, [Turn(2)], new(true)));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Provider_errors_invalid_evidence_and_echoed_data_fail_without_disclosing_content()
    {
        foreach (var provider in new Model[] {
            new() { Status = HttpStatusCode.TooManyRequests }, new() { Raw = "private provider failure" },
            new() { Raw = "{}" }, new(Finding([])), new(Finding(["t1", "unknown"])),
            new(Finding(["t1"], category: "other")), new(Finding(["t1"], example: "Can I set a reminder?")),
            new(Finding(["t1"], example: "Send to user@example.test")), new(Finding(["t1"], example: "Read https://example.test/"))
        })
        using (provider)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ChatReviewAi.AnalyzeAsync(provider, Config, [Turn(1)], default));
            Assert.Equal("The assistant review could not be generated.", error.Message);
            Assert.Null(error.InnerException);
            Assert.Equal(1, provider.Calls);
        }
    }
}
