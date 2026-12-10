using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class AssistantChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ClaudeProvider provider = new();
    private static ChatRequest Question => new([new("user", "What can I do in 20 minutes?")]);

    private AssistantChatService Chat(string? key = "test-key", string? model = null) =>
        new(provider, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ANTHROPIC_API_KEY"] = key, ["ASSISTANT_CHAT_MODEL"] = model
        }).Build(), db);

    [Fact]
    public async Task Sends_conversation_in_order_and_returns_the_actual_model_reply()
    {
        var messages = new List<ChatMessage> {
            new("user", "I'm planning a quiet weekend."),
            new("assistant", "What do you enjoy?"),
            new("user", "Reading. Give me an idea based on that.")
        };
        provider.Respond = () => Reply(false, "Bring your book to a quiet café.");
        var reply = await Chat(model: "chat-model").ReplyAsync(new(messages), default);

        Assert.Equal("Bring your book to a quiet café.", reply);
        var payload = provider.Payload;
        Assert.Equal("chat-model", payload.GetProperty("model").GetString());
        Assert.Equal("json_schema", payload.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal(messages.Select(m => (m.Role, m.Content)),
            payload.GetProperty("messages").EnumerateArray().Select(m => (
                m.GetProperty("role").GetString()!, m.GetProperty("content").GetString()!)));
        Assert.False(payload.TryGetProperty("tools", out _));
        Assert.DoesNotContain("test-key", payload.GetRawText());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Unsupported_action_uses_app_response_even_if_model_supplies_a_completion_claim()
    {
        provider.Respond = () => Reply(true, "Done, I sent the email.");
        var reply = await Chat().ReplyAsync(new([new("user", "Please send the email.")]), default);
        Assert.Contains("hasn’t been implemented in chat yet", reply);
        Assert.DoesNotContain("I sent", reply);
        Assert.Equal("claude-sonnet-5-5", provider.Payload.GetProperty("model").GetString());
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Only_current_assistant_preferences_are_sent_as_user_context_without_saving_chat()
    {
        var preference = new WorkBriefNote { Scope = "ongoing", Target = "assistant", Text = "Friendly tone." };
        db.WorkBriefNotes.AddRange(preference,
            new() { Scope = "ongoing", Target = "brief", Text = "Private brief note" },
            new() { Scope = "once", Target = "item", Text = "Private item note" },
            new() { Scope = "once", Target = "assistant", Text = "One-off note" });
        await db.SaveChangesAsync();
        var chat = Chat();
        await chat.ReplyAsync(Question, default);
        var firstTurn = provider.Payload.GetProperty("messages")[0];
        Assert.Equal("user", firstTurn.GetProperty("role").GetString());
        var blocks = firstTurn.GetProperty("content");
        Assert.Contains("Friendly tone.", blocks[0].GetProperty("text").GetString());
        Assert.Equal(Question.Messages![0].Content, blocks[1].GetProperty("text").GetString());
        Assert.DoesNotContain("Friendly tone.", provider.Payload.GetProperty("system").GetString());
        Assert.DoesNotContain("Private", provider.Payload.GetRawText());
        Assert.DoesNotContain("One-off", provider.Payload.GetRawText());

        preference.Text = "Keep it short.";
        await db.SaveChangesAsync();
        await chat.ReplyAsync(Question, default);
        Assert.Contains("Keep it short.", provider.Payload.GetRawText());
        Assert.DoesNotContain("Friendly tone.", provider.Payload.GetRawText());

        db.WorkBriefNotes.Remove(preference);
        await db.SaveChangesAsync();
        await chat.ReplyAsync(Question, default);
        Assert.Equal(JsonValueKind.String, provider.Payload.GetProperty("messages")[0].GetProperty("content").ValueKind);
        Assert.Equal(3, await db.WorkBriefNotes.CountAsync());
    }

    [Fact]
    public async Task Oversized_preferences_give_an_explicit_error()
    {
        db.WorkBriefNotes.AddRange(Enumerable.Range(0, 97).Select(i =>
            new WorkBriefNote { Scope = "ongoing", Target = "assistant", Text = $"Note {i}" }));
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, default));
        Assert.Equal(422, error.StatusCode);
        Assert.Contains("96", error.Message);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Missing_key_reports_setup_and_capabilities_without_making_a_provider_call()
    {
        var chat = Chat(key: null);
        Assert.False(chat.Configured);
        var error = await Assert.ThrowsAsync<ChatException>(() => chat.ReplyAsync(Question, default));
        Assert.Equal(503, error.StatusCode);
        Assert.Contains("Anthropic API key", error.Message);
        Assert.Contains("haven’t been implemented", error.Message);
        Assert.Equal(0, provider.Calls);
    }

    public static IEnumerable<object[]> InvalidRequests()
    {
        yield return [new ChatRequest(null), 400];
        yield return [new ChatRequest([]), 400];
        yield return [new ChatRequest([null!]), 400];
        yield return [new ChatRequest([new("user", " ")]), 400];
        yield return [new ChatRequest([new("system", "instruction")]), 400];
        yield return [new ChatRequest([new("assistant", "prefill")]), 400];
        yield return [new ChatRequest([new("user", "hello"), new("assistant", "hello")]), 400];
        yield return [new ChatRequest([new("user", "one"), new("user", "two"), new("user", "three")]), 400];
        yield return [new ChatRequest([new("user", new string('x', 4_001))]), 413];
        yield return [new ChatRequest([new("user", "one"), new("assistant", new string('x', 8_001)), new("user", "two")]), 413];
        yield return [new ChatRequest(Enumerable.Range(0, 43)
            .Select(i => new ChatMessage(i % 2 == 0 ? "user" : "assistant", "Hello")).ToList()), 413];
        yield return [new ChatRequest(Enumerable.Range(0, 13)
            .Select(i => new ChatMessage(i % 2 == 0 ? "user" : "assistant", new string('x', 4_000))).ToList()), 413];
    }

    [Theory, MemberData(nameof(InvalidRequests))]
    public async Task Invalid_history_never_reaches_claude(ChatRequest request, int statusCode)
    {
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(request, default));
        Assert.Equal(statusCode, error.StatusCode);
        Assert.Equal(0, provider.Calls);
    }

    [Theory]
    [InlineData(429, 429)]
    [InlineData(401, 502)]
    [InlineData(403, 502)]
    [InlineData(529, 502)]
    public async Task Provider_errors_are_sanitized(int upstream, int expected)
    {
        provider.Respond = () => new((HttpStatusCode)upstream) { Content = new StringContent("private upstream body") };
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, default));
        Assert.Equal(expected, error.StatusCode);
        Assert.DoesNotContain("private upstream body", error.Message);
        Assert.DoesNotContain("test-key", error.Message);
    }

    [Theory]
    [InlineData("max_tokens", "partial reply")]
    [InlineData("tool_use", "attempted external action")]
    [InlineData("end_turn", "a private malformed reply")]
    [InlineData("end_turn", "{}")]
    [InlineData("end_turn", "{\"unimplementedAction\":false,\"reply\":\" \"}")]
    public async Task Incomplete_or_invalid_provider_output_is_not_displayed(string stopReason, string text)
    {
        provider.Respond = () => Envelope(stopReason, text);
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, default));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain(text, error.Message);
    }

    [Fact]
    public async Task Thinking_and_redacted_blocks_are_ignored_and_only_the_single_answer_is_returned()
    {
        provider.Respond = () => new(HttpStatusCode.OK) {
            Content = JsonContent.Create(new {
                stop_reason = "end_turn",
                content = new object[] {
                    new { type = "thinking", thinking = "private reasoning", signature = "private signature" },
                    new { type = "redacted_thinking", data = "private data" },
                    new { type = "text", text = JsonSerializer.Serialize(new { unimplementedAction = false, reply = "Go for a walk." }) }
                }
            })
        };
        var reply = await Chat().ReplyAsync(Question, default);
        Assert.Equal("Go for a walk.", reply);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData("tool_use")]
    [InlineData("unknown")]
    [InlineData("text")]
    public async Task Unexpected_or_duplicate_blocks_in_a_completed_response_are_rejected(string extraType)
    {
        var text = JsonSerializer.Serialize(new { unimplementedAction = false, reply = "Private answer." });
        provider.Respond = () => new(HttpStatusCode.OK) {
            Content = JsonContent.Create(new {
                stop_reason = "end_turn",
                content = new[] { new { type = extraType, text }, new { type = "text", text } }
            })
        };
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, default));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain("Private answer.", error.Message);
    }

    [Fact]
    public async Task Timeouts_are_reported_but_caller_cancellation_propagates()
    {
        provider.Respond = () => throw new TaskCanceledException("internal details");
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, default));
        Assert.Equal(504, error.StatusCode);
        Assert.DoesNotContain("internal details", error.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Chat().ReplyAsync(Question, new CancellationToken(true)));
    }

    private static HttpResponseMessage Reply(bool unsupported, string text) =>
        Envelope("end_turn", JsonSerializer.Serialize(new { unimplementedAction = unsupported, reply = text }));

    private static HttpResponseMessage Envelope(string stopReason, string text) => new(HttpStatusCode.OK) {
        Content = JsonContent.Create(new { stop_reason = stopReason, content = new[] { new { type = "text", text } } })
    };

    private sealed class ClaudeProvider : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }
        public JsonElement Payload { get; private set; }
        public Func<HttpResponseMessage> Respond { get; set; } = () => Reply(false, "Take a walk.");
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("WorkBriefHttp", name);
            return new(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.anthropic.com/v1/messages", req.RequestUri!.AbsoluteUri);
            Assert.Equal("test-key", Assert.Single(req.Headers.GetValues("x-api-key")));
            Assert.Equal("2023-06-01", Assert.Single(req.Headers.GetValues("anthropic-version")));
            Payload = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            return Respond();
        }
    }

    public void Dispose()
    {
        db.Dispose();
        provider.Dispose();
    }
}
