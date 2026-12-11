using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ScheduleChatTests : IDisposable
{
    // Friday evening UTC is already Saturday for this device.
    private static readonly ClientClock Clock = new(-120) { UtcNow = new DateTime(2026, 12, 11, 23, 30, 0, DateTimeKind.Utc) };
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private readonly ChatActions actions;
    private readonly AssistantChatService chat;

    public ScheduleChatTests()
    {
        actions = new(db, new EphemeralDataProtectionProvider());
        chat = new(null!, new ConfigurationBuilder().Build(), db, null!, actions);
    }

    private Task<ChatReply> Say(params ChatMessage[] messages) =>
        chat.ReplyAsync(new([.. messages], Guid.NewGuid()), Clock, default);

    [Theory]
    [InlineData("I'm sick", 0, 0)]
    [InlineData("I’m not feeling well today can you fix my schedule to take it easy?", 0, 0)]
    [InlineData("I am travelling tomorrow", 1, 1)]
    [InlineData("I'm travelling Monday through Wednesday. Move things that can wait.", 2, 4)]
    [InlineData("I'll be traveling from 2026-12-15 to 2026-12-17", 3, 5)]
    [InlineData("Lighten my day tomorrow because I'm sick", 1, 1)]
    [InlineData("Could you lighten tomorrow?", 1, 1)]
    [InlineData("I'm on a work trip next week, can you lighten my schedule?", 2, 8)]
    [InlineData("I'll be travelling for three days starting Monday", 2, 4)]
    [InlineData("Lighten my day and move things that can wait", 0, 0)]
    public async Task Chat_offers_the_requested_local_days_and_moves_only_the_shown_tasks(string text, int first, int last)
    {
        var before = new TodoItem { Title = "Outside this light period", PlannedFor = Clock.Today.AddDays(first - 1) };
        var task = new TodoItem { Title = "Sort receipts", PlannedFor = Clock.Today.AddDays(last) };
        db.TodoItems.AddRange(before, task);
        await db.SaveChangesAsync();

        var reply = await Say(new ChatMessage("user", text));
        Assert.NotNull(reply.Action);
        Assert.Contains(reply.Action.Details, d => d.Contains("Sort receipts"));
        Assert.Equal(Clock.Today.AddDays(last), task.PlannedFor);
        Assert.Equal(200, ((IStatusCodeHttpResult)await actions.ConfirmAsync(reply.Action.Token, Clock, default)).StatusCode);
        Assert.Equal(Clock.Today.AddDays(last + 1), task.PlannedFor);
        Assert.Equal(Clock.Today.AddDays(first - 1), before.PlannedFor);
    }

    [Theory]
    [InlineData("I'll be travelling")]
    [InlineData("I'm travelling sometime in January")]
    [InlineData("I'm travelling until Friday")]
    public async Task Unclear_dates_or_restrictions_cannot_be_applied_as_today(string text)
    {
        var reply = await Say(new ChatMessage("user", text));
        Assert.Null(reply.Action);
        Assert.Empty(db.AppliedRequests);
        Assert.Contains("dates", reply.Reply);
    }

    [Fact]
    public async Task A_new_date_cannot_discard_an_exception_in_the_original_request()
    {
        var original = new ChatMessage("user", "I'm sick but keep my piano lesson");
        var clarification = await Say(original);
        Assert.Null(clarification.Action);
        Assert.Contains("individual change", clarification.Reply);
        var ex = await Assert.ThrowsAsync<ChatException>(() => Say(original, new("assistant", clarification.Reply), new("user", "Today")));
        Assert.Equal(503, ex.StatusCode);
        Assert.Empty(db.AppliedRequests);
    }

    [Fact]
    public async Task Date_clarification_uses_the_original_request_and_the_users_dates()
    {
        var original = new ChatMessage("user", "I will be travelling");
        var clarification = await Say(original);
        var task = new TodoItem { Title = "Mail a card", PlannedFor = Clock.Today.AddDays(2) };
        db.TodoItems.Add(task);
        await db.SaveChangesAsync();
        var reply = await Say(original, new("assistant", clarification.Reply), new("user", "Monday through Thursday"));
        Assert.NotNull(reply.Action);
        Assert.Equal(200, ((IStatusCodeHttpResult)await actions.ConfirmAsync(reply.Action.Token, Clock, default)).StatusCode);
        Assert.Equal(Clock.Today.AddDays(6), task.PlannedFor);
    }

    [Theory]
    [InlineData("If I'm sick, could you lighten tomorrow?")]
    [InlineData("I'm sick of meetings")]
    [InlineData("I'm travelling tomorrow, what should I pack?")]
    [InlineData("My colleague said “I'm sick”")]
    [InlineData("Don't lighten my schedule today")]
    public async Task Incidental_text_stays_in_general_chat(string text)
    {
        // No API key, so ordinary conversation will reach the general chat configuration check.
        var ex = await Assert.ThrowsAsync<ChatException>(() => Say(new ChatMessage("user", text)));
        Assert.Equal(503, ex.StatusCode);
        Assert.Empty(db.AppliedRequests);
    }

    public void Dispose() => db.Dispose();
}
