using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class DayPlanReaderTests
{
    private static readonly ClientClock Clock = new(0) { UtcNow = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc) };
    private static readonly DateOnly Day = Clock.Today;
    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class Calendar : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        public int Reads { get; private set; }
        public string Grant { get; set; } = "sample";
        public HttpClient CreateClient(string name) => new(this, false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct)
        {
            Assert.Equal("calendar", source);
            return Task.FromResult(Grant);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal("www.googleapis.com", req.RequestUri!.Host);
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal(Grant, req.Headers.Authorization!.Parameter);
            Reads++;
            if (Grant == "offline") throw new HttpRequestException("calendar unavailable");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("""
                    {"items":[
                        {"id":"1","summary":"In a meeting","start":{"dateTime":"2026-12-11T09:30:00Z"},"end":{"dateTime":"2026-12-11T10:35:00Z"}},
                        {"id":"2","summary":"FYI","transparency":"transparent","start":{"dateTime":"2026-12-11T11:00:00Z"},"end":{"dateTime":"2026-12-11T11:25:00Z"}},
                        {"id":"3","summary":"Cancelled","status":"cancelled"},
                        {"id":"4","summary":"Declined","attendees":[{"self":true,"responseStatus":"declined"}]}
                    ]}
                    """)
            });
        }
    }

    private static Task<PlanInputs> Read(AppDbContext db, WorkBriefResult? brief = null) =>
        DayPlanReader.ReadAsync(db, new Calendar(), new ConfigurationBuilder().Build(), Clock, brief, default);

    [Fact]
    public async Task Focus_is_limited_to_unfinished_current_season_and_has_live_next_step_and_cadence()
    {
        await using var db = Database();
        var habit = new Habit { Id = 1, Name = "Guitar", TracksTime = true, Cadence = "weekly", TargetPerPeriod = 2 };
        var met = new Habit { Id = 2, Name = "Reading", Cadence = "weekly", TargetPerPeriod = 1 };
        var done = new Habit { Id = 3, Name = "Writing", TracksTime = true };
        var running = new Habit { Id = 4, Name = "Singing", TracksTime = true };
        db.Habits.AddRange(habit, met, done, running, new Habit { Id = 5, Name = "Out of season" });
        db.Seasons.Add(new() { StartsOn = Day.AddDays(-30), HabitIds = [1, 2, 3, 4] });
        db.HabitLogs.AddRange(
            new HabitLog { Habit = habit, Date = Day.AddDays(-2), Completed = true, Minutes = 12 },
            new HabitLog { Habit = met, Date = Day.AddDays(-1), Completed = true },
            new HabitLog { Habit = done, Date = Day, Minutes = 10 });
        db.SkillGoals.Add(new() {
            Habit = habit, Title = "Masterclass", Placement = "focus", CreatedOn = Day,
            Steps = [new() { Title = "Already done", DoneOn = Day }, new() { Title = "Third", Position = 2 },
                new() { Title = "Second", Position = 1 }]
        });
        db.HabitTimers.Add(new() { Habit = running, StartedAt = Clock.UtcNow });
        db.LightDays.Add(new() { Date = Day, Mode = "travel" });
        await db.SaveChangesAsync();

        var data = await Read(db);
        var candidate = Assert.Single(data.Candidates);
        Assert.Equal("habit-1", candidate.Id);
        Assert.True(candidate.TracksTime);
        Assert.NotNull(candidate.GoalId);
        Assert.Equal("Masterclass · Second", candidate.Detail);
        Assert.Contains("1/2 days this week", candidate.Evidence);
        Assert.Contains("12 min", candidate.Evidence);
        Assert.Contains("Writing (10 min)", data.Context);
        Assert.Equal("travel", data.LightDayMode);
        Assert.Equal("Singing", data.ActiveTimer);

        db.HabitLogs.Add(new() { Habit = habit, Date = Day, Completed = true, Minutes = 5 });
        await db.SaveChangesAsync();
        Assert.Empty((await Read(db)).Candidates);
    }

    [Fact]
    public async Task Tasks_and_verified_requests_exclude_completed_future_alerts_reviews_and_agent_coverage()
    {
        await using var db = Database();
        db.TodoItems.AddRange(
            new TodoItem { Title = "Due today", DueAt = Clock.TodayStartUtc },
            new TodoItem { Title = "Overdue", DueAt = Clock.TodayStartUtc.AddDays(-1) },
            new TodoItem { Title = "Tomorrow", PlannedFor = Day.AddDays(1), IsPriority = true },
            new TodoItem { Title = "Covered BAE-123", PlannedFor = Day },
            new TodoItem { Title = "Complete", PlannedFor = Day, CompletedAt = Clock.UtcNow });
        db.DailyTodos.AddRange(
            new DailyTodo { Title = "Open", Date = Day },
            new DailyTodo { Title = "Complete", Date = Day, Done = true },
            new DailyTodo { Title = "Yesterday", Date = Day.AddDays(-1) },
            new DailyTodo { Title = "Done by agent", Date = Day });
        await db.SaveChangesAsync();
        var reply = new BriefItem("one", "Reply to Sam", "Sam asked for advice", [new("Gmail", "https://mail.google.com/mail/")])
            { DirectRequestKind = "reply", RequestedBy = "Sam" };
        var review = reply with { Key = "two", IsRequestedReview = true };
        var alert = reply with { Key = "three", Title = "Investigate the production alerts" };
        var active = new BriefItem("four", "Implement BAE-123", "", [])
            { AgentLog = new("Codex", "BAE-123", Clock.UtcNow, null, null) };
        var brief = new WorkBriefResult(Day, reply, [review, alert, reply], [], []) {
            InProgress = [active], AgentFinished = [active with { Key = "five", Title = "Done by agent" }],
            Promises = [new("kept", "one", "Send the draft", "Sam", Clock.UtcNow, null)]
        };

        var list = (await Read(db, brief)).Candidates;
        Assert.Equal(5, list.Count);
        Assert.Equal(2, list.Count(c => c.Kind == "task" && c.Urgent));
        Assert.Contains(list, c => c.Kind == "daily" && c.Title == "Open");
        Assert.Contains(list, c => c.Id == "brief-one" && c.Work && c.SourceId == "one");
        Assert.Contains(list, c => c.Id == "promise-kept" && c.Work);
        Assert.DoesNotContain((await Read(db, brief with { Day = Day.AddDays(-1) })).Candidates, c => c.Kind == "brief");
    }

    [Fact]
    public async Task Busy_work_intervals_are_cached_per_grant_and_only_explicitly_protected_routine_blocks_apply()
    {
        await using var db = Database();
        db.ScheduleBlocks.AddRange(
            new ScheduleBlock { Day = Day.DayOfWeek, Activity = "Flexible", StartMinutes = 0 },
            new ScheduleBlock { Day = Day.DayOfWeek, Activity = "Protected", StartMinutes = 720, Protected = true },
            new ScheduleBlock { Day = Day.DayOfWeek, Activity = "Unprotected", StartMinutes = 780 },
            new ScheduleBlock { Day = Day.DayOfWeek, Activity = RoutineRest.Label, StartMinutes = 900, DurationMinutes = 30 });
        var feed = new GoogleFeed("abcdef12", "Personal", "https://example.test/preview.ics");
        db.AppSecrets.Add(new() { Key = "google.calendars", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new[] { feed })) });
        var source = new DataSource { Kind = SourceKind.GoogleCalendar, Name = "Google Calendar", LastSyncedAt = Clock.UtcNow };
        db.CalendarEvents.Add(new() { Title = "Appointment", ExternalId = "abcdef12:local", DataSource = source,
            StartsAt = Clock.TodayStartUtc.AddHours(11), EndsAt = Clock.TodayStartUtc.AddHours(12) });
        await db.SaveChangesAsync();

        var api = new Calendar();
        var config = new ConfigurationBuilder().Build();
        Task<PlanInputs> ReadCalendar() => DayPlanReader.ReadAsync(db, api, config, Clock, null, default, api);
        var result = await ReadCalendar();
        Assert.Null(result.CalendarNotice);
        Assert.Equal(["In a meeting", "Appointment", "Protected", RoutineRest.Label], result.Events.Select(e => e.Title));
        Assert.Equal(Clock.TodayStartUtc.AddHours(10).AddMinutes(35), result.Events[0].EndsAt);
        Assert.Equal(Clock.TodayStartUtc.AddHours(13), result.Events[2].EndsAt);
        await ReadCalendar();
        Assert.Equal(1, api.Reads);
        api.Grant = "offline";
        var offline = await ReadCalendar();
        Assert.Equal(2, api.Reads);
        Assert.Contains("Work calendar unavailable", offline.CalendarNotice);
        Assert.DoesNotContain(offline.Events, e => e.Source == "work");
        var saved = BriefWorkCalendar.FromRead(new([new WorkMeeting("Call", "2026-12-11T09:45:00Z",
            "2026-12-11T10:35:00Z", false, true, false, "id", "")], false), Clock.UtcNow.AddHours(-2));
        var brief = new WorkBriefResult(Day, null, [], [], []) { WorkCalendar = saved };
        var fallback = await DayPlanReader.ReadAsync(db, api, config, Clock, brief, default, api);
        Assert.Equal(Clock.UtcNow.AddMinutes(35), fallback.Events.Single(e => e.Source == "work").EndsAt);
        Assert.Equal(0, DayPlan.Build(fallback, new(Day), Clock).Available);
    }
}
