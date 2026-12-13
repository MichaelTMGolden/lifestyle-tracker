using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatDirectCommandTests : IDisposable
{
    readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    static readonly ClientClock Clock = new(0) { UtcNow = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc) };
    ChatActions Actions => new(db, new EphemeralDataProtectionProvider());

    [Theory]
    [InlineData("log 10 minutes of guitar")]
    [InlineData("Can you please log 10 mins of Guitar today?")]
    [InlineData("Record Guitar for 10 minutes.")]
    [InlineData("I just did 10 minutes of guitar")]
    [InlineData("I practised guitar for 10 minutes")]
    [InlineData("I spent ten minutes practicing guitar today")]
    [InlineData("Log ten minutes of guitar")]
    [InlineData("Can you log ten minutes of guitar for me?")]
    [InlineData("Add 10 to guitar")]
    [InlineData("Could you please add ten to Guitar today?")]
    [InlineData("Log 10 to guitar for me")]
    public async Task Clear_habit_command_executes_once_without_a_model_or_confirmation(string command)
    {
        var goal = new SkillGoal { Habit = new Habit { Name = "Play Guitar", TracksTime = true },
            Title = "Alternate picking", Placement = "focus", CreatedOn = Clock.Today };
        db.SkillGoals.Add(goal);
        await db.SaveChangesAsync();
        var service = new AssistantChatService(null!, new ConfigurationBuilder().Build(), db, null!, Actions);
        var request = new ChatRequest([new("user", command)], Guid.NewGuid());
        var reply = await service.ReplyAsync(request, Clock, default);
        Assert.Null(reply.Action);
        Assert.Equal("propose_log_minutes", reply.AppliedKind);
        Assert.Contains("10 min of Play Guitar", reply.Reply);
        // A lost response can be replayed after the dashboard has changed.
        goal.Placement = "backlog";
        await db.SaveChangesAsync();
        await service.ReplyAsync(request, Clock, default);
        Assert.Equal(10, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal(goal.Id, Assert.Single(db.FocusSessions).SkillGoalId);
        Assert.Equal(10, goal.InvestedMinutes);
        Assert.Single(db.AppliedRequests);
    }

    [Fact]
    public async Task Shorthand_adds_minutes_to_today_and_the_focused_goal_once_per_request()
    {
        var goal = new SkillGoal { Habit = new Habit { Name = "Guitar", TracksTime = true },
            Title = "Alternate picking", Placement = "focus", CreatedOn = Clock.Today };
        db.SkillGoals.Add(goal);
        await db.SaveChangesAsync();
        var chat = new AssistantChatService(null!, new ConfigurationBuilder().Build(), db, null!, Actions);
        var request = new ChatRequest([new("user", "add 45 to guitar")], Guid.NewGuid());
        var reply = await chat.ReplyAsync(request, Clock, default);
        Assert.Null(reply.Action);
        Assert.Equal("propose_log_minutes", reply.AppliedKind);
        Assert.Equal("Logged 45 min of Guitar.", reply.Reply);
        Assert.Equal(45, Assert.Single(db.HabitLogs).Minutes);
        await chat.ReplyAsync(request, Clock, default);
        Assert.Equal(45, Assert.Single(db.FocusSessions).Minutes);
        await chat.ReplyAsync(request with { RequestId = Guid.NewGuid() }, Clock, default);
        var log = Assert.Single(db.HabitLogs);
        Assert.Equal((Clock.Today, 90, true), (log.Date, log.Minutes, log.Completed));
        Assert.Equal(90, goal.InvestedMinutes);
        Assert.Equal(2, db.FocusSessions.Count());
    }

    [Fact]
    public async Task Shorthand_given_in_response_to_a_request_for_an_example_needs_confirmation()
    {
        db.Habits.Add(new Habit { Name = "Guitar", TracksTime = true });
        await db.SaveChangesAsync();
        var chat = new AssistantChatService(null!, new ConfigurationBuilder().Build(), db, null!, Actions);
        var request = new ChatRequest([new("user", "I was testing a shortcut."),
            new("assistant", "Can you give me an example?"), new("user", "add 15 to guitar")], Guid.NewGuid());
        var reply = await chat.ReplyAsync(request, Clock, default);
        Assert.NotNull(reply.Action);
        Assert.Null(reply.AppliedKind);
        Assert.Empty(db.HabitLogs);
        request.Messages![1] = new("assistant", "You logged ten minutes yesterday. What did you do today?");
        var saved = await chat.ReplyAsync(request with { RequestId = Guid.NewGuid() }, Clock, default);
        Assert.Null(saved.Action);
        Assert.Equal(15, Assert.Single(db.HabitLogs).Minutes);
    }

    [Fact]
    public async Task Shorthand_does_not_choose_between_habits_that_share_an_alias()
    {
        db.Habits.AddRange(new Habit { Name = "Play guitar", TracksTime = true },
            new Habit { Name = "Guitar practice", TracksTime = false });
        await db.SaveChangesAsync();
        var reply = await Actions.TryApplyDirectAsync("add 45 to guitar", Guid.NewGuid(), Clock, default);
        Assert.Contains("Play guitar", reply!.Reply);
        Assert.Contains("Guitar practice", reply.Reply);
        Assert.Null(reply.Action);
        Assert.Null(reply.AppliedKind);
        Assert.Empty(db.HabitLogs);
        Assert.Empty(db.AppliedRequests);
    }

    [Fact]
    public async Task Shorthand_needs_confirmation_when_the_habit_does_not_normally_track_minutes()
    {
        db.Habits.Add(new Habit { Name = "Reading", TracksTime = false });
        await db.SaveChangesAsync();
        var actions = Actions;
        var reply = await actions.TryApplyDirectAsync("add 20 to reading", Guid.NewGuid(), Clock, default);
        Assert.Null(reply!.AppliedKind);
        Assert.Equal("Log 20 min of Reading", reply.Action!.Title);
        Assert.Empty(db.HabitLogs);
        Assert.Empty(db.AppliedRequests);
        await actions.ConfirmAsync(reply.Action.Token, Clock, default);
        Assert.Equal(20, Assert.Single(db.HabitLogs).Minutes);
        Assert.False(Assert.Single(db.Habits).TracksTime);
    }

    [Fact]
    public async Task Shorthand_respects_running_timers_and_archived_habits()
    {
        var writing = new Habit { Name = "Writing", TracksTime = true };
        db.Habits.AddRange(writing, new Habit { Name = "Guitar", TracksTime = true, Archived = true });
        await db.SaveChangesAsync();
        await FocusPractice.StartAsync(db, writing.Id, false, null, new DateTimeOffset(Clock.UtcNow));
        var blocked = await Actions.TryApplyDirectAsync("add 15 to writing", Guid.NewGuid(), Clock, default);
        Assert.Contains("running timer", blocked!.Reply);
        var missing = await Actions.TryApplyDirectAsync("add 15 to guitar", Guid.NewGuid(), Clock, default);
        Assert.Contains("no active habit", missing!.Reply);
        Assert.Empty(db.HabitLogs);
        Assert.Empty(db.AppliedRequests);
    }

    [Theory]
    [InlineData("Add 45 to guitar?")]
    [InlineData("If I say add 45 to guitar, will that work?")]
    [InlineData("Add 45 to guitar tomorrow")]
    [InlineData("Add 45 to guitar and log 10 to writing")]
    [InlineData("Add 45 to guitar or writing")]
    [InlineData("Add 4.5 to guitar")]
    [InlineData("Add 45 seconds to guitar")]
    [InlineData("Add 45 to guitar, but don't actually log it")]
    [InlineData("Do you think I should log 10 minutes of guitar?")]
    [InlineData("“Log 10 minutes of guitar”")]
    [InlineData("The meeting title says: log 10 minutes of guitar")]
    [InlineData("If I say log 10 minutes of guitar, what happens?")]
    [InlineData("Add clean email to my to-do list and log 10 minutes of guitar")]
    [InlineData("Log 10 minutes of guitar yesterday")]
    [InlineData("Log 10 minutes of guitar?")]
    [InlineData("Remember that example, but don't actually save it")]
    [InlineData("I didn’t do ten minutes of guitar")]
    [InlineData("I actually meant 10 minutes of guitar, not 20")]
    [InlineData("I practised guitar for 10 minutes yesterday")]
    [InlineData("Add a to-do to renew my licence tomorrow")]
    [InlineData("Add that to my to-do list")]
    [InlineData("Remember: this")]
    [InlineData("Lighten today")]
    public async Task Conditional_compound_advisory_or_unsupported_commands_cannot_apply_directly(string message)
    {
        Assert.Null(await Actions.TryApplyDirectAsync(message, Guid.NewGuid(), Clock, default));
        Assert.Empty(db.AppliedRequests);
    }

    [Fact]
    public void Practice_reports_in_example_or_correction_discussions_require_interpretation()
    {
        Assert.True(ChatActions.IsPracticeReportInDiscussion([new("user", "Give me an example"), new("assistant", "What do you want to say?"),
            new("user", "I just did ten minutes of guitar.")]));
        Assert.False(ChatActions.IsPracticeReportInDiscussion([new("user", "Did I log writing?"), new("assistant", "You logged ten minutes."),
            new("user", "I practised guitar for 10 minutes.")]));
    }

    [Theory]
    [InlineData("log 10 minutes", "Which habit")]
    [InlineData("log 10 minutes of guitar", "Acoustic guitar")]
    [InlineData("log 10 minutes of violin", "no active habit")]
    [InlineData("add 45 to guitar", "Electric guitar")]
    [InlineData("add 45 to violin", "no active habit")]
    [InlineData("add 0 to guitar", "1,440")]
    [InlineData("add 1441 to guitar", "1,440")]
    public async Task Ambiguous_or_missing_habit_asks_for_clarification_without_guessing(string message, string detail)
    {
        db.Habits.AddRange(new Habit { Name = "Acoustic guitar" }, new Habit { Name = "Electric guitar" });
        await db.SaveChangesAsync();
        var reply = await Actions.TryApplyDirectAsync(message, Guid.NewGuid(), Clock, default);
        Assert.Contains(detail, reply!.Reply);
        Assert.Null(reply.Action);
        Assert.Null(reply.AppliedKind);
        Assert.Empty(db.AppliedRequests);
        Assert.Empty(db.HabitLogs);
    }

    [Theory]
    [InlineData("Add clean email to my to-do list", "propose_add_todo")]
    [InlineData("Add 45 to my to-do list", "propose_add_todo")]
    [InlineData("Create a long-term to-do: renew my licence", "propose_add_todo")]
    [InlineData("Remember that I prefer reading after dinner", "propose_remember_feedback")]
    [InlineData("Start an agent log task: update the runbook", "propose_agent_log_entry")]
    public async Task Explicit_other_commands_produce_a_receipt_and_apply_once(string command, string kind)
    {
        var actions = Actions;
        var id = Guid.NewGuid();
        var first = await actions.TryApplyDirectAsync(command, id, Clock, default);
        Assert.Equal(kind, first?.AppliedKind);
        Assert.Null(first!.Action);
        await actions.TryApplyDirectAsync(command, id, Clock, default);
        Assert.Single(db.AppliedRequests);
        if (kind == "propose_add_todo") Assert.Single(db.TodoItems);
        if (kind == "propose_remember_feedback") Assert.Single(db.WorkBriefNotes);
        if (kind == "propose_agent_log_entry") Assert.Single(db.AgentLogTasks);
    }

    public void Dispose() => db.Dispose();
}
