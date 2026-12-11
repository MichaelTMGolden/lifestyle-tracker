using System.Text.Json;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class PersonalBriefTests
{
    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["PERSONAL_GOOGLE_ACCOUNT"] = "home@example.test",
            ["SHARED_WORK_CALENDAR_ID"] = "work@example.test" }).Build();

    [Fact]
    public async Task Isolates_personal_feeds_and_uses_Dublin_days_for_timed_events_and_bare_dates_for_all_day()
    {
        await using var db = Database();
        var day = new DateOnly(2026, 6, 15);
        var midnight = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        var feeds = new GoogleFeed[] {
            new("11111111", "Calendar 1", "https://calendar.google.com/calendar/ical/home%40example.test/private/basic.ics"),
            new("22222222", "Personal", "https://calendar.google.com/calendar/ical/work%40example.test/private/basic.ics"),
            new("33333333", "Calendar 3", "https://example.test/unknown.ics") };
        db.AppSecrets.Add(new() { Key = "google.calendars", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(feeds)) });
        var source = new DataSource { Kind = SourceKind.GoogleCalendar, Name = "Google Calendar", LastSyncedAt = midnight };
        db.DataSources.Add(source);
        void Event(string feed, string title, DateTimeOffset start, DateTimeOffset end, bool allDay = false) =>
            db.CalendarEvents.Add(new() { DataSource = source, ExternalId = feed + ":event", Title = title,
                StartsAt = start, EndsAt = end, AllDay = allDay });
        Event("11111111", "Personal at 00:15 Dublin", midnight.AddMinutes(-45), midnight.AddMinutes(-15));
        Event("11111111", "Today", midnight, midnight.AddDays(1), true);
        Event("11111111", "Yesterday", midnight.AddDays(-1), midnight, true);
        Event("11111111", "Zero-duration at midnight Dublin", midnight.AddHours(-1), midnight.AddHours(-1));
        Event("11111111", "Tomorrow in Dublin", midnight.AddHours(23), midnight.AddHours(24));
        Event("22222222", "Work", midnight, midnight.AddHours(1));
        Event("33333333", "Unclassified", midnight, midnight.AddHours(1));
        await db.SaveChangesAsync();

        var brief = await PersonalBrief.ReadAsync(db, Config(), day, default);
        Assert.Equal(["Today", "Zero-duration at midnight Dublin", "Personal at 00:15 Dublin"],
            brief.Calendar.Select(e => e.Title));
        Assert.Equal(midnight, brief.CalendarSyncedAt);
        Assert.Null(brief.CalendarNotice);
    }

    [Fact]
    public async Task Rereads_only_personal_feeds_including_spanning_events_and_falls_back_only_for_a_failed_feed()
    {
        await using var db = Database();
        var day = new DateOnly(2026, 6, 15);
        var midnight = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        GoogleFeed[] feeds = [
            new("11111111", "Personal", "https://example.test/fresh"),
            new("22222222", "Personal shared", "https://example.test/failing"),
            new("33333333", "Work", "https://example.test/work") ];
        db.AppSecrets.Add(new() { Key = "google.calendars", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(feeds)) });
        var source = new DataSource { Kind = SourceKind.GoogleCalendar, Name = "Google Calendar", LastSyncedAt = midnight };
        db.DataSources.Add(source);
        foreach (var feed in feeds)
            db.CalendarEvents.Add(new() { DataSource = source, ExternalId = feed.Id + ":cached", Title = "Old " + feed.Label,
                StartsAt = midnight, EndsAt = midnight.AddHours(1) });
        await db.SaveChangesAsync();
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            PRODID:-//Dashboard//Test//EN
            BEGIN:VEVENT
            UID:overnight
            DTSTART:20260614T214500Z
            DTEND:20260615T013000Z
            SUMMARY:Overnight
            END:VEVENT
            BEGIN:VEVENT
            UID:holidays
            DTSTART;VALUE=DATE:20260601
            DTEND;VALUE=DATE:20260620
            SUMMARY:Holiday
            END:VEVENT
            BEGIN:VEVENT
            UID:recurring
            DTSTART:20260601T140000Z
            DTEND:20260601T150000Z
            RRULE:FREQ=WEEKLY
            SUMMARY:Recurring
            END:VEVENT
            BEGIN:VEVENT
            UID:tomorrow
            DTSTART:20260615T230000Z
            DTEND:20260616T003000Z
            SUMMARY:Tomorrow
            END:VEVENT
            END:VCALENDAR
            """;
        var client = new FeedClient(ics);
        var before = DateTimeOffset.UtcNow;
        var brief = await PersonalBrief.ReadAsync(db, Config(), day, default, client);
        Assert.Equal(["/failing", "/fresh"], client.Paths.Order().ToArray());
        Assert.Equal(["Holiday", "Overnight", "Old Personal shared", "Recurring"], brief.Calendar.Select(e => e.Title));
        Assert.InRange(brief.CalendarSyncedAt!.Value, before, DateTimeOffset.UtcNow);
        Assert.Contains("1 of 2", brief.CalendarNotice);
        Assert.DoesNotContain("example.test", brief.CalendarNotice);
    }

    private sealed class FeedClient(string ics) : HttpMessageHandler, IHttpClientFactory
    {
        public readonly System.Collections.Concurrent.ConcurrentBag<string> Paths = [];
        public HttpClient CreateClient(string name) { Assert.Equal("WorkBriefHttp", name); return new(this, false); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            return Task.FromResult(path == "/fresh" ? new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(ics) } : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    [Fact]
    public async Task Includes_open_tasks_active_focused_goals_and_last_seven_days_of_actual_activity()
    {
        await using var db = Database();
        var day = new DateOnly(2026, 12, 12);
        var date = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        db.TodoItems.AddRange(new TodoItem { Title = "Overdue", DueAt = date.AddDays(-1) },
            new TodoItem { Title = "Later", DueAt = date.AddDays(1) },
            new TodoItem { Title = "Planned today", PlannedFor = day, DueAt = date.AddDays(1) },
            new TodoItem { Title = "Done", DueAt = date, CompletedAt = date });
        db.DailyTodos.AddRange(new DailyTodo { Title = "Checklist today", Date = day },
            new DailyTodo { Title = "Old checklist", Date = day.AddDays(-1) });
        var guitar = new Habit { Name = "Guitar" };
        var archived = new Habit { Name = "Archived", Archived = true };
        db.SkillGoals.AddRange(new SkillGoal { Habit = guitar, Title = "Picking course", Placement = "focus" },
            new SkillGoal { Habit = guitar, Title = "Later", Placement = "backlog" },
            new SkillGoal { Habit = archived, Title = "Archived goal", Placement = "focus" });
        db.HabitLogs.AddRange(new HabitLog { Habit = guitar, Date = day.AddDays(-6), Minutes = 12 },
            new HabitLog { Habit = guitar, Date = day, Completed = true },
            new HabitLog { Habit = guitar, Date = day.AddDays(-7), Minutes = 5 },
            new HabitLog { Habit = guitar, Date = day.AddDays(1), Minutes = 9 },
            new HabitLog { Habit = archived, Date = day, Completed = true });
        await db.SaveChangesAsync();

        var brief = await PersonalBrief.ReadAsync(db, Config(), day, default);
        Assert.Empty(brief.Calendar);
        Assert.NotNull(brief.CalendarNotice);
        Assert.Equal([new PersonalBriefTodo("Planned today", day, "planned"),
            new PersonalBriefTodo("Checklist today", day, "checklist"),
            new PersonalBriefTodo("Overdue", day.AddDays(-1), "due")], brief.Todos);
        Assert.Equal(new("Picking course", "Guitar", guitar.Id), Assert.Single(brief.Goals));
        Assert.Equal([new PersonalBriefActivity("Guitar", guitar.Id, day, 0, true),
            new PersonalBriefActivity("Guitar", guitar.Id, day.AddDays(-6), 12, false)], brief.Activity);
        Assert.Empty(brief.Truncated);
    }

    [Fact]
    public async Task A_large_due_backlog_keeps_today_visible_and_marks_the_section_as_truncated()
    {
        await using var db = Database();
        var day = new DateOnly(2026, 12, 12);
        for (var i = 1; i < 20; i++)
            db.TodoItems.Add(new() { Title = "Slipped plan " + i, PlannedFor = day.AddDays(-i) });
        db.DailyTodos.Add(new() { Title = "Today", Date = day });
        await db.SaveChangesAsync();
        var brief = await PersonalBrief.ReadAsync(db, Config(), day, default);
        Assert.Equal("Today", brief.Todos[0].Title);
        Assert.Equal(12, brief.Todos.Count);
        Assert.Equal(["todos"], brief.Truncated);
    }
}
