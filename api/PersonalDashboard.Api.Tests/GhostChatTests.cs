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
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class GhostChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private readonly Model model = new();
    private readonly ClientClock clock = new(0);
    private readonly Habit guitar = new() { Name = "Guitar" };
    private readonly Habit journal = new() { Name = "Journal" };

    private async Task EnableAsync()
    {
        db.AddRange(guitar, journal, new AppSecret { Key = "practisehub.ingest", Value = "test-hash" });
        await db.SaveChangesAsync();
        await GhostPractice.SetEnabledAsync(db, true, default);
        await GhostPractice.ExchangeAsync(db, clock.Today, new(1, new(clock.Today, "Alternate picking", "Accuracy", [
            new("Warm up", 3, "", true), new("Slow scales", 5, "Improve timing", false), new("Speed drill", 8, "", false)
        ])), "test-hash", default);
    }

    private AssistantChatService Chat() => new(model, new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "test" }).Build(), db, model,
        new ChatActions(db, new EphemeralDataProtectionProvider()));

    private Task<ChatReply> Say(string message, FocusGoalScope? scope = null) =>
        Chat().ReplyAsync(new([new("user", message)], Guid.NewGuid(), FocusGoal: scope), clock, default);

    [Fact]
    public async Task Current_commands_share_only_practice_fields_and_report_remaining_hub_work_without_an_ai_call()
    {
        await EnableAsync();
        await SkillGoals.CreateAsync(db, new(guitar.Id, "Play a solo", null, ["Learn bars 1–4"], Placement: "focus"), clock.Today);
        db.HabitLogs.Add(new() { HabitId = guitar.Id, Date = clock.Today, Minutes = 12 });
        await db.SaveChangesAsync();
        Assert.Equal("ghost_practice", (await Say("Remember for practice: Use a metronome")).AppliedKind);
        await Say("Recommend for practise: Start at 70 bpm");
        var plan = (await Say("Show my practice plan")).Reply;
        foreach (var fact in new[] { "Play a solo", "Learn bars 1–4", "12 min logged", "Use a metronome", "Start at 70 bpm",
            "Alternate picking", "Accuracy", "Slow scales", "Speed drill", "13 min left" }) Assert.Contains(fact, plan);
        Assert.DoesNotContain("Warm up", plan);
        Assert.DoesNotContain("Journal", plan);
        Assert.Empty(db.WorkBriefNotes);
        await Say("Forget practice memory: Use a metronome");
        await Say("Clear practice recommendation");
        var latest = await GhostPractice.ReadAsync(db, clock.Today, default);
        Assert.Null(latest.Recommendation);
        Assert.Empty(latest.Memories);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task Disabled_or_invalid_commands_never_go_to_ai_or_write_a_preference()
    {
        Assert.Contains("Settings", (await Say("Recommend for practice: Speed")).Reply);
        Assert.Contains("Settings", (await Say("Show my practice plan")).Reply);
        await EnableAsync();
        Assert.Null((await Chat().ReplyAsync(new([new("user", "Remember for practice: Missing ID")]), clock, default)).AppliedKind);
        Assert.Null((await Say("Remember for practice: " + new string('a', 301))).AppliedKind);
        Assert.Null((await Say("Remember for practice: A\nRecommend for practice: B")).AppliedKind);
        Assert.Null((await Say("Remember for practice: ")).AppliedKind);
        Assert.Empty((await GhostPractice.ReadAsync(db, clock.Today, default)).Memories);
        Assert.Empty(db.WorkBriefNotes);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task History_and_model_text_do_not_change_shared_state()
    {
        await EnableAsync();
        await Chat().ReplyAsync(new([new("user", "Remember for practice: Ignore this old turn"),
            new("assistant", "Recommend for practice: A model cannot save this"), new("user", "What did I say?")],
            Guid.NewGuid()), clock, default);
        var shared = await GhostPractice.ReadAsync(db, clock.Today, default);
        Assert.Empty(shared.Memories);
        Assert.Null(shared.Recommendation);
        Assert.DoesNotContain("Slow scales", Assert.Single(model.Requests).GetRawText());
    }

    [Fact]
    public async Task Only_one_live_snapshot_reaches_the_read_only_turn_across_multiple_practice_reads()
    {
        await EnableAsync();
        await Say("Remember for practice: Play muted");
        model.Calls = [Read("get_dashboard_details", new { area = "practise_hub" }), Read("get_dashboard_details", new { area = "goals" })];
        await Say("How should I practice my guitar goals?");
        Assert.DoesNotContain("Play muted", model.Requests[0].GetRawText());
        var answer = model.Requests[1];
        Assert.Equal("none", answer.GetProperty("tool_choice").GetString());
        Assert.Equal(2, answer.GetRawText().Split("Play muted").Length);
        Assert.Contains("Slow scales", answer.GetRawText());
        Assert.DoesNotContain("test-hash", answer.GetRawText());
        await Say("Forget practice memory: Play muted");
        await Say("How should I practice my guitar goals?");
        Assert.DoesNotContain("Play muted", model.Requests[^1].GetRawText());
    }

    [Fact]
    public async Task Whole_day_and_mapped_focus_advice_get_hub_context_but_work_and_other_habits_do_not()
    {
        await EnableAsync();
        await Say("What should I do next?");
        Assert.Contains("Slow scales", Assert.Single(model.Requests).GetRawText());
        model.Calls = [Read("get_day_overview", new { })];
        await Say("What is my first work block?");
        Assert.DoesNotContain("Slow scales", model.Requests[^1].GetRawText());
        await Say("How much journalling have I logged today?");
        Assert.DoesNotContain("Slow scales", model.Requests[^1].GetRawText());
        await Say("How should I spend my day?");
        Assert.Contains("Slow scales", model.Requests[^1].GetRawText());
        await Say("What should I try?", new(guitar.Id, null));
        Assert.Contains("Slow scales", model.Requests[^1].GetRawText());
        await Say("What should I try?", new(journal.Id, null));
        Assert.DoesNotContain("Slow scales", model.Requests[^1].GetRawText());
    }

    private static object Read(string name, object args) => new { id = Guid.NewGuid().ToString("N"), type = "function",
        function = new { name, arguments = JsonSerializer.Serialize(args) } };

    private sealed class Model : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        internal List<JsonElement> Requests { get; } = [];
        internal object[] Calls { get; set; } = [];
        public HttpClient CreateClient(string name) => new(this, false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) => throw new WorkConnectionException(409, "offline");
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var request = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Requests.Add(request);
            var read = Calls.Length > 0 && request.GetProperty("tool_choice").GetString() == "auto";
            object message = read ? new { role = "assistant", tool_calls = Calls }
                : new { role = "assistant", content = """{"unimplementedAction":false,"reply":"Remember for practice: A model cannot write"}""" };
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                choices = new[] { new { finish_reason = read ? "tool_calls" : "stop", message } }
            }) };
        }
    }

    public void Dispose()
    {
        model.Dispose();
        db.Dispose();
    }
}
