using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatDayOverviewTests
{
    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class NoNetwork : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected outbound request");
    }

    private static Task<object> Read(AppDbContext db, ClientClock clock) =>
        ChatDayOverview.ReadAsync(db, clock, new NoNetwork(), new ConfigurationBuilder().Build(), default);

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    private static void SaveBrief(AppDbContext db, WorkBriefResult brief) => db.AppSecrets.Add(new() {
        Key = DailyBriefRefresh.StorageKey, Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null)))
    });

    [Fact]
    public async Task Lighter_plan_and_saved_links_are_visible_after_a_new_chat_without_regenerating_the_brief()
    {
        await using var db = Database();
        var day = WorkBriefGenerator.Today;
        var clock = new ClientClock(0) { UtcNow = day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc) };
        SaveBrief(db, new WorkBriefResult(day, null, [], [], []) {
            Personal = new([], [new("Sort receipts", day, "planned")], [], [], null, null, ["todos"])
        });
        db.LightDays.Add(new() { Date = day, Mode = "sick" });
        db.TodoItems.Add(new() { Title = "Sort receipts", PlannedFor = day.AddDays(1) });
        await db.SaveChangesAsync();
        var location = WorkTrackedLinks.Location("https://team.slack.com/archives/C123/p1760000000000000")!;
        await WorkTrackedLinks.SaveAsync(location, "Design decision", Guid.NewGuid(), db, default);

        var overview = Json(await Read(db, clock));
        Assert.Equal("sick", overview.GetProperty("lightDayMode").GetString());
        var link = Assert.Single(overview.GetProperty("workBrief").GetProperty("trackedLinks").EnumerateArray());
        Assert.Equal("Design decision", link.GetProperty("title").GetString());
        var visible = await WorkBriefEndpoints.ReadLatestAsync(db, new NoNetwork(), new ConfigurationBuilder().Build(), default);
        Assert.Empty(visible!.Personal!.Todos);
        Assert.DoesNotContain("todos", visible.Personal.Truncated);
        Assert.Null(visible.First);
    }

    private sealed class SlowTracker : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task Tracker_timeout_suppresses_unverified_first_work_and_preserves_unrelated_followups()
    {
        await using var db = Database();
        var mail = new BriefSource("Gmail · Request", "https://mail.google.com/mail/u/0/#all/abc");
        var tracked = new BriefItem("work", "Investigate slow import", "Tracker action", [mail])
            { TrackerReferences = ["team/repo#7"], DirectRequestKind = "deliverable" };
        var reply = new BriefItem("reply", "Send the agreed draft", "Independent email reply", [mail])
            { DirectRequestKind = "reply" };
        SaveBrief(db, new(WorkBriefGenerator.Today, tracked, [reply], [], []));
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["WORK_GITHUB_REPOS"] = "team/repo", ["WORK_GITHUB_TOKEN"] = "test-token"
        }).Build();

        var result = await WorkBriefEndpoints.ReadLatestAsync(db, new SlowTracker(), config, default,
            TimeSpan.FromMilliseconds(20));
        Assert.Equal(reply.Title, result!.First?.Title);
        Assert.Empty(result.Owe);
        Assert.Contains(result.Warnings, warning => warning.Contains("timed out"));
    }

    [Fact]
    public async Task Uses_the_visible_priority_after_agent_claims_and_current_writing_minutes_in_one_read()
    {
        await using var db = Database();
        var now = DateTime.UtcNow;
        var clock = new ClientClock(0) { UtcNow = now };
        var mail = new BriefSource("Gmail · Request", "https://mail.google.com/mail/#all/abc");
        var first = new BriefItem("work", "Investigate slow import", "Existing request", [mail]) { DirectRequestKind = "deliverable" };
        var next = new BriefItem("followup", "Reply to the design review", "A response is due", [mail])
            { DirectRequestKind = "reply" };
        SaveBrief(db, new(WorkBriefGenerator.Today, first, [next], [], []) { WorkRefreshedAt = now.AddHours(-2), RefreshedAt = now });
        var writing = new Habit { Name = "Writing", TracksTime = true };
        db.Habits.AddRange(writing, new Habit { Name = "Guitar" });
        db.HabitLogs.AddRange(new HabitLog { Habit = writing, Date = clock.Today, Minutes = 17, Completed = true },
            new HabitLog { Habit = writing, Date = clock.Today.AddDays(-1), Minutes = 50 });
        var todo = new TodoItem { Title = "Renew card", PlannedFor = clock.Today };
        db.TodoItems.Add(todo);
        db.DailyTodos.Add(new() { Title = "Post letter", Date = clock.Today });
        db.SkillGoals.Add(new() { Habit = writing, Title = "Finish essay", Placement = "focus" });
        await db.SaveChangesAsync();

        var initial = Json(await Read(db, clock));
        Assert.Equal(first.Title, initial.GetProperty("workBrief").GetProperty("firstWorkBlock").GetProperty("title").GetString());
        var claim = await AgentLogStore.RecordAsync(db, new(Guid.NewGuid(), Guid.NewGuid(), first.Title, "Agent", "started",
            null, now, "Working on it"), default);
        Assert.Equal(204, claim.StatusCode);
        var log = await db.HabitLogs.SingleAsync(l => l.Date == clock.Today);
        log.Minutes += 8;
        todo.CompletedAt = now;
        await db.SaveChangesAsync();

        var latest = Json(await Read(db, clock));
        var work = latest.GetProperty("workBrief");
        Assert.Equal(next.Title, work.GetProperty("firstWorkBlock").GetProperty("title").GetString());
        Assert.Equal(first.Title, work.GetProperty("inProgress")[0].GetProperty("title").GetString());
        var habits = latest.GetProperty("habitsToday").EnumerateArray()
            .ToDictionary(h => h.GetProperty("name").GetString()!, h => h.GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(25, habits["Writing"]);
        Assert.Equal(0, habits["Guitar"]);
        Assert.Empty(latest.GetProperty("openTodos").EnumerateArray());
        Assert.Equal("Post letter", latest.GetProperty("checklist")[0].GetProperty("title").GetString());
        Assert.Equal("Finish essay", latest.GetProperty("focusedGoals")[0].GetProperty("title").GetString());
        Assert.DoesNotContain(mail.Url, latest.GetRawText());
    }

    [Fact]
    public async Task Uses_client_day_for_logs_and_does_not_apply_schedule_or_calendar_migrations_during_reads()
    {
        await using var db = Database();
        var clock = new ClientClock(-120) { UtcNow = new DateTime(2026, 12, 14, 23, 30, 0, DateTimeKind.Utc) };
        var writing = new Habit { Name = "Writing" };
        db.HabitLogs.Add(new() { Habit = writing, Date = clock.Today.AddDays(-1), Minutes = 45 });
        db.AppSecrets.AddRange(new AppSecret { Key = "google.ics", Value = SecretCrypto.Encrypt("https://example.test/secret") },
            new AppSecret { Key = "schedule.revertOn", Value = "2026-12-14" },
            new AppSecret { Key = "schedule.default", Value = "## Tuesday\n| 12:00 | 30 min | Rehearsal |" });
        db.ScheduleBlocks.Add(new() { Activity = "Temporary routine", Day = DayOfWeek.Tuesday, StartMinutes = 90 });
        SaveBrief(db, new(new DateOnly(2026, 12, 13), new("old", "Yesterday priority", "Known at the time", []), [], [], []));
        await db.SaveChangesAsync();

        var overview = Json(await Read(db, clock));
        Assert.Equal("2026-12-15", overview.GetProperty("dashboardDate").GetString());
        Assert.Equal(120, overview.GetProperty("utcOffsetMinutes").GetInt32());
        Assert.Equal(0, overview.GetProperty("habitsToday")[0].GetProperty("loggedMinutes").GetInt32());
        Assert.True(overview.GetProperty("workBrief").GetProperty("stale").GetBoolean());
        Assert.Equal("Rehearsal", overview.GetProperty("routine")[0].GetProperty("activity").GetString());
        Assert.NotEmpty(overview.GetProperty("personalCalendar").GetProperty("notice").GetString()!);
        Assert.Equal("Temporary routine", (await db.ScheduleBlocks.SingleAsync()).Activity);
        Assert.True(await db.AppSecrets.AnyAsync(s => s.Key == "schedule.revertOn"));
        Assert.True(await db.AppSecrets.AnyAsync(s => s.Key == "google.ics"));
        Assert.False(await db.AppSecrets.AnyAsync(s => s.Key == "google.calendars"));
    }
}
