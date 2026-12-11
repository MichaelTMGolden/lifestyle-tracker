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

public sealed class FocusGoalChatTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private static readonly ClientClock Clock = new(0);
    private readonly Habit guitar = new() { Name = "Guitar" };
    private readonly Habit singing = new() { Name = "Singing" };

    private sealed class Model : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        internal JsonElement? Request { get; private set; }
        public HttpClient CreateClient(string name) => new(this, false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) => throw new InvalidOperationException();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Request = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                choices = new[] { new { finish_reason = "stop", message = new { role = "assistant",
                    content = """{"unimplementedAction":false,"reply":"Try five minutes on day eight."}""" } } }
            }) };
        }
    }

    private readonly Model model = new();
    private SkillGoals.GoalRow active = null!;
    private SkillGoals.GoalRow voice = null!;
    private FocusGoalScope Scope => new(guitar.Id, active.Id, NextStepId: active.Steps[0].Id);
    private AssistantChatService Chat(bool withModel = false) => new(model,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["OPENAI_API_KEY"] = withModel ? "test-key" : null }).Build(),
        db, model, new(db, new EphemeralDataProtectionProvider()));

    private async Task Seed()
    {
        db.AddRange(guitar, singing);
        await db.SaveChangesAsync();
        active = (await SkillGoals.CreateAsync(db, new(guitar.Id, "Alternate picking", null,
            ["Day 8 — slow", "Day 9 — accuracy", "Day 18 — speed"], Placement: "focus"), Clock.Today)).Goal!;
        voice = (await SkillGoals.CreateAsync(db, new(singing.Id, "Pitch training", null, ["Day 8 — slow"], Placement: "focus"), Clock.Today)).Goal!;
    }

    private Task<ChatReply> Say(string message, Guid? id = null, FocusGoalScope? scope = null) =>
        Chat().ReplyAsync(new([new("user", message)], id ?? Guid.NewGuid(), FocusGoal: scope ?? Scope), Clock, default);

    [Theory]
    [InlineData("I finished day eight")]
    [InlineData("Mark step 1 done")]
    [InlineData("Mark the first step done")]
    [InlineData("Could you mark the next step as complete?")]
    [InlineData("Mark the step called Day 8 — slow done")]
    public async Task Clear_step_request_completes_only_that_step_in_selected_habit(string text)
    {
        await Seed();
        Assert.Equal("step_done", (await Say(text)).AppliedKind);
        var completions = await db.SkillGoalSteps.Where(s => s.DoneOn != null).Select(s => s.Id).ToArrayAsync();
        Assert.Equal([active.Steps[0].Id], completions);
        Assert.Null((await db.SkillGoals.FindAsync(active.Id))!.DoneOn);
        Assert.Null(model.Request);
    }

    [Fact]
    public async Task Relative_retries_stale_snapshots_and_explicit_step_do_not_complete_the_wrong_step()
    {
        await Seed();
        var id = Guid.NewGuid();
        await Say("mark the next step done", id);
        await Say("mark the next step done", id);
        Assert.Null((await Say("mark the next step done")).AppliedKind);
        await Say("mark this step done", scope: Scope with { StepId = active.Steps[2].Id });
        Assert.Equal([active.Steps[0].Id, active.Steps[2].Id], await db.SkillGoalSteps.Where(s => s.DoneOn != null).OrderBy(s => s.Id).Select(s => s.Id).ToArrayAsync());
    }

    [Fact]
    public async Task Backlog_then_switch_retains_former_focus_and_other_habit()
    {
        await Seed();
        var id = Guid.NewGuid();
        const string add = "Add a long-term goal to my backlog called Learn the fretboard";
        Assert.Equal("backlog_add", (await Say(add, id)).AppliedKind);
        await Say(add, id);
        var created = await db.SkillGoals.SingleAsync(g => g.Title == "Learn the fretboard");
        Assert.Equal("long", created.Horizon);
        Assert.Equal("backlog", created.Placement);
        Assert.Equal("switch_focus", (await Say("Switch my focus to Learn the fretboard")).AppliedKind);
        Assert.Equal("focus", created.Placement);
        Assert.Equal("next", (await db.SkillGoals.FindAsync(active.Id))!.Placement);
        Assert.Equal("focus", (await db.SkillGoals.FindAsync(voice.Id))!.Placement);
        Assert.Null((await Say("Mark the next step done")).AppliedKind);
    }

    [Fact]
    public async Task Ambiguous_goal_and_step_request_can_be_clarified_with_title_or_id()
    {
        await Seed();
        await Say("Add Minor scales to my backlog");
        await Say("Add Major scales to my backlog");
        const string request = "switch to scales";
        var reply = await Say(request);
        Assert.Contains("Which Guitar goal", reply.Reply);
        Assert.Null(reply.AppliedKind);
        var turn = new ChatRequest([new("user", request), new("assistant", reply.Reply), new("user", "Major scales")], Guid.NewGuid(), FocusGoal: Scope);
        Assert.Equal("switch_focus", (await Chat().ReplyAsync(turn, Clock, default)).AppliedKind);

        var current = await db.SkillGoals.SingleAsync(g => g.HabitId == guitar.Id && g.Placement == "focus");
        await Say("switch to Alternate picking", scope: new(guitar.Id, current.Id));
        var first = await Say("mark a goal step done");
        Assert.Contains("Which step", first.Reply);
        var response = new ChatRequest([new("user", "mark a goal step done"), new("assistant", first.Reply),
            new("user", "#" + active.Steps[1].Id)], Guid.NewGuid(), FocusGoal: Scope);
        Assert.Equal("step_done", (await Chat().ReplyAsync(response, Clock, default)).AppliedKind);
        Assert.Null(model.Request);
    }

    [Theory]
    [InlineData("Should I switch to Pitch training?")]
    [InlineData("Add Breath control to my Singing backlog")]
    [InlineData("Add a backlog goal for Singing called Breath control")]
    [InlineData("add a goal to my backlog called Breath control for Singing")]
    [InlineData("Switch to Pitch training")]
    [InlineData("Don't mark step 1 done")]
    [InlineData("If I finish day eight, mark it complete")]
    [InlineData("Add Scales to my backlog and switch to it")]
    public async Task No_writes_for_other_habits_questions_ambiguity_or_conflicting_changes(string text)
    {
        await Seed();
        Assert.Null((await Say(text)).AppliedKind);
        Assert.Equal(2, await db.SkillGoals.CountAsync());
        Assert.Empty(await db.AppliedRequests.ToListAsync());
    }

    [Fact]
    public async Task Goal_advice_receives_current_habit_and_steps_and_can_only_read()
    {
        await Seed();
        var result = await Chat(true).ReplyAsync(new([new("user", "How could I practise the next exercise?")], Guid.NewGuid(), FocusGoal: Scope), Clock, default);
        Assert.Null(result.AppliedKind);
        var request = model.Request!.Value;
        Assert.Equal("none", request.GetProperty("tool_choice").GetString());
        var messages = request.GetProperty("messages").EnumerateArray().ToArray();
        var selected = messages[^1].GetProperty("content").GetString()!;
        Assert.Contains("Alternate picking", selected);
        Assert.DoesNotContain("Pitch training", selected);
        Assert.Empty(await db.AppliedRequests.ToListAsync());
    }

    public void Dispose() => db.Dispose();
}
