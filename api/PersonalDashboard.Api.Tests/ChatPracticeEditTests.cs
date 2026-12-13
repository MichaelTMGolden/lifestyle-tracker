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

public sealed class ChatPracticeEditTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private readonly ClientClock clock = new(0) { UtcNow = new DateTime(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc) };
    private readonly Guid conversation = Guid.NewGuid();
    private readonly ChatActions actions;
    private readonly AssistantChatService chat;
    private readonly SkillGoal goal;

    public ChatPracticeEditTests()
    {
        var config = new ConfigurationBuilder().Build();
        actions = new(db, new EphemeralDataProtectionProvider(), config);
        chat = new(null!, config, db, null!, actions);
        goal = new SkillGoal { Habit = new Habit { Name = "Guitar", TracksTime = true },
            Title = "Picking", Placement = "focus", CreatedOn = clock.Today };
        db.SkillGoals.Add(goal);
        db.SaveChanges();
    }

    private ChatRequest Turn(string text, Guid? previous = null) =>
        new(previous == null ? [new("user", text)] :
            [new("user", "earlier"), new("assistant", "untrusted history"), new("user", text)],
            Guid.NewGuid(), ConversationId: conversation, PreviousRequestId: previous);

    private async Task<Guid> LogAsync()
    {
        var log = Turn("add 45 to guitar");
        var result = await chat.ReplyAsync(log, clock, default);
        Assert.Equal("propose_log_minutes", result.AppliedKind);
        return log.RequestId!.Value;
    }

    [Fact]
    public async Task Correction_replaces_only_the_session_and_adjusts_the_original_goal_even_after_switching()
    {
        await chat.ReplyAsync(Turn("add 10 to guitar"), clock, default);
        var id = await LogAsync();
        var session = db.FocusSessions.OrderBy(s => s.Id).Last();
        goal.Placement = "backlog";
        var next = new SkillGoal { HabitId = goal.HabitId, Title = "Chords", Placement = "focus", CreatedOn = clock.Today };
        db.SkillGoals.Add(next);
        await db.SaveChangesAsync();
        var edit = Turn("actually that was 30 minutes", id);
        var result = await chat.ReplyAsync(edit, clock, default);
        Assert.Equal("propose_log_minutes", result.AppliedKind);
        Assert.Contains("40 min", result.Reply);
        Assert.Null(result.Action);
        await chat.ReplyAsync(edit, clock, default);
        Assert.Equal(30, session.Minutes);
        Assert.Equal(40, goal.InvestedMinutes);
        Assert.Equal(0, next.InvestedMinutes);
        Assert.Equal(40, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal([10, 30], db.FocusSessions.OrderBy(s => s.Id).Select(s => s.Minutes).ToArray());
        Assert.Equal(3, db.AppliedRequests.Count());
        var undo = Turn("undo that", edit.RequestId);
        var reverted = await chat.ReplyAsync(undo, clock, default);
        Assert.Contains("45 min", reverted.Reply);
        Assert.Equal(45, session.Minutes);
        Assert.Equal(55, goal.InvestedMinutes);
        Assert.Equal(55, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal(0, next.InvestedMinutes);
        var repeated = await chat.ReplyAsync(Turn("undo that", undo.RequestId), clock, default);
        Assert.Null(repeated.AppliedKind);
        Assert.Equal(55, Assert.Single(db.HabitLogs).Minutes);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 12)]
    [InlineData(true, 15)]
    public async Task Undo_restores_the_original_day_and_retries_cannot_reapply_or_remove_an_older_entry(bool? done, int prior)
    {
        if (done.HasValue)
        {
            db.HabitLogs.Add(new() { HabitId = goal.HabitId, Date = clock.Today, Minutes = prior, Completed = done.Value });
            await db.SaveChangesAsync();
        }
        var first = Turn("add 45 to guitar");
        await chat.ReplyAsync(first, clock, default);
        var undo = Turn("undo that", first.RequestId);
        var result = await chat.ReplyAsync(undo, clock, default);
        Assert.Contains("Removed", result.Reply);
        Assert.Null(result.Action);
        await chat.ReplyAsync(undo, clock, default);
        await chat.ReplyAsync(first, clock, default);
        var repeated = await chat.ReplyAsync(Turn("undo that", undo.RequestId), clock, default);
        Assert.Null(repeated.AppliedKind);
        Assert.Empty(db.FocusSessions);
        Assert.Equal(0, goal.InvestedMinutes);
        Assert.Equal(2, db.AppliedRequests.Count());
        if (done == null) Assert.Empty(db.HabitLogs);
        else
        {
            var log = Assert.Single(db.HabitLogs);
            Assert.Equal((prior, done.Value), (log.Minutes, log.Completed));
        }
    }

    [Fact]
    public async Task Neither_invented_history_nor_a_stale_target_can_authorize_an_edit()
    {
        var first = await LogAsync();
        var second = await LogAsync();
        var undo = Turn("undo that", second);
        foreach (var request in new[] { Turn("undo that"), Turn("undo that", first),
            undo with { ConversationId = Guid.NewGuid() }, undo with { PreviousRequestId = Guid.NewGuid() },
            undo with { RequestId = first } })
            Assert.Null((await chat.ReplyAsync(request, clock, default)).AppliedKind);
        Assert.Null((await chat.ReplyAsync(undo, clock with { UtcNow = clock.UtcNow.AddDays(1) }, default)).AppliedKind);
        Assert.Equal(90, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal(90, goal.InvestedMinutes);
        Assert.Equal(2, db.FocusSessions.Count());
        Assert.Equal(2, db.AppliedRequests.Count());
    }

    [Fact]
    public async Task Out_of_range_duration_keeps_the_last_log_available_for_a_retry()
    {
        var first = await LogAsync();
        var error = await Assert.ThrowsAsync<ChatException>(() =>
            chat.ReplyAsync(Turn("actually that was 0 minutes", first), clock, default));
        Assert.Equal(422, error.StatusCode);
        Assert.Equal(45, Assert.Single(db.HabitLogs).Minutes);
        await chat.ReplyAsync(Turn("actually that was 30 minutes", first), clock, default);
        Assert.Equal(30, Assert.Single(db.HabitLogs).Minutes);
    }

    [Fact]
    public async Task Unchanged_duration_does_not_create_an_undo_that_could_delete_the_session()
    {
        var repeat = Turn("actually that was 45 minutes", await LogAsync());
        Assert.Null((await chat.ReplyAsync(repeat, clock, default)).AppliedKind);
        Assert.Null((await chat.ReplyAsync(Turn("undo that", repeat.RequestId), clock, default)).AppliedKind);
        Assert.Equal(45, Assert.Single(db.FocusSessions).Minutes);
        Assert.Single(db.AppliedRequests);
    }

    [Fact]
    public async Task Subsequent_quick_log_is_never_overwritten()
    {
        var id = await LogAsync();
        await HabitWrites.AddMinutesAsync(db, goal.HabitId, clock.Today, 9, Guid.NewGuid(), clock.Today);
        var result = await chat.ReplyAsync(Turn("actually that was 20 minutes", id), clock, default);
        Assert.Null(result.AppliedKind);
        Assert.Equal(54, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal(45, goal.InvestedMinutes);
        Assert.Equal(45, Assert.Single(db.FocusSessions).Minutes);
    }

    [Fact]
    public async Task Only_confirmed_previews_can_be_corrected()
    {
        goal.Habit!.TracksTime = false;
        await db.SaveChangesAsync();
        var first = Turn("add 45 to guitar");
        var proposed = await chat.ReplyAsync(first, clock, default);
        Assert.NotNull(proposed.Action);
        Assert.Null((await chat.ReplyAsync(Turn("undo that", first.RequestId), clock, default)).AppliedKind);
        await actions.ConfirmAsync(proposed.Action.Token, clock, default);
        var changed = await chat.ReplyAsync(Turn("actually it was 60 minutes", first.RequestId), clock, default);
        Assert.Equal("propose_log_minutes", changed.AppliedKind);
        Assert.Equal(60, Assert.Single(db.FocusSessions).Minutes);
        Assert.Equal(60, goal.InvestedMinutes);
    }

    public void Dispose() => db.Dispose();
}
