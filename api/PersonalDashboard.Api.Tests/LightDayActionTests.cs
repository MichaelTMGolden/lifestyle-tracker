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

public sealed class LightDayActionTests : IDisposable
{
    static readonly ClientClock Clock = new(0) { UtcNow = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc) };
    readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    readonly ChatActions actions;
    public LightDayActionTests() => actions = new(db, new EphemeralDataProtectionProvider());

    [Fact]
    public async Task Travel_window_moves_only_eligible_plan_work_and_scopes_recurring_overrides_by_occurrence()
    {
        var start = Clock.Today.AddDays(1);
        var end = start.AddDays(7);
        var scheduled = new TodoItem { Title = "Sort photos", PlannedFor = start };
        var other = new TodoItem { Title = "Sort receipts", PlannedFor = end };
        var completed = new TodoItem { Title = "Returned coat", PlannedFor = start, CompletedAt = Clock.UtcNow };
        var daily = new DailyTodo { Title = "Collect prescription", Date = start };
        var music = new ScheduleBlock { Day = start.DayOfWeek, Activity = "Guitar scales", Category = ScheduleCategory.Music,
            StartMinutes = 10 * 60, DurationMinutes = 35 };
        db.TodoItems.AddRange(scheduled, other, completed);
        db.DailyTodos.Add(daily);
        db.ScheduleBlocks.Add(music);
        await db.SaveChangesAsync();
        var preview = await actions.ProposeLightDayAsync("travel", start, end, Clock, default);
        Assert.Equal(4, preview.Details.Length);
        Assert.Empty(db.LightDays);
        Assert.Empty(db.ScheduleOverrides);
        Assert.Equal(start, scheduled.PlannedFor);

        await actions.ConfirmAsync(preview.Token, Clock, default);
        await actions.ConfirmAsync(preview.Token, Clock, default);
        Assert.Single(db.AppliedRequests);
        Assert.Equal(end.AddDays(1), scheduled.PlannedFor);
        Assert.Equal(end.AddDays(1), other.PlannedFor);
        Assert.Equal(start, completed.PlannedFor);
        Assert.Equal(start, daily.Date);
        Assert.Equal("Guitar scales", music.Activity);
        Assert.Equal(2, db.ScheduleOverrides.Count());
        Assert.Equal(8, db.LightDays.Count(d => d.Mode == "travel"));
        Assert.Equal("travel", await LightDayPlan.ReadModeAsync(db, start, default));
        Assert.Null(await LightDayPlan.ReadModeAsync(db, end.AddDays(1), default));
        Assert.Equal(RoutineRest.Label, (await RoutineRest.BlocksForDayAsync(db, end)).Single().Activity);
        Assert.Equal("Guitar scales", (await RoutineRest.BlocksForDayAsync(db, end.AddDays(7))).Single().Activity);
    }

    [Fact]
    public async Task Deferred_tasks_skip_existing_light_days_and_a_new_light_destination_invalidates_the_preview()
    {
        var tomorrow = Clock.Today.AddDays(1);
        var originalDestination = tomorrow.AddDays(2);
        var later = new TodoItem { Title = "Clear inbox", PlannedFor = Clock.Today };
        db.TodoItems.Add(later);
        db.LightDays.AddRange(new LightDay { Date = tomorrow, Mode = "travel" }, new LightDay { Date = tomorrow.AddDays(1), Mode = "travel" });
        await db.SaveChangesAsync();
        var preview = await actions.ProposeLightDayAsync("sick", Clock.Today, Clock.Today, Clock, default);
        Assert.Contains(preview.Details, d => d.Contains($"→ {originalDestination:ddd d MMM}"));
        var extension = await actions.ProposeLightDayAsync("travel", originalDestination, originalDestination, Clock, default);
        await actions.ConfirmAsync(extension.Token, Clock, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(preview.Token, Clock, default))).StatusCode);
        Assert.Equal(Clock.Today, later.PlannedFor);
        var updated = await actions.ProposeLightDayAsync("sick", Clock.Today, Clock.Today, Clock, default);
        await actions.ConfirmAsync(updated.Token, Clock, default);
        Assert.Equal(originalDestination.AddDays(1), later.PlannedFor);
    }

    [Fact]
    public async Task Empty_plan_still_sets_day_mode_and_competing_preview_cannot_overwrite_it()
    {
        var travel = await actions.ProposeLightDayAsync("travel", Clock.Today, Clock.Today.AddDays(1), Clock, default);
        var sick = await actions.ProposeLightDayAsync("sick", Clock.Today, Clock.Today, Clock, default);
        Assert.Contains(sick.Details, d => d.Contains("no flexible", StringComparison.OrdinalIgnoreCase));
        await actions.ConfirmAsync(sick.Token, Clock, default);
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(travel.Token, Clock, default))).StatusCode);
        Assert.Equal("sick", Assert.Single(db.LightDays).Mode);
        Assert.Null(await LightDayPlan.ReadModeAsync(db, Clock.Today.AddDays(1), default));
    }

    [Fact]
    public async Task Calendar_change_after_preview_preserves_the_original_plan_and_template_revert_is_respected()
    {
        var day = Clock.Today.AddDays(2);
        var block = new ScheduleBlock { Day = day.DayOfWeek, Activity = "Training", Category = ScheduleCategory.Training,
            StartMinutes = 16 * 60, DurationMinutes = 50 };
        var future = new ScheduleBlock { Day = day.AddDays(1).DayOfWeek, Activity = "Temporary block", Category = ScheduleCategory.Training,
            StartMinutes = 12 * 60, DurationMinutes = 50 };
        var todo = new TodoItem { Title = "File papers", PlannedFor = day };
        db.AppSecrets.Add(new() { Key = "schedule.revertOn", Value = day.AddDays(1).ToString("yyyy-MM-dd") });
        db.TodoItems.Add(todo);
        db.ScheduleBlocks.AddRange(block, future);
        await db.SaveChangesAsync();
        var preview = await actions.ProposeLightDayAsync("travel", day, day.AddDays(1), Clock, default);
        Assert.Contains(preview.Details, d => d.Contains("Training"));
        Assert.DoesNotContain(preview.Details, d => d.Contains("Temporary block"));
        var from = Clock.ScheduleInstant(day, 16 * 60);
        db.CalendarEvents.Add(new() { Title = "Booked lesson", StartsAt = from, EndsAt = from.AddHours(1) });
        await db.SaveChangesAsync();
        Assert.Equal(409, (await Assert.ThrowsAsync<ChatException>(() => actions.ConfirmAsync(preview.Token, Clock, default))).StatusCode);
        Assert.Empty(db.LightDays);
        Assert.Empty(db.ScheduleOverrides);
        Assert.Equal(day, todo.PlannedFor);
        Assert.Equal("Booked lesson", Assert.Single(db.CalendarEvents).Title);
    }

    [Fact]
    public async Task Invalid_dates_cannot_be_applied_and_only_a_displayed_subset_is_deferred()
    {
        foreach (var (start, end) in new[] { (-1, 0), (1, 0), (0, 31) })
            Assert.Equal(422, (await Assert.ThrowsAsync<ChatException>(() => actions.ProposeLightDayAsync("sick", Clock.Today.AddDays(start), Clock.Today.AddDays(end), Clock, default))).StatusCode);
        Assert.Empty(db.LightDays);
        for (var i = 0; i < 41; i++) db.TodoItems.Add(new() { Title = $"Task {i}", PlannedFor = Clock.Today });
        await db.SaveChangesAsync();
        var preview = await actions.ProposeLightDayAsync("sick", Clock.Today, Clock.Today, Clock, default);
        Assert.Contains(preview.Details, d => d.Contains("Only the items listed"));
        await actions.ConfirmAsync(preview.Token, Clock, default);
        Assert.Single(db.TodoItems.Where(t => t.PlannedFor == Clock.Today));
        Assert.Equal(40, db.TodoItems.Count(t => t.PlannedFor == Clock.Today.AddDays(1)));
    }

    [Fact]
    public void A_future_calendar_overlap_uses_device_zone_across_a_daylight_saving_change()
    {
        var autumn = new ClientClock(-60) { DeviceZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin"),
            UtcNow = new(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc) };
        var change = new DateOnly(2026, 10, 25);
        Assert.Equal(0, autumn.ScheduleInstant(change, 90).Hour);
        Assert.Equal(1, autumn.ScheduleInstant(change, 90, end: true).Hour);
        Assert.Equal(10, autumn.ScheduleInstant(change.AddDays(2), 10 * 60).Hour);
    }

    public void Dispose() => db.Dispose();
}
