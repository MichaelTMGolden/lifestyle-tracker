using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Schedule;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class ChatActionTests
{
    static readonly ClientClock Clock = new(-60) { UtcNow = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc) };
    static AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    static ChatActions Service(AppDbContext db) => new(db, new EphemeralDataProtectionProvider());
    static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    [Fact]
    public async Task Hosted_agent_can_start_handoff_and_finish_one_shared_task_with_confirmed_replays()
    {
        await using var db = Db();
        var actions = Service(db);
        const string title = "Check the shared daily file";
        async Task Record(string status, string task, string note)
        {
            var input = JsonSerializer.SerializeToElement(new { status, task, note, ticket = (string?)null });
            var preview = await actions.ProposeAsync("propose_agent_log_entry", input, Clock, default);
            Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
            Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        }
        await Record("started", title, "Check the new entry from the PC.");
        await Record("update", title, "The new entry is visible.");
        var taskId = db.AgentLogEvents.Select(e => e.TaskId).Distinct().Single();
        await Record("finished", taskId.ToString(), "Both ends verified.");
        Assert.Equal(3, db.AgentLogEvents.Count());
        Assert.All(db.AgentLogEvents, e => Assert.Equal("Dashboard assistant", e.Actor));
    }

    [Fact]
    public async Task Confirmed_dashboard_action_logs_its_lifecycle_once_without_the_private_todo_text()
    {
        await using var db = Db();
        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        config["AGENT_LOG_KEY_SHA256"] = new string('a', 64);
        var actions = new ChatActions(db, new EphemeralDataProtectionProvider(), config);
        var preview = await actions.ProposeAsync("propose_add_todo", JsonSerializer.SerializeToElement(new { title = "A confidential reminder" }), Clock, default);
        Assert.Empty(db.AgentLogEvents);
        await actions.ConfirmAsync(preview.Token, Clock, default);
        await actions.ConfirmAsync(preview.Token, Clock, default);
        Assert.Equal(2, db.AgentLogEvents.Count());
        Assert.DoesNotContain("confidential", Assert.Single(db.AgentLogTasks).Title);
    }

    [Theory]
    [InlineData("propose_add_todo", "title", "Clean email")]
    [InlineData("propose_remember_feedback", "text", "Allow 15 minutes between meetings")]
    public async Task Confirm_creates_one_record_and_retries_reuse_the_database_receipt(string tool, string field, string text)
    {
        await using var db = Db();
        var actions = Service(db);
        var preview = await actions.ProposeAsync(tool, JsonSerializer.SerializeToElement(new Dictionary<string, string> { [field] = text }), Clock, default);
        Assert.Equal([text], preview.Details);
        Assert.Empty(db.TodoItems); Assert.Empty(db.WorkBriefNotes);
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.Single(db.AppliedRequests);
        if (tool == "propose_add_todo")
        {
            var todo = Assert.Single(db.TodoItems);
            Assert.Equal(text, todo.Title); Assert.Null(todo.PlannedFor);
        }
        else
        {
            var note = Assert.Single(db.WorkBriefNotes);
            Assert.Equal((text, "ongoing", "assistant"), (note.Text, note.Scope, note.Target));
        }
    }

    [Fact]
    public async Task Logging_uses_the_focus_goal_and_receipt_and_handles_a_changed_active_goal()
    {
        await using var db = Db();
        var actions = Service(db);
        var habit = new Habit { Name = "Writing", TracksTime = true };
        var goal = new SkillGoal { Habit = habit, Title = "Finish a draft", Placement = "focus", CreatedOn = Clock.Today };
        db.SkillGoals.Add(goal); await db.SaveChangesAsync();
        var args = JsonSerializer.SerializeToElement(new { habit = "writing", minutes = 10 });
        var preview = await actions.ProposeAsync("propose_log_minutes", args, Clock, default);
        Assert.Contains("Finish a draft", Assert.Single(preview.Details));
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.Equal(10, Assert.Single(db.HabitLogs).Minutes);
        Assert.Equal(10, Assert.Single(db.FocusSessions).Minutes);
        Assert.Equal(10, goal.InvestedMinutes);
        var stale = await actions.ProposeAsync("propose_log_minutes", args, Clock, default);
        goal.Placement = "backlog"; await db.SaveChangesAsync();
        Assert.Equal(409, Status(await actions.ConfirmAsync(stale.Token, Clock, default)));
        Assert.Single(db.FocusSessions);
    }

    [Fact]
    public async Task Invalid_token_expired_and_unknown_habit_never_write()
    {
        await using var db = Db();
        var actions = Service(db);
        var preview = await actions.ProposeAsync("propose_add_todo", JsonSerializer.SerializeToElement(new { title = "Renew card" }), Clock, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync("invalid", Clock, default))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(preview.Token,
            Clock with { UtcNow = Clock.UtcNow.AddMinutes(16) }, default))).StatusCode);
        Assert.Equal(422, (await Assert.ThrowsAsync<ChatException>(() => actions.ProposeAsync("propose_log_minutes",
            JsonSerializer.SerializeToElement(new { habit = "Unknown", minutes = 3 }), Clock, default))).StatusCode);
        Assert.Empty(db.TodoItems); Assert.Empty(db.AppliedRequests);
    }

    [Fact]
    public async Task Lighter_day_previews_only_flexible_items_and_changes_the_occurrence_for_one_date()
    {
        await using var db = Db();
        var actions = Service(db);
        var flexible = new TodoItem { Title = "Sort receipts", PlannedFor = Clock.Today };
        db.TodoItems.AddRange(flexible,
            new TodoItem { Title = "Deadline", PlannedFor = Clock.Today, DueAt = Clock.TodayEndUtc },
            new TodoItem { Title = "Pinned", PlannedFor = Clock.Today, IsPriority = true },
            new TodoItem { Title = "Urgent", PlannedFor = Clock.Today, Priority = 1 });
        ScheduleBlock Block(string name, int hour, bool protect = false) => new() { Day = Clock.DayOfWeek,
            StartMinutes = hour * 60, DurationMinutes = 45, Activity = name, Category = ScheduleCategory.Music, Protected = protect };
        var practice = Block("Guitar practice", 15);
        db.ScheduleBlocks.AddRange(practice, Block("Morning", 8), Block("Protected lesson", 16, true), Block("Overlaps", 17));
        db.CalendarEvents.Add(new CalendarEvent { Title = "Fixed event", StartsAt = Clock.TodayStartUtc.AddHours(17),
            EndsAt = Clock.TodayStartUtc.AddHours(18) });
        db.CalendarEvents.Add(new CalendarEvent { Title = "Birthday", AllDay = true, StartsAt = Clock.TodayStartUtc,
            EndsAt = Clock.TodayEndUtc });
        await db.SaveChangesAsync();
        var args = JsonSerializer.SerializeToElement(new { });
        var preview = await actions.ProposeAsync("propose_lighten_today", args, Clock, default);
        Assert.Equal(2, preview.Details.Length);
        Assert.Contains(preview.Details, d => d.Contains("Sort receipts"));
        Assert.Contains(preview.Details, d => d.Contains("15:00") && d.Contains("Guitar practice"));
        flexible.IsPriority = true; await db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(preview.Token, Clock, default))).StatusCode);
        Assert.Empty(db.ScheduleOverrides);
        flexible.IsPriority = false; await db.SaveChangesAsync();
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.Equal(200, Status(await actions.ConfirmAsync(preview.Token, Clock, default)));
        Assert.True(Assert.Single(db.ScheduleOverrides).RestInstead);
        Assert.Equal(Clock.Today.AddDays(1), flexible.PlannedFor);
        Assert.Equal(3, db.TodoItems.Count(t => t.PlannedFor == Clock.Today));
        Assert.Single(await RoutineRest.BlocksForDayAsync(db, Clock.Today), b => b.Activity == RoutineRest.Label);
        Assert.Contains(await RoutineRest.BlocksForDayAsync(db, Clock.Today.AddDays(7)), b => b.Activity == "Guitar practice");
        Assert.Equal(["Birthday", "Fixed event"], await db.CalendarEvents.OrderBy(e => e.Title).Select(e => e.Title).ToArrayAsync());
    }
}
