using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.PractiseHubV2;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>Chat routes an explicit writing-challenge completion to step.complete, before generic minute logging.</summary>
public sealed class ChatChallengeTests
{
    readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    static readonly ClientClock Clock = new(0) { UtcNow = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc) };
    readonly EphemeralDataProtectionProvider protection = new();
    ChatActions Actions => new(db, protection);
    AssistantChatService Chat => new(null!, new ConfigurationBuilder().Build(), db, null!, Actions);

    async Task<(Guid run, Guid first)> StartRun()
    {
        db.Habits.AddRange(new Habit { Name = "Singing", TracksTime = true }, new Habit { Name = "Songwriting", TracksTime = true });
        await db.SaveChangesAsync();
        var access = await PracticeOwner.OwnerAccessAsync(db);
        var (run, first) = (Guid.NewGuid(), Guid.NewGuid());
        StepSnapshot Step(Guid id, int position) => new(id, 1, position, "rhythm_prosody", 10, "Stop after ten lines", null, null, "prompt." + position, "Write ten lines.");
        var env = new CommandEnvelope(Guid.NewGuid(), "phone-1", 2, access.GrantVersion, "run.start", run, 0, Clock.UtcNow, "2026-12-11", "Europe/Dublin",
            JsonSerializer.SerializeToElement(new RunStartPayload("prog", "v1", "Restart", "programme", Guid.NewGuid(), [Step(first, 0), Step(Guid.NewGuid(), 1)]), JsonSerializerOptions.Web), null);
        Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, access, env, Clock.UtcNow)).HttpStatus);
        return (run, first);
    }

    [Theory]
    [InlineData("I finished today's writing challenge on paper", "paper", null)]
    [InlineData("I did my challenge in Obsidian", "obsidian", null)]
    [InlineData("mark my challenge as done on paper", "paper", null)]
    [InlineData("I spent 12 minutes on my writing challenge on paper", "paper", 12)]
    [InlineData("I completed the challenge prompt as a listening day", "listening", null)]
    [InlineData("Challenge done in Obsidian in 15 minutes", "obsidian", 15)]
    [InlineData("I finished my challenge", null, null)]
    public void Explicit_challenge_completions_parse(string text, string? mode, int? minutes)
    {
        var intent = ChatActions.ParseChallenge(text);
        Assert.Equal(new ChatActions.ChallengeIntent(mode, minutes), intent);
    }

    [Theory]
    [InlineData("log 10 minutes of writing")]
    [InlineData("I spent 10 minutes on songwriting")]
    [InlineData("Did I finish my challenge?")]
    [InlineData("I didn't finish my challenge")]
    [InlineData("start a new challenge")]
    [InlineData("add challenge prep to my to-do list")]
    [InlineData("I finished my challenge yesterday")]
    public void Other_messages_are_not_challenge_completions(string text) => Assert.Null(ChatActions.ParseChallenge(text));

    [Fact]
    public async Task A_challenge_completion_with_minutes_completes_the_step_and_credits_once_not_as_a_generic_log()
    {
        var (_, first) = await StartRun();
        var request = new ChatRequest([new("user", "I spent 12 minutes on my writing challenge on paper")], Guid.NewGuid());
        var reply = await Chat.ReplyAsync(request, Clock, default);
        Assert.Equal(ChatActions.ChallengeStep, reply.AppliedKind);
        Assert.Contains("step 1 of 2", reply.Reply);
        var completion = await db.PracticeCompletions.SingleAsync();
        Assert.Equal((first, "paper", ChatActions.ChatDeviceId), (completion.StepId, completion.Mode, completion.DeviceId));
        var writing = await db.Habits.SingleAsync(h => h.Name == "Songwriting");
        Assert.Equal(12, (await db.HabitLogs.SingleAsync(l => l.HabitId == writing.Id)).Minutes);
        // A replayed request (a lost response) has no second effect.
        var again = await Chat.ReplyAsync(request, Clock, default);
        Assert.Contains("already", again.Reply);
        Assert.Equal(1, await db.PracticeCompletions.CountAsync());
        Assert.Equal(12, (await db.HabitLogs.SingleAsync()).Minutes);
        Assert.Empty(db.AppliedRequests); // the generic minute-log path never ran
    }

    [Fact]
    public async Task Without_a_mode_chat_asks_and_without_a_run_it_does_not_fall_back_to_logging()
    {
        db.Habits.Add(new Habit { Name = "Songwriting", TracksTime = true });
        await db.SaveChangesAsync();
        var none = await Chat.ReplyAsync(new([new("user", "I finished today's challenge on paper")], Guid.NewGuid()), Clock, default);
        Assert.Contains("no active writing challenge", none.Reply);
        Assert.Null(none.AppliedKind);
        Assert.Empty(db.HabitLogs);

        db.Habits.RemoveRange(db.Habits);
        await db.SaveChangesAsync();
        await StartRun();
        var ask = await Chat.ReplyAsync(new([new("user", "I finished my challenge")], Guid.NewGuid()), Clock, default);
        Assert.Contains("How did you do it", ask.Reply);
        Assert.Empty(db.PracticeCompletions);
    }

    [Fact]
    public async Task The_confirm_path_calls_the_same_command_and_a_pivot_since_the_preview_is_a_conflict()
    {
        var (run, first) = await StartRun();
        var actions = Actions;
        var preview = await actions.ProposeAsync(ChatActions.ChallengeStep, JsonSerializer.SerializeToElement(new { mode = "typed", minutes = (int?)null }), Clock, default);
        Assert.Contains("step 1 of 2", preview.Title);
        var ok = await actions.ConfirmAsync(preview.Token, Clock, default);
        Assert.Equal(200, (ok as IStatusCodeHttpResult)!.StatusCode);
        Assert.Equal((first, "typed"), await db.PracticeCompletions.Select(c => ValueTuple.Create(c.StepId, c.Mode)).SingleAsync());
        Assert.Equal(200, ((await actions.ConfirmAsync(preview.Token, Clock, default)) as IStatusCodeHttpResult)!.StatusCode); // replay
        Assert.Equal(1, await db.PracticeCompletions.CountAsync());
        Assert.Empty(db.HabitLogs); // a completion without minutes credits no time

        // The next step is replaced after the preview: confirming reports the conflict, nothing is saved.
        var next = await actions.ProposeAsync(ChatActions.ChallengeStep, JsonSerializer.SerializeToElement(new { mode = "paper", minutes = 5 }), Clock, default);
        var step = await db.PracticeStepSnapshots.SingleAsync(s => s.Position == 1);
        var access = await PracticeOwner.OwnerAccessAsync(db);
        var pivot = new CommandEnvelope(Guid.NewGuid(), "phone-1", 2, access.GrantVersion, "run.pivot", run, 2, Clock.UtcNow, "2026-12-11", "Europe/Dublin",
            JsonSerializer.SerializeToElement(new RunPivotPayload(Guid.NewGuid(), [new StepSnapshot(step.StepId, 2, 1, "hooks_central_line", 8, "Stop", null, null, "prompt.9", "New.")], "change"), JsonSerializerOptions.Web), null);
        Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, access, pivot, Clock.UtcNow)).HttpStatus);
        db.ChangeTracker.Clear();
        var conflict = await actions.ConfirmAsync(next.Token, Clock, default);
        Assert.Equal(409, (conflict as IStatusCodeHttpResult)!.StatusCode);
        Assert.Equal(1, await db.PracticeCompletions.CountAsync());
    }

    [Fact]
    public async Task The_writing_read_is_scoped_and_never_returns_response_text()
    {
        var (run, first) = await StartRun();
        db.PracticeResponses.Add(new PracticeResponse { Id = Guid.NewGuid(), OwnerId = (await PracticeOwner.OwnerAccessAsync(db)).OwnerId, RunId = run, StepId = first,
            FieldId = "lines", Mode = "typed", Text = "SECRET-LYRIC-LINE", Revision = 1, DeviceId = "phone-1" });
        await db.SaveChangesAsync();
        var args = JsonSerializer.SerializeToElement(new { area = "writing", query = (string?)null, from = (string?)null, to = (string?)null, offset = (int?)null });
        var result = await ChatDashboardArea.ReadAsync(db, Clock, args, default);
        var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        Assert.Contains("\"stepsTotal\":2", json);
        Assert.Contains("Write ten lines.", json);
        Assert.DoesNotContain("SECRET-LYRIC-LINE", json);
        Assert.Equal(7, JsonDocument.Parse(json).RootElement.GetProperty("data").GetProperty("week").GetArrayLength());
    }
}
