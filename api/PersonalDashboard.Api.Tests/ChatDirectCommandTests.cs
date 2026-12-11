using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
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

    [Theory]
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
