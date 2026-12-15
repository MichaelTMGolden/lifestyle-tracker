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
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class AssistantChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly OpenAiProvider provider = new();
    private readonly EphemeralDataProtectionProvider protection = new();
    private readonly CalendarTokens tokens = new();
    private static ChatRequest Question => new([new("user", "What can I do in 20 minutes?")]);

    private AssistantChatService Chat(string? key = "test-key", string? model = null) =>
        new(provider, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = key, ["OPENAI_MODEL"] = model
        }).Build(), db, tokens, new ChatActions(db, protection));

    [Theory]
    [InlineData(0, null, null, null)]
    [InlineData(1, null, 2, null)]
    [InlineData(1, 2, null, "work-item")]
    public async Task Invalid_or_mixed_goal_context_cannot_apply_a_generic_command(int habitId, int? goalId, int? stepId, string? oweKey)
    {
        var input = new ChatRequest([new("user", "Add buy stamps to my to-do list")], Guid.NewGuid(), oweKey,
            new FocusGoalScope(habitId, goalId, stepId));
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(input, new ClientClock(0), default));
        Assert.Equal(400, error.StatusCode);
        Assert.Empty(db.TodoItems);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public void Goal_context_distinguishes_no_focused_goal_from_missing_information()
    {
        var options = JsonSerializerOptions.Web;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FocusGoalScope>("""{"habitId":1}""", options));
        var scope = JsonSerializer.Deserialize<FocusGoalScope>("""{"habitId":1,"expectedFocusGoalId":null}""", options);
        Assert.Equal(new FocusGoalScope(1, null), scope);
    }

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
        Assert.Equal("json_schema", payload.GetProperty("response_format").GetProperty("type").GetString());
        Assert.True(payload.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.False(payload.GetProperty("store").GetBoolean());
        Assert.True(payload.GetProperty("parallel_tool_calls").GetBoolean());
        Assert.Equal("auto", payload.GetProperty("tool_choice").GetString());
        Assert.Equal("developer", payload.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.All(payload.GetProperty("tools").EnumerateArray(), tool => {
            var function = tool.GetProperty("function");
            Assert.True(function.GetProperty("strict").GetBoolean());
            Assert.False(function.GetProperty("parameters").GetProperty("additionalProperties").GetBoolean());
        });
        Assert.Equal(messages.Select(m => (m.Role, m.Content)),
            payload.GetProperty("messages").EnumerateArray().Skip(1).Select(m => (
                m.GetProperty("role").GetString()!, m.GetProperty("content").GetString()!)));
        var toolNames = payload.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("function").GetProperty("name").GetString()).ToArray();
        Assert.Contains("get_todays_work_meetings", toolNames);
        Assert.Contains("get_day_overview", toolNames);
        Assert.Contains("get_next_activity_context", toolNames);
        Assert.Contains("get_dashboard_details", toolNames);
        Assert.Contains("find_work_brief_items", toolNames);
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
        Assert.True(reply.Unsupported);
        Assert.DoesNotContain("I sent", reply.Reply);
        Assert.Equal(OpenAiDashboard.Model(new ConfigurationBuilder().Build()), provider.Payload.GetProperty("model").GetString());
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
        var firstTurn = provider.Payload.GetProperty("messages")[1];
        Assert.Equal("user", firstTurn.GetProperty("role").GetString());
        var blocks = firstTurn.GetProperty("content");
        Assert.Contains("Friendly tone.", blocks[0].GetProperty("text").GetString());
        Assert.Equal(Question.Messages![0].Content, blocks[1].GetProperty("text").GetString());
        Assert.DoesNotContain("Friendly tone.", provider.Payload.GetProperty("messages")[0].GetProperty("content").GetString());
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
        Assert.Equal(JsonValueKind.String, provider.Payload.GetProperty("messages")[1].GetProperty("content").ValueKind);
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
        Assert.Contains("OpenAI API key", error.Message);
        Assert.Equal(0, provider.Calls);
    }

    [Theory]
    [InlineData("Did I reply to Avery’s November 25 question about sending notes or joining a call? When did I reply, and can you link to my Slack reply?", true)]
    [InlineData("Look up answered work-brief items for Avery. Which question about notes did I answer, and when? Give me the saved reply link.", true)]
    [InlineData("Did I respond to Rowan about filing taxes?", false)]
    [InlineData("Did I reply to Rowan about sending notes or joining?", false)]
    [InlineData("Did I respond to Avery’s December 25 question?", false)]
    public async Task Past_reply_questions_receive_saved_evidence_before_a_model_can_decline_to_read_it(string prompt, bool found)
    {
        var saved = new VerifiedSlackFollowUp("Choose whether to send notes or join", "Avery Mason",
            new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
            "https://example.slack.com/archives/CTEST/p111", "https://example.slack.com/archives/CTEST/p222");
        var brief = new WorkBriefResult(WorkBriefGenerator.Today, null, [], [], []) { VerifiedSlackFollowUps = [saved] };
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey,
            Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null))) });
        await db.SaveChangesAsync();
        provider.Respond = () => {
            var payload = provider.Payload;
            Assert.Equal("none", payload.Str("tool_choice"));
            var turns = payload.GetProperty("messages");
            Assert.Equal("tool", turns[turns.GetArrayLength() - 1].Str("role"));
            using var evidence = JsonDocument.Parse(turns[turns.GetArrayLength() - 1].Str("content"));
            Assert.Equal(found ? 1 : 0, evidence.RootElement.GetProperty("totalMatches").GetInt32());
            if (!found) return Reply(false, "I couldn't find that follow-up in the saved brief.");
            var record = Assert.Single(evidence.RootElement.GetProperty("items").EnumerateArray()).GetProperty("item");
            Assert.Equal(saved.QuestionUrl, record.Str("questionUrl"));
            Assert.Equal(saved.RepliedAt, record.GetProperty("repliedAt").GetDateTimeOffset());
            Assert.Equal(saved.ReplyUrl, record.Str("replyUrl"));
            return Reply(false, $"You replied on 1 December. {record.Str("replyUrl")}");
        };
        var result = await Chat().ReplyAsync(new([new("user", prompt)]), new ClientClock(0), default);
        Assert.Equal(found, result.Reply.Contains(saved.ReplyUrl));
        Assert.Equal(1, provider.Calls);
        Assert.Equal(0, tokens.Calls);
    }

    [Theory]
    [InlineData("Avery notes", 1)]
    [InlineData("notes Avery Mason Nov 25th", 1)]
    [InlineData("2026-12-01", 1)]
    [InlineData("unknown", 0)]
    [InlineData("Avery December 25", 0)]
    [InlineData("Avery weather", 0)]
    [InlineData("", 1)]
    [InlineData(null, 1)]
    public async Task Answered_tool_searches_requester_dates_and_topic_together(string? query, int expected)
    {
        var brief = new WorkBriefResult(WorkBriefGenerator.Today, null, [], [], []) { VerifiedSlackFollowUps = [
            new("Choose whether to send notes or join", "Avery Mason", DateTimeOffset.Parse("2026-11-25T12:00:00Z"),
                DateTimeOffset.Parse("2026-12-01T10:00:00Z"), "https://example.slack.com/q", "https://example.slack.com/r")] };
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey,
            Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null))) });
        await db.SaveChangesAsync();
        var args = JsonSerializer.SerializeToElement(new { section = "answered", query, offset = 0 });
        var lookup = await ChatWorkItems.ReadAsync(db, provider, new ConfigurationBuilder().Build(), args, default);
        Assert.Equal(expected, JsonSerializer.SerializeToElement(lookup).GetProperty("totalMatches").GetInt32());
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
    public async Task Invalid_history_never_reaches_the_provider(ChatRequest request, int statusCode)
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
    [InlineData("length", "partial reply")]
    [InlineData("tool_calls", "attempted external action")]
    [InlineData("stop", "a private malformed reply")]
    [InlineData("stop", "{}")]
    [InlineData("stop", "{\"unimplementedAction\":false,\"reply\":\" \"}")]
    public async Task Incomplete_or_invalid_provider_output_is_not_displayed(string stopReason, string text)
    {
        provider.Respond = () => Envelope(stopReason, text);
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain(text, error.Message);
    }

    [Fact]
    public async Task Refusals_do_not_return_private_content_or_start_an_action()
    {
        provider.Respond = () => Completion("stop", new { role = "assistant", refusal = "private explanation",
            tool_calls = new[] { MeetingToolCall() } });
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(422, error.StatusCode);
        Assert.DoesNotContain("private explanation", error.Message);
        Assert.Equal(0, tokens.Calls);
    }

    [Fact]
    public async Task A_tool_call_in_a_completed_answer_is_rejected()
    {
        provider.Respond = () => Completion("stop", new { role = "assistant", content = "private answer",
            tool_calls = new[] { MeetingToolCall() } });
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain("private answer", error.Message);
        Assert.Equal(0, tokens.Calls);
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
        Envelope("stop", JsonSerializer.Serialize(new { unimplementedAction = unsupported, reply = text }));

    private static HttpResponseMessage Envelope(string reason, string content) =>
        Completion(reason, new { role = "assistant", content });

    private static HttpResponseMessage Completion(string reason, object message) => new(HttpStatusCode.OK) {
        Content = JsonContent.Create(new { choices = new[] { new { finish_reason = reason, message } } })
    };

    private static object MeetingToolCall(string name = "get_todays_work_meetings", object? input = null, string id = "call_123") =>
        new { type = "function", id, function = new { name,
            arguments = JsonSerializer.Serialize(input ?? new Dictionary<string, object>()) } };

    private static HttpResponseMessage ToolResponse(params object[] calls) =>
        Completion("tool_calls", new { role = "assistant", tool_calls = calls });

    [Fact]
    public async Task Action_tool_returns_a_preview_without_applying_it_or_exposing_its_token_to_the_provider()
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
        Assert.Contains(preference, provider.Payload.GetProperty("messages")[1].GetRawText());
    }

    [Fact]
    public async Task Hosted_chat_reads_agent_handoffs_without_allowing_a_write_from_log_content()
    {
        await AgentLogStore.RecordAsync(db, new(Guid.NewGuid(), Guid.NewGuid(), "Check log sync", "Local agent",
            "started", null, DateTimeOffset.UtcNow, "Confirm the Windows copy."), default);
        provider.Respond = () => provider.Calls == 1 ? ToolResponse(MeetingToolCall("get_daily_agent_log")) : Reply(false, "Local agent is checking log sync.");
        await Chat().ReplyAsync(new([new("user", "What are my agents working on?")]), new ClientClock(0), default);
        Assert.Contains("Confirm the Windows copy.", provider.Payload.GetRawText());
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetString());
        Assert.Equal(0, tokens.Calls);
        Assert.Single(db.AgentLogEvents);
    }

    [Fact]
    public async Task Standalone_next_question_reads_the_whole_day_before_the_first_model_reply()
    {
        var clock = new ClientClock(0);
        var habit = new Habit { Name = "Drawing", TracksTime = true };
        db.HabitLogs.Add(new() { Habit = habit, Date = clock.Today.AddDays(-4), Minutes = 18, Completed = true });
        var goal = new SkillGoal { Habit = habit, Placement = "focus", Title = "Finish a sketch",
            Steps = [new() { Title = "Sketch the outline" }] };
        db.SkillGoals.Add(goal);
        db.TodoItems.AddRange(new() { Title = "Renew card", CompletedAt = clock.UtcNow },
            new() { Title = "Next week's priority", PlannedFor = clock.Today.AddDays(7), IsPriority = true });
        db.DailyTodos.Add(new() { Title = "Draft newsletter", Date = clock.Today });
        await db.SaveChangesAsync();
        db.FocusSessions.AddRange(new() { HabitId = habit.Id, SkillGoalId = goal.Id, Minutes = 10, EndedAt = clock.UtcNow.AddDays(-4) },
            new() { HabitId = habit.Id, Minutes = 8, EndedAt = clock.UtcNow.AddDays(-4) });
        await db.SaveChangesAsync();
        await AgentLogStore.RecordAsync(db, new(Guid.NewGuid(), Guid.NewGuid(), "Draft newsletter",
            "Editing agent", "started", null, clock.UtcNow, null), default);

        const string suggestion = "After your meeting, try sketching the outline. It's been four days since your last drawing session.";
        provider.Respond = () => Reply(false, suggestion);
        var result = await Chat().ReplyAsync(new([new("user", "What should I do next?")]), clock, default);
        Assert.Equal(suggestion, result.Reply);
        Assert.Null(result.Action);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(1, provider.CalendarReads);
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetString());
        var messages = provider.Payload.GetProperty("messages");
        var tool = messages[2].GetProperty("tool_calls")[0];
        Assert.Equal("get_next_activity_context", tool.GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(tool.GetProperty("id").GetString(), messages[3].GetProperty("tool_call_id").GetString());
        var data = JsonDocument.Parse(messages[3].GetProperty("content").GetString()!).RootElement;
        var drawing = Assert.Single(data.GetProperty("habitBalance").GetProperty("habits").EnumerateArray());
        Assert.Equal("Sketch the outline", drawing.GetProperty("focusedGoal").GetProperty("nextStep").GetString());
        Assert.Equal(18, drawing.GetProperty("minutesLast7").GetInt32());
        var focusedGoal = Assert.Single(data.GetProperty("day").GetProperty("focusedGoals").EnumerateArray());
        Assert.Equal(10, focusedGoal.GetProperty("goalMinutesLast7").GetInt32());
        Assert.Contains("Stand-up", data.GetProperty("planningWindow").GetRawText());
        var next = data.GetProperty("adaptivePlan").GetProperty("current");
        Assert.Equal("Drawing", next.GetProperty("title").GetString());
        Assert.False(next.GetProperty("fits").GetBoolean());
        Assert.Contains("Renew card", data.GetProperty("workCoverage").GetProperty("completedTodosToday").GetRawText());
        Assert.Contains("Draft newsletter", data.GetProperty("workCoverage").GetProperty("agentCoveredCandidates").GetRawText());
        Assert.Empty(data.GetProperty("day").GetProperty("openTodos").EnumerateArray());
        Assert.DoesNotContain("calendar-token", data.GetRawText());
    }

    [Fact]
    public async Task Conversational_next_question_can_still_choose_a_habit_with_work_calendar_disconnected()
    {
        tokens.Connected = false;
        var clock = new ClientClock(0);
        db.Habits.Add(new() { Name = "Writing" });
        await db.SaveChangesAsync();
        provider.Respond = () => provider.Calls == 1
            ? ToolResponse(MeetingToolCall("get_next_activity_context"))
            : Reply(false, "If you have time, try a short Writing session.");
        var result = await Chat().ReplyAsync(new([new("user", "I’d like to make time for personal goals."),
            new("assistant", "I’ll take those into account."), new("user", "What would fit right now?")]), clock, default);
        Assert.Contains("Writing", result.Reply);
        var last = provider.Payload.GetProperty("messages").EnumerateArray().Last();
        var data = JsonDocument.Parse(last.GetProperty("content").GetString()!).RootElement;
        Assert.Contains("Writing", data.GetProperty("habitBalance").GetRawText());
        Assert.Contains("Work calendar unavailable", data.GetProperty("planningWindow").GetProperty("limitations").GetRawText());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("planningWindow").GetProperty("unallocatedMinutesOnCalendarsAndRoutine").ValueKind);
        Assert.Equal(1, tokens.Calls);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Combines_live_sources_in_one_answer_and_keeps_health_out_of_ordinary_planning()
    {
        var clock = new ClientClock(0);
        var writing = new Habit { Name = "Writing", TracksTime = true };
        db.Habits.Add(writing);
        db.HabitLogs.Add(new HabitLog { Habit = writing, Date = clock.Today, Minutes = 17 });
        db.Alerts.Add(new Alert { Kind = "MetricSpike", Severity = "Watch", SubjectType = "Metric", SubjectKey = "heart",
            Title = "private-health-marker", Detail = "private health observation", DedupeKey = "test", ForDate = clock.Today });
        await db.SaveChangesAsync();
        provider.Respond = () => provider.Calls == 1
            ? ToolResponse(MeetingToolCall("get_day_overview"), MeetingToolCall(id: "call_calendar"))
            : Reply(false, "You have logged 17 minutes of Writing.");
        await Chat().ReplyAsync(new([new("user", "Plan my day around meetings and tell me my Writing minutes.")]), clock, default);
        var messages = provider.Payload.GetProperty("messages");
        var day = JsonSerializer.Deserialize<JsonElement>(messages[3].GetProperty("content").GetString()!);
        Assert.Equal(17, day.GetProperty("habitsToday").EnumerateArray().Single(h => h.GetProperty("name").GetString() == "Writing")
            .GetProperty("loggedMinutes").GetInt32());
        Assert.Contains("Stand-up", messages[4].GetProperty("content").GetString());
        Assert.DoesNotContain("private-health-marker", messages.GetRawText());
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetString());
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Retrieval_cannot_be_chained_into_a_proposal_or_an_additional_sensitive_read()
    {
        provider.Respond = () => provider.Calls == 1 ? ToolResponse(MeetingToolCall("get_daily_agent_log"))
            : ToolResponse(MeetingToolCall("get_dashboard_details", new { area = "health" }));
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(502, error.StatusCode);
        Assert.Equal(2, provider.Calls);
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetString());
    }

    [Fact]
    public async Task A_mixed_proposal_and_read_batch_cannot_create_a_change()
    {
        provider.Respond = () => ToolResponse(MeetingToolCall(), MeetingToolCall("propose_add_todo", new { title = "Unexpected" }, "call_write"));
        var error = await Assert.ThrowsAsync<ChatException>(() => Chat().ReplyAsync(Question, new ClientClock(0), default));
        Assert.Equal(422, error.StatusCode);
        Assert.Equal(0, tokens.Calls);
        Assert.False(await db.TodoItems.AnyAsync());
    }

    [Fact]
    public async Task Can_find_a_specific_agent_handoff_beyond_the_overview_limit()
    {
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 27; i++)
            await AgentLogStore.RecordAsync(db, new(Guid.NewGuid(), Guid.NewGuid(), $"Check task {i}", "Local agent",
                "started", $"BAE-{100 + i}", now.AddMinutes(-i), "Awaiting review."), default);
        provider.Respond = () => provider.Calls == 1
            ? ToolResponse(MeetingToolCall("find_work_brief_items", new { section = "in_progress", query = "BAE-126", offset = 0 }))
            : Reply(false, "BAE-126 is awaiting review.");
        await Chat().ReplyAsync(new([new("user", "Who has BAE-126?")]), new ClientClock(0), default);
        var data = JsonSerializer.Deserialize<JsonElement>(provider.Payload.GetProperty("messages")[3].GetProperty("content").GetString()!);
        Assert.Equal(1, data.GetProperty("totalMatches").GetInt32());
        var item = data.GetProperty("items")[0].GetProperty("item");
        Assert.Equal("BAE-126", item.GetProperty("ticket").GetString());
        Assert.Equal("Awaiting review.", item.GetProperty("handoff").GetString());
        Assert.Equal("Local agent", item.GetProperty("agent").GetString());
    }

    [Fact]
    public async Task Looks_up_today_once_and_sends_only_calendar_planning_fields_as_tool_data()
    {
        provider.Respond = () => provider.Calls == 1 ? ToolResponse(MeetingToolCall()) : Reply(false, "Start with stand-up.");
        var result = await Chat().ReplyAsync(new([new("user", "Plan my workday.")]), new ClientClock(0), default);
        Assert.Equal("Start with stand-up.", result.Reply);
        Assert.Equal(1, tokens.Calls);
        Assert.Equal(2, provider.Calls);
        Assert.Equal("none", provider.Payload.GetProperty("tool_choice").GetString());
        var turns = provider.Payload.GetProperty("messages");
        Assert.Equal("assistant", turns[2].GetProperty("role").GetString());
        var block = turns[3];
        Assert.Equal("call_123", block.GetProperty("tool_call_id").GetString());
        Assert.Equal("tool", block.GetProperty("role").GetString());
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
        var toolData = JsonSerializer.Deserialize<JsonElement>(provider.Payload.GetProperty("messages")[3].GetProperty("content").GetString()!);
        Assert.Contains("read today", toolData.GetProperty("error").GetString());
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

    private sealed class OpenAiProvider : HttpMessageHandler, IHttpClientFactory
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
            Assert.Equal("https://api.openai.com/v1/chat/completions", req.RequestUri!.AbsoluteUri);
            Assert.Equal("test-key", req.Headers.Authorization?.Parameter);
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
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
