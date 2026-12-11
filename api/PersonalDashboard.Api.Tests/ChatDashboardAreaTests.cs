using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatDashboardAreaTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly ClientClock clock = new(-120) { UtcNow = new DateTime(2026, 12, 10, 23, 30, 0, DateTimeKind.Utc) };
    public void Dispose() => db.Dispose();

    private async Task<JsonElement> Read(string area, string? query = null, string? from = null, string? to = null, int? offset = null)
    {
        var input = JsonSerializer.SerializeToElement(new { area, query, from, to, offset });
        return JsonSerializer.SerializeToElement(await ChatDashboardArea.ReadAsync(db, clock, input, default), JsonSerializerOptions.Web);
    }

    [Fact]
    public async Task Exact_habit_totals_include_zero_and_use_the_devices_local_date()
    {
        var writing = new Habit { Name = "Writing", TracksTime = true };
        var songwriting = new Habit { Name = "Songwriting", TracksTime = true };
        db.AddRange(writing, songwriting);
        await db.SaveChangesAsync();
        db.AddRange(new HabitLog { HabitId = writing.Id, Date = clock.Today, Minutes = 18, Completed = true },
            new HabitLog { HabitId = writing.Id, Date = clock.Today.AddDays(-1), Minutes = 9, Completed = true });
        await db.SaveChangesAsync();

        var today = await Read("habits", "WRITING");
        Assert.Equal("2026-12-11", today.GetProperty("from").GetString());
        var rows = today.GetProperty("data").GetProperty("items");
        Assert.Equal("Writing", rows[0].GetProperty("name").GetString());
        Assert.Equal(18, rows[0].GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(27, rows[0].GetProperty("lifetimeMinutes").GetInt32());
        Assert.Equal(0, rows[1].GetProperty("loggedMinutes").GetInt32());

        var period = await Read("habits", "Writing", "2026-12-10", "2026-12-11");
        Assert.Equal(27, period.GetProperty("data").GetProperty("items")[0].GetProperty("loggedMinutes").GetInt32());
    }

    [Fact]
    public async Task Goal_backlog_can_be_paged_and_searched_without_leaking_other_areas()
    {
        var habit = new Habit { Name = "Guitar" };
        db.Add(habit);
        await db.SaveChangesAsync();
        for (int i = 0; i < 32; i++)
            db.SkillGoals.Add(new SkillGoal { HabitId = habit.Id, Title = $"Piece {i:00}", Placement = i == 31 ? "focus" : "backlog" });
        db.DayNotes.Add(new DayNote { Date = clock.Today, Note = "private check-in" });
        await db.SaveChangesAsync();
        var page = (await Read("goals", "backlog")).GetProperty("data");
        Assert.True(page.GetProperty("truncated").GetBoolean());
        var second = (await Read("goals", "backlog", offset: page.GetProperty("nextOffset").GetInt32())).GetProperty("data");
        Assert.False(second.GetProperty("truncated").GetBoolean());
        Assert.Equal(7, second.GetProperty("items").GetArrayLength());
        var match = (await Read("goals", "Piece 30")).GetProperty("data");
        Assert.Equal("Piece 30", Assert.Single(match.GetProperty("items").EnumerateArray()).GetProperty("title").GetString());
        Assert.DoesNotContain("private check-in", match.GetRawText());
    }

    [Fact]
    public async Task Saved_connection_evidence_omits_keys_grants_account_names_and_pending_records()
    {
        db.AddRange(new WorkBriefConnection { Source = "gmail", Ciphertext = "raw-grant" },
            new WorkBriefConnection { Source = "pending:calendar", Ciphertext = "raw-pending" },
            new AppSecret { Key = "WORK_KEY", Value = "raw-secret" },
            new DataSource { Kind = SourceKind.Garmin, Name = "Private identity", LastSyncedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var connections = (await Read("connections")).GetProperty("data");
        Assert.Equal("gmail", Assert.Single(connections.GetProperty("savedWorkGrants").EnumerateArray()).GetString());
        Assert.Single(connections.GetProperty("lastImportedByProvider").EnumerateArray());
        var payload = connections.GetRawText();
        Assert.DoesNotContain("raw-", payload);
        Assert.DoesNotContain("WORK_KEY", payload);
        Assert.DoesNotContain("Private identity", payload);
        Assert.DoesNotContain("pending", payload);
    }

    [Fact]
    public async Task Health_readings_use_real_daily_observations_and_last_measurement()
    {
        var real = new DataSource { Kind = SourceKind.Garmin, Name = "device" };
        var sample = new DataSource { Kind = SourceKind.Garmin, Name = "watch (sample)" };
        db.AddRange(real, sample);
        await db.SaveChangesAsync();
        var noon = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
        db.AddRange(new MetricSample { DataSourceId = real.Id, MetricKey = "steps", Value = 10, RecordedAt = noon },
            new MetricSample { DataSourceId = real.Id, MetricKey = "steps", Value = 20, RecordedAt = noon.AddHours(1) },
            new MetricSample { DataSourceId = sample.Id, MetricKey = "steps", Value = 9999, RecordedAt = noon.AddHours(2) });
        await db.SaveChangesAsync();
        var health = await Read("health", "steps", "2026-12-11");
        var readings = health.GetProperty("data").GetProperty("dailyReadings").GetProperty("items");
        Assert.Equal(20, Assert.Single(readings.EnumerateArray()).GetProperty("value").GetDouble());
    }

    [Fact]
    public async Task Practise_progress_uses_saved_instrument_scores_without_opaque_session_payloads()
    {
        db.Add(new PractiseSession { ExternalId = "provider-only", Instrument = "voice", Area = "pitch_ear",
            Activity = "matches", DurationMinutes = 21, Value = 5, HigherIsBetter = false, Display = "5 cents",
            RecordedOn = clock.Today, RecordedAt = clock.UtcNow, MetricsJson = "private metrics blob" });
        await db.SaveChangesAsync();

        var data = (await Read("practise_progress", "Singing")).GetProperty("data");
        Assert.Equal(21, data.GetProperty("totals").GetProperty("minutes").GetInt32());
        Assert.Equal("5 cents", data.GetProperty("skills").GetProperty("items")[0].GetProperty("latestDisplay").GetString());
        Assert.DoesNotContain("provider-only", data.GetRawText());
        Assert.DoesNotContain("private metrics blob", data.GetRawText());
    }

    [Fact]
    public async Task Inbox_dates_match_plan_west_of_utc_and_include_open_tasks_with_future_due_dates()
    {
        var west = new ClientClock(480) { UtcNow = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc) };
        var midnight = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        db.AddRange(new TodoItem { Title = "Due today", DueAt = midnight },
            new TodoItem { Title = "Due tomorrow", DueAt = midnight.AddDays(1) },
            new TodoItem { Title = "Overdue", DueAt = midnight.AddDays(-1) });
        await db.SaveChangesAsync();
        async Task<string[]> Titles(string? from)
        {
            var input = JsonSerializer.SerializeToElement(new { area = "tasks", query = "inbox", from, to = from, offset = 0 });
            var result = JsonSerializer.SerializeToElement(await ChatDashboardArea.ReadAsync(db, west, input, default), JsonSerializerOptions.Web);
            return result.GetProperty("data").GetProperty("items").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToArray();
        }
        Assert.Equal(new[] { "Due today", "Due tomorrow" }, await Titles(null));
        Assert.Equal(new[] { "Due today" }, await Titles("2026-12-11"));
    }

    [Fact]
    public async Task Hour_goal_includes_archived_feeders_and_obeys_its_own_start_date()
    {
        var retired = new Habit { Name = "Retired practice", Archived = true };
        var other = new Habit { Name = "Unrelated practice" };
        var started = clock.Today.AddDays(-1);
        db.AddRange(retired, other);
        await db.SaveChangesAsync();
        db.AddRange(new Goal { Name = "Additional practice", TargetMinutes = 180, StartDate = started,
                Sources = [new GoalSource { HabitId = retired.Id }] },
            new HabitLog { HabitId = retired.Id, Date = started.AddDays(-1), Minutes = 11 },
            new HabitLog { HabitId = retired.Id, Date = started, Minutes = 13 },
            new HabitLog { HabitId = other.Id, Date = started, Minutes = 17 });
        await db.SaveChangesAsync();
        var data = (await Read("hour_goals", "retired")).GetProperty("data");
        Assert.Equal(13, Assert.Single(data.GetProperty("items").EnumerateArray()).GetProperty("accumulatedMinutes").GetInt32());
    }

    [Fact]
    public async Task Rejects_unknown_areas_and_out_of_bound_ranges()
    {
        Assert.True((await Read("AppSecrets")).TryGetProperty("error", out _));
        Assert.True((await Read("check_in", from: "2020-01-01", to: "2026-12-11")).TryGetProperty("error", out _));
        Assert.True((await Read("calendar", offset: -3)).TryGetProperty("error", out _));
        Assert.True((await Read("routine", from: "12/11/2026")).TryGetProperty("error", out _));
    }
}
