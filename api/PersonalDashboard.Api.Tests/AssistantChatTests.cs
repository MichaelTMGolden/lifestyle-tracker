using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class AssistantChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ClaudeProvider provider = new();
    private readonly EphemeralDataProtectionProvider protection = new();
    private readonly CalendarTokens tokens = new();
    private static ChatRequest Question => new([new("user", "What can I do in 20 minutes?")]);

    private AssistantChatService Chat(string? key = "test-key", string? model = null) =>
        new(provider, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ANTHROPIC_API_KEY"] = key, ["ASSISTANT_CHAT_MODEL"] = model
        }).Build(), db, tokens, new ChatActions(db, protection));

    [Fact]
    public async Task Sends_conversation_in_order_and_returns_the_actual_model_reply()
    {
        var messages = new List<ChatMessage> {
            new("user", "I'm planning a quiet weekend."),
            new("assistant", "What do you enjoy?"),
            new("user", "Reading. Give me an idea based on that.")
        };
        provider.Respond = () => Reply(false, "Bring your book to a quiet café.");
        var reply = await Chat(model: "chat-model").ReplyAsync(new(messages), new ClientClock(0), default);

        Assert.Equal("Bring your book to a quiet café.", reply.Reply);
        var payload = provider.Payload;
        Assert.Equal("chat-model", payload.GetProperty("model").GetString());
        Assert.Equal("json_schema", payload.GetProperty("output_config").GetProperty("format").GetProperty("type").GetString());
        Assert.Equal(messages.Select(m => (m.Role, m.Content)),
            payload.GetProperty("messages").EnumerateArray().Select(m => (
                m.GetProperty("role").GetString()!, m.GetProperty("content").GetString()!)));
        var toolNames = payload.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()).ToArray();
        Assert.Contains("get_todays_work_meetings", toolNames);
        Assert.Contains("propose_add_todo", toolNames);
        Assert.Contains("propose_log_minutes", toolNames);
        Assert.Contains("propose_lighten_today", toolNames);
        Assert.Contains("propose_remember_feedback", toolNames);
        Assert.Equal(0, tokens.Calls);
        Assert.DoesNotContain("test-key", payload.GetRawText());
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Unsupported_action_uses_app_response_even_if_model_supplies_a_completion_claim()
    {
        provider.Respond = () => Reply(true, "Done, I sent the email.");
        var reply = await Chat().ReplyAsync(new([new("user", "Please send the email.")]), new ClientClock(0), default);
        Assert.Contains("hasn’t been implemented in chat yet", reply.Reply);
        Assert.DoesNotContain("I sent", reply.Reply);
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
        await chat.ReplyAsync(Question, new ClientClock(0), default);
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
        await chat.ReplyAsync(Question, new ClientClock(0), default);
        Assert.Contains("Keep it short.", provider.Payload.GetRawText());
        Assert.DoesNotContain("Friendly tone.", provider.Payload.GetRawText());

        db.WorkBriefNotes.Remove(preference);
        await db.SaveChangesAsync();
        await chat.ReplyAsync(Question, new ClientClock(0), default);
        Assert.Equal(JsonValueKind.String, provider.Payload.GetProperty("messages")[0].GetProperty("content").ValueKind);
        Assert.Equal(3, await db.WorkBriefNotes.CountAsync());
    }

    [Fact]
    public async Task Oversized_preferences_give_an_explicit_error()
    {
        db.WorkBriefNotes.AddRange(Enumerable.Range(0, 97).Select(i =>
            new WorkBriefNote { Scope = "ongoing", Target = "assistant", Text = $"Note {i}" }));
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(422, error.StatusCode);
        Assert.Contains("96", error.Message);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Missing_key_reports_setup_and_capabilities_without_making_a_provider_call()
    {
        var chat = Chat(key: null);
        Assert.False(chat.Configured);
        var error = await Assert.ThrowsAsync<ChatException>(() => chat.ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(503, error.StatusCode);
        Assert.Contains("Anthropic API key", error.Message);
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
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(request, new ClientClock(0), default));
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
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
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
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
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
        var reply = await Chat().ReplyAsync(Question, new ClientClock(0), default);
        Assert.Equal("Go for a walk.", reply.Reply);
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
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain("Private answer.", error.Message);
    }

    [Fact]
    public async Task Timeouts_are_reported_but_caller_cancellation_propagates()
    {
        provider.Respond = () => throw new TaskCanceledException("internal details");
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(504, error.StatusCode);
        Assert.DoesNotContain("internal details", error.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Chat().ReplyAsync(Question, new ClientClock(0), new CancellationToken(true)));
    }

    private static HttpResponseMessage Reply(bool unsupported, string text) =>
        Envelope("end_turn", JsonSerializer.Serialize(new { unimplementedAction = unsupported, reply = text }));

    private static HttpResponseMessage Envelope(string stopReason, string text) => new(HttpStatusCode.OK) {
        Content = JsonContent.Create(new { stop_reason = stopReason, content = new[] { new { type = "text", text } } })
    };

    private static object MeetingToolCall(string name = "get_todays_work_meetings", object? input = null) =>
        new { type = "tool_use", id = "toolu_123", name, input = input ?? new Dictionary<string, object>() };
    private static HttpResponseMessage ToolResponse(params object[] calls) => new(HttpStatusCode.OK) {
        Content = JsonContent.Create(new { stop_reason = "tool_use", content = calls })
    };

    [Fact]
    public async Task Action_tool_returns_a_preview_without_applying_it_or_exposing_its_token_to_Claude()
    {
        provider.Respond = () => ToolResponse(MeetingToolCall("propose_add_todo", new { title = "Clean email" }));
        var result = await Chat().ReplyAsync(new([new("user", "Add clean email to my to-do list.")]), new ClientClock(0), default);
        Assert.NotNull(result.Action);
        Assert.False(string.IsNullOrWhiteSpace(result.Action.Token));
        Assert.DoesNotContain(result.Action.Token, provider.Payload.GetRawText());
        Assert.Equal(1, provider.Calls);
        Assert.False(await db.Set<TodoItem>().AnyAsync());
        Assert.False(await db.Set<DailyTodo>().AnyAsync());
    }

    [Fact]
    public async Task Confirmed_chat_feedback_is_remembered_across_chat_and_brief()
    {
        const string preference = "Keep Fridays light.";
        provider.Respond = () => ToolResponse(MeetingToolCall("propose_remember_feedback", new { text = preference }));
        var clock = new ClientClock(0);
        var preview = await Chat().ReplyAsync(new([new("user", "Remember: " + preference)]), clock, default);
        Assert.Empty(await db.WorkBriefNotes.ToListAsync());
        var actions = new ChatActions(db, protection);
        await actions.ConfirmAsync(preview.Action!.Token, clock, default);
        await actions.ConfirmAsync(preview.Action.Token, clock, default);
        var note = Assert.Single(await WorkBriefEndpoints.ActiveFeedback(db, WorkBriefGenerator.Today).ToListAsync());
        Assert.Equal(preference, note.Text);
        provider.Respond = () => Reply(false, "I can help plan your Friday.");
        await Chat().ReplyAsync(Question, clock, default);
        Assert.Contains(preference, provider.Payload.GetProperty("messages")[0].GetRawText());
    }

    [Fact]
    public async Task Looks_up_today_once_and_sends_only_calendar_planning_fields_as_tool_data()
    {
        provider.Respond = () => provider.Calls == 1 ? ToolResponse(MeetingToolCall()) : Reply(false, "Start with stand-up.");
        var result = await Chat().ReplyAsync(new([new("user", "Plan my workday.")]), new ClientClock(0), default);
        Assert.Equal("Start with stand-up.", result.Reply);
        Assert.Equal(1, tokens.Calls);
        Assert.Equal(2, provider.Calls);
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetProperty("type").GetString());
        var turns = provider.Payload.GetProperty("messages");
        Assert.Equal("assistant", turns[1].GetProperty("role").GetString());
        var block = turns[2].GetProperty("content")[0];
        Assert.Equal("toolu_123", block.GetProperty("tool_use_id").GetString());
        Assert.False(block.GetProperty("is_error").GetBoolean());
        var toolData = JsonSerializer.Deserialize<JsonElement>(block.GetProperty("content").GetString()!);
        var meeting = Assert.Single(toolData.GetProperty("meetings").EnumerateArray());
        Assert.Equal("Stand-up", meeting.GetProperty("title").GetString());
        Assert.False(meeting.TryGetProperty("id", out _));
        Assert.False(meeting.TryGetProperty("url", out _));
        Assert.DoesNotContain("sensitive-extra-field", provider.Payload.GetRawText());
        Assert.DoesNotContain("calendar-token", provider.Payload.GetRawText());
    }

    [Fact]
    public async Task Disconnected_calendar_is_visible_and_chat_can_still_plan()
    {
        tokens.Connected = false;
        provider.Respond = () => provider.Calls == 1 ? ToolResponse(MeetingToolCall()) : Reply(false, "Leave room around your meetings.");
        var result = await Chat().ReplyAsync(Question, new ClientClock(0), default);
        Assert.Contains("couldn’t read today’s work meetings", result.Reply);
        Assert.Contains("Leave room", result.Reply);
        Assert.True(provider.Payload.GetProperty("messages")[2].GetProperty("content")[0].GetProperty("is_error").GetBoolean());
        Assert.Equal(0, provider.CalendarReads);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("arguments")]
    [InlineData("duplicate")]
    [InlineData("repeated")]
    public async Task Unexpected_calls_never_execute_or_loop(string scenario)
    {
        provider.Respond = () => scenario switch {
            "unknown" => ToolResponse(MeetingToolCall("write_calendar")),
            "arguments" => ToolResponse(MeetingToolCall(input: new { date = "tomorrow" })),
            "duplicate" => ToolResponse(MeetingToolCall(), MeetingToolCall()),
            _ => ToolResponse(MeetingToolCall())
        };
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(502, error.StatusCode);
        Assert.Equal(scenario == "repeated" ? 1 : 0, tokens.Calls);
        Assert.Equal(scenario == "repeated" ? 2 : 1, provider.Calls);
    }

    private sealed class CalendarTokens : IWorkTokenSource
    {
        public int Calls { get; private set; }
        public bool Connected { get; set; } = true;
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct)
        {
            Assert.Equal("calendar", source);
            Calls++;
            if (!Connected) throw new WorkConnectionException(409, "source disconnected");
            return Task.FromResult("calendar-token");
        }
    }

    private sealed class ClaudeProvider : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }
        public int CalendarReads { get; private set; }
        public JsonElement Payload { get; private set; }
        public Func<HttpResponseMessage> Respond { get; set; } = () => Reply(false, "Take a walk.");
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("WorkBriefHttp", name);
            return new(this, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri?.Host == "www.googleapis.com")
            {
                Assert.Equal(HttpMethod.Get, req.Method);
                Assert.Equal("calendar-token", req.Headers.Authorization?.Parameter);
                Assert.False(req.Headers.Contains("x-api-key"));
                CalendarReads++;
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, WorkCalendar.Dublin).DateTime);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { items = new[] { new {
                    id = "event", summary = "Stand-up", description = "sensitive-extra-field",
                    start = new { date = day }, end = new { date = day.AddDays(1) }
                } } }) };
            }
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
