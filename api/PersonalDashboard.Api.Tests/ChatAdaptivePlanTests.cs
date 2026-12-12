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

    private static async Task<JsonElement> ReadAsync(SavedPlan plan)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.AppSecrets.Add(new() { Key = $"day-plan.v1.{Clock.Today:yyyy-MM-dd}",
            Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(plan)) });
        db.TodoItems.AddRange(
            new() { Id = 1, Title = "Collect parcel", PlannedFor = Clock.Today },
            new() { Id = 2, Title = "Sort receipts", PlannedFor = Clock.Today });
        db.Habits.Add(new() { Id = 3, Name = "Guitar", TracksTime = true });
        db.ScheduleBlocks.AddRange(
            new() { Day = Clock.DayOfWeek, StartMinutes = 540, Activity = "Private time", Protected = true },
            new() { Day = Clock.DayOfWeek, StartMinutes = 570, Activity = "Template block" },
            new() { Day = Clock.DayOfWeek, StartMinutes = 720, Activity = RoutineRest.Label, DurationMinutes = 30 });
        await db.SaveChangesAsync();
        var offline = new Offline();
        var reads = 0;
        Task<WorkCalendarDay> Meetings(DateOnly day, CancellationToken ct)
        {
            reads++;
            return Task.FromResult(new WorkCalendarDay([new("Team huddle", "2026-12-11T10:30:00Z",
                "2026-12-11T11:00:00Z", false, true, false, "internal-meeting-id", "")], false));
        }
        var result = await ChatDayOverview.ReadAsync(db, Clock, offline, new ConfigurationBuilder().Build(),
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
        Assert.DoesNotContain("Template block", window.GetRawText());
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
