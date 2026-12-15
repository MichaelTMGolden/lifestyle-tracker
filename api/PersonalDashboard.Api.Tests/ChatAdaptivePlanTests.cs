using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatAdaptivePlanTests
{
    private static readonly ClientClock Clock = new(0) { UtcNow = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc) };

    private sealed class Offline : IHttpClientFactory, IWorkTokenSource
    {
        public HttpClient CreateClient(string name) => throw new Exception("Planning must not call a model or another provider.");
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            throw new Exception("Planning must reuse the live calendar read.");
    }

    private static async Task<JsonElement> ReadAsync(SavedPlan plan, ClientClock? clock = null,
        Action<AppDbContext>? arrange = null)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.AppSecrets.Add(new() { Key = $"day-plan.v1.{Clock.Today:yyyy-MM-dd}",
            Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(plan)) });
        if (plan.Feedback.Count > 0) db.AppSecrets.Add(new() { Key = "day-suggestions.feedback.v1",
            Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(plan.Feedback)) });
        db.TodoItems.AddRange(
            new() { Id = 1, Title = "Collect parcel", PlannedFor = Clock.Today },
            new() { Id = 2, Title = "Sort receipts", PlannedFor = Clock.Today });
        db.Habits.Add(new() { Id = 3, Name = "Guitar", TracksTime = true });
        db.ScheduleBlocks.AddRange(
            new() { Day = Clock.DayOfWeek, StartMinutes = 540, Activity = "Private time", Protected = true },
            new() { Day = Clock.DayOfWeek, StartMinutes = 570, Activity = "Template block" },
            new() { Day = Clock.DayOfWeek, StartMinutes = 720, Activity = RoutineRest.Label, DurationMinutes = 30 });
        arrange?.Invoke(db);
        await db.SaveChangesAsync();
        var offline = new Offline();
        var reads = 0;
        Task<WorkCalendarDay> Meetings(DateOnly day, CancellationToken ct)
        {
            reads++;
            return Task.FromResult(new WorkCalendarDay([new("Team huddle", "2026-12-11T10:30:00Z",
                "2026-12-11T11:00:00Z", false, true, false, "internal-meeting-id", "")], false));
        }
        var result = await ChatDayOverview.ReadAsync(db, clock ?? Clock, offline, new ConfigurationBuilder().Build(),
            default, Meetings, offline);
        Assert.Equal(1, reads);
        Assert.False(db.ChangeTracker.HasChanges());
        return JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task Reuses_live_meetings_and_keeps_flexible_routine_out_of_the_adaptive_window()
    {
        var data = await ReadAsync(new(Clock.Today) {
            Pins = ["task-1"], Deferred = ["task-2"], ShortUntil = Clock.UtcNow.AddMinutes(10)
        });
        var window = data.GetProperty("planningWindow");
        Assert.Empty(window.GetProperty("current").EnumerateArray());
        Assert.DoesNotContain("Template block", data.GetRawText());
        Assert.Contains(RoutineRest.Label, window.GetRawText());
        Assert.Equal(30, window.GetProperty("minutesUntilNextKnownBoundary").GetInt32());
        var plan = data.GetProperty("adaptivePlan");
        Assert.True(plan.GetProperty("short").GetBoolean());
        Assert.Equal(10, plan.GetProperty("availableMinutes").GetInt32());
        Assert.Equal("Guitar", plan.GetProperty("current").GetProperty("title").GetString());
        Assert.Equal(10, plan.GetProperty("current").GetProperty("minutes").GetInt32());
        Assert.Contains("Collect parcel", plan.GetProperty("pinned").GetRawText());
        Assert.Contains("Sort receipts", plan.GetProperty("setAside").GetRawText());
        Assert.DoesNotContain("task-1", plan.GetRawText());
    }

    [Theory]
    [InlineData(9, 15, "Private time")]
    [InlineData(10, 40, "Team huddle")]
    public async Task A_commitment_keeps_the_next_idea_without_claiming_an_immediate_opening(int hour, int minute, string title)
    {
        var clock = Clock with { UtcNow = Clock.UtcNow.Date.AddHours(hour).AddMinutes(minute) };
        var data = await ReadAsync(new(Clock.Today) { Selected = "task-1", Deferred = ["task-2"] }, clock);
        Assert.Equal(title, data.GetProperty("planningWindow").GetProperty("current")[0].GetProperty("title").GetString());
        var plan = data.GetProperty("adaptivePlan");
        Assert.Equal(0, plan.GetProperty("availableMinutes").GetInt32());
        var suggestion = plan.GetProperty("current");
        Assert.Equal("Collect parcel", suggestion.GetProperty("title").GetString());
        Assert.True(suggestion.GetProperty("selected").GetBoolean());
        Assert.False(suggestion.GetProperty("fits").GetBoolean());
        Assert.DoesNotContain("Sort receipts", plan.GetProperty("later").GetRawText());
        Assert.DoesNotContain("Template block", data.GetRawText());
    }

    [Fact]
    public async Task Optional_backlog_starter_stays_separate_from_deadlines_and_uses_no_private_notes()
    {
        var data = await ReadAsync(new(Clock.Today) { Selected = "backlog-4" }, arrange: db =>
            db.TodoItems.Add(new() { Id = 4, Title = "Organise personal email", CreatedAt = Clock.UtcNow.AddDays(-42),
                Notes = "private password reminder" }));
        var plan = data.GetProperty("adaptivePlan");
        var suggestion = plan.GetProperty("current");
        Assert.Equal("backlog", suggestion.GetProperty("kind").GetString());
        Assert.Equal("Organise personal email", suggestion.GetProperty("title").GetString());
        Assert.Contains("Long-term", suggestion.GetProperty("detail").GetString());
        Assert.Contains("sender", suggestion.GetProperty("reason").GetString());
        Assert.False(suggestion.GetProperty("urgent").GetBoolean());
        Assert.False(suggestion.GetProperty("checkIn").GetBoolean());
        Assert.False(plan.GetProperty("gentle").GetBoolean());
        Assert.DoesNotContain("Organise personal email", data.GetProperty("day").GetProperty("openTodos").GetRawText());
        Assert.DoesNotContain("private password reminder", data.GetRawText());
        Assert.DoesNotContain("backlog-4", data.GetRawText());
    }

    [Fact]
    public async Task Backlog_titles_are_masked_in_recommendations_and_pin_lists()
    {
        var data = await ReadAsync(new(Clock.Today) { Selected = "backlog-4", Pins = ["backlog-4"] }, arrange: db =>
            db.TodoItems.Add(new() { Id = 4, Title = "Organise email person@example.org" }));
        var plan = data.GetProperty("adaptivePlan");
        Assert.Contains("Organise email", plan.GetProperty("current").GetProperty("title").GetString());
        Assert.Contains("Organise email", plan.GetProperty("pinned").GetRawText());
        Assert.DoesNotContain("person@example.org", data.GetRawText());
    }

    [Fact]
    public async Task Busy_day_still_offers_one_eligible_backlog_task_without_recommending_a_snoozed_one()
    {
        var data = await ReadAsync(new(Clock.Today) { Deferred = ["backlog-5"] }, arrange: db => {
            for (var i = 0; i < 10; i++)
                db.TodoItems.Add(new() { Id = 20 + i, Title = $"Task {i}", PlannedFor = Clock.Today });
            db.TodoItems.AddRange(
                new() { Id = 4, Title = "Sort holiday photos" },
                new() { Id = 5, Title = "Research a trip" });
        });
        var plan = data.GetProperty("adaptivePlan");
        var later = plan.GetProperty("later").EnumerateArray().ToArray();
        var option = Assert.Single(later, item => item.GetProperty("kind").GetString() == "backlog");
        Assert.Equal("Sort holiday photos", option.GetProperty("title").GetString());
        Assert.DoesNotContain("Research a trip", plan.GetProperty("current").GetRawText());
        Assert.Contains("Research a trip", plan.GetProperty("setAside").GetRawText());
    }

    [Fact]
    public async Task Earlier_feedback_prompts_a_check_in_and_keeps_snoozed_ideas_out_of_alternatives()
    {
        var data = await ReadAsync(new(Clock.Today) {
            Selected = "task-1",
            Feedback = new() {
                ["task-1"] = new(Clock.Today.AddDays(-1), 2),
                ["task-2"] = new(Clock.Today.AddDays(-2), 1, Clock.Today.AddDays(5))
            }
        });
        var plan = data.GetProperty("adaptivePlan");
        Assert.True(plan.GetProperty("current").GetProperty("checkIn").GetBoolean());
        Assert.Equal("Collect parcel", plan.GetProperty("current").GetProperty("title").GetString());
        Assert.DoesNotContain("Sort receipts", plan.GetProperty("later").GetRawText());
        Assert.Contains("Sort receipts", plan.GetProperty("setAside").GetRawText());
        Assert.DoesNotContain("daysSkipped", data.GetRawText());
    }

    [Fact]
    public async Task Light_day_and_call_constraints_are_visible_without_a_new_ranking()
    {
        var data = await ReadAsync(new(Clock.Today) {
            Pins = ["task-1"], Lighter = true, BusyUntil = Clock.UtcNow.AddMinutes(15)
        });
        var plan = data.GetProperty("adaptivePlan");
        Assert.True(plan.GetProperty("lighter").GetBoolean());
        Assert.Equal("10:15", plan.GetProperty("busyUntilLocal").GetString());
        Assert.Equal(0, plan.GetProperty("availableMinutes").GetInt32());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("current").ValueKind);
        Assert.Contains("Guitar", plan.GetProperty("setAside").GetRawText());
        Assert.Contains("Collect parcel", plan.GetProperty("later").GetRawText());
    }
}
