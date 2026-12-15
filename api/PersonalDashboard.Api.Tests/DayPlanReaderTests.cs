using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
    public async Task Undated_inbox_contributes_only_a_small_start_for_eligible_unclaimed_work()
    {
        await using var db = Database();
        var mail = new TodoItem { Title = "Organise personal email", CreatedAt = Clock.UtcNow.AddDays(-42),
            Notes = "This private note must stay out of the model" };
        db.TodoItems.AddRange(mail,
            new TodoItem { Title = "  ORGANISE   PERSONAL EMAIL ", CreatedAt = Clock.UtcNow },
            new TodoItem { Title = "Done", CompletedAt = Clock.UtcNow },
            new TodoItem { Title = "Planned", PlannedFor = Day.AddDays(1) },
            new TodoItem { Title = "Deadline", DueAt = Clock.TodayEndUtc.AddHours(3) },
            new TodoItem { Title = "Future", CreatedAt = Clock.UtcNow.AddDays(2) },
            new TodoItem { Title = "Daily duplicate" },
            new TodoItem { Title = "Finished earlier" },
            new TodoItem { Title = "Review GitHub PR #55" },
            new TodoItem { Title = "Investigate the production alerts" },
            new TodoItem { Title = "Start BAE-1949" },
            new TodoItem { Title = "A priority", IsPriority = true });
        db.DailyTodos.AddRange(new DailyTodo { Title = "daily duplicate", Date = Day },
            new DailyTodo { Title = "Finished earlier", Date = Day, Done = true });
        await db.SaveChangesAsync();
        var active = new BriefItem("one", "Build BAE-1949", "", [])
            { AgentLog = new("Codex", "BAE-1949", Clock.UtcNow, null, null) };
        var brief = new WorkBriefResult(Day, null, [], [], []) { InProgress = [active] };
        var candidates = (await Read(db, brief)).Candidates;
        var item = Assert.Single(candidates, c => c.Kind == "backlog");
        Assert.Equal($"backlog-{mail.Id}", item.Id);
        Assert.Equal(mail.Id.ToString(), item.SourceId);
        Assert.Equal("Organise personal email", item.Title);
        Assert.Contains("Long-term to-do", item.Detail);
        Assert.Contains("30 Oct 2026", item.Detail);
        Assert.Contains("sender", item.Starter);
        Assert.Equal(10, item.Minutes);
        Assert.False(item.Urgent);
        Assert.False(item.TracksTime);
        Assert.DoesNotContain("private note", JsonSerializer.Serialize(candidates));
        Assert.Single(candidates, c => c.Kind == "daily");
        Assert.Equal("A priority", Assert.Single(candidates, c => c.Kind == "task").Title);
        Assert.Null(mail.CompletedAt);
        Assert.Null(mail.PlannedFor);
    }

    [Fact]
    public async Task Large_inbox_rotates_daily_preserves_choices_and_refills_after_snoozes()
    {
        await using var db = Database();
        db.TodoItems.AddRange(Enumerable.Range(1, 200).Select(i =>
            new TodoItem { Id = i, Title = $"Research idea {i}", CreatedAt = Clock.UtcNow.AddDays(i - 201) }));
        await db.SaveChangesAsync();
        async Task<PlanInputs> Inbox(ClientClock clock, SavedPlan? plan = null) =>
            await DayPlanReader.ReadAsync(db, new Calendar(), new ConfigurationBuilder().Build(), clock,
                null, default, saved: plan);
        var items = (await Inbox(Clock)).Candidates;
        Assert.Equal(3, items.Count);
        Assert.Equal("backlog-1", items[0].Id);
        Assert.All(items, t => Assert.Contains("question", t.Starter));
        Assert.Equal(items, (await Inbox(Clock)).Candidates);
        var tomorrow = await Inbox(Clock with { UtcNow = Clock.UtcNow.AddDays(1) });
        Assert.NotEqual(items[1].Id, tomorrow.Candidates[1].Id);
        var saved = new SavedPlan(Day) {
            Deferred = items.Select(c => c.Id).ToArray(),
            Feedback = new() { ["backlog-198"] = new(Day.AddDays(-1), 2, Day.AddDays(5)) },
            Pins = ["backlog-199"], Selected = "backlog-200",
            Picks = [new("backlog-197", 15, "Compare two options.", "Anytime")]
        };
        var current = await Inbox(Clock, saved);
        var ids = current.Candidates.Select(t => t.Id).ToArray();
        foreach (var retained in new[] { "backlog-197", "backlog-198", "backlog-199", "backlog-200" })
            Assert.Contains(retained, ids);
        Assert.All(items, t => Assert.Contains(t.Id, ids));
        Assert.NotNull(DayPlan.Build(current, saved, Clock).Current);
        (await db.TodoItems.FindAsync(199L))!.CompletedAt = Clock.UtcNow;
        (await db.TodoItems.FindAsync(200L))!.PlannedFor = Day.AddDays(1);
        await db.SaveChangesAsync();
        var refreshed = (await Inbox(Clock, saved)).Candidates;
        Assert.DoesNotContain(refreshed, c => c.Id is "backlog-199" or "backlog-200");
        Assert.Equal(3, refreshed.Count(c => !DayPlan.Snoozed(saved, c)));
    }

    [Fact]
    public async Task Fresh_low_readiness_influences_pace_without_leaking_measurements()
    {
        await using var db = Database();
        var source = new DataSource { Name = "Private watch" };
        var sleep = new MetricSample { DataSource = source, MetricKey = "sleep_score", Value = 32, RecordedAt = Clock.UtcNow };
        db.MetricSamples.AddRange(sleep,
            new MetricSample { DataSource = source, MetricKey = "stress_avg", Value = 80, RecordedAt = Clock.UtcNow },
            new MetricSample { DataSource = source, MetricKey = "resting_hr", Value = 68, RecordedAt = Clock.UtcNow });
        await db.SaveChangesAsync();
        var data = await Read(db);
        Assert.True(data.Gentle);
        Assert.Null(data.Context);
        Assert.DoesNotContain("Private watch", JsonSerializer.Serialize(data));
        sleep.RecordedAt = Clock.UtcNow.AddDays(-3);
        await db.SaveChangesAsync();
        Assert.False((await Read(db)).Gentle);
        sleep.RecordedAt = Clock.UtcNow;
        source.Name = "Watch (sample)";
        await db.SaveChangesAsync();
        Assert.False((await Read(db)).Gentle);
    }

    [Fact]
    public async Task Only_owner_protected_routine_blocks_and_recovery_constrain_Ghostie()
    {
        await using var db = Database();
        var blocks = ScheduleParser.Parse("""
            ## Friday
            | 08:00 | 2h | Deep work | |
            | 10:00 | 1h | Regular meeting | Studio |
            | 11:00 | 1h | Guitar | |
            | 12:00 | 1h | Lunch | |
            | 13:00 | 1h | Appointment | |
            """);
        blocks[^1].Protected = true;
        db.ScheduleBlocks.AddRange(blocks);
        db.ScheduleOverrides.Add(new() { ScheduleBlock = blocks[2], WeekStart = RoutineRest.WeekOf(Day), RestInstead = true });
        await db.SaveChangesAsync();
        async Task<int?> Toggle(int id, bool? enabled) =>
            ((IStatusCodeHttpResult)await ApiEndpoints.SetGhostProtectionAsync(db, Day, id, new(enabled))).StatusCode;
        async Task<string[]> Anchors() =>
            (await Read(db)).Events.Where(e => e.Source == "protected").Select(e => e.Title).ToArray();
        Assert.Equal([RoutineRest.Label, "Appointment"], await Anchors());
        Assert.Equal(400, await Toggle(blocks[0].Id, null));
        Assert.Equal(404, await Toggle(123456, true));
        Assert.Equal(409, await Toggle(blocks[2].Id, false));
        Assert.Equal(200, await Toggle(blocks[0].Id, true));
        Assert.Equal(200, await Toggle(blocks[3].Id, true));
        Assert.Equal(200, await Toggle(blocks[4].Id, false));
        Assert.Equal(["Deep work", RoutineRest.Label, "Lunch"], await Anchors());
        var today = JsonSerializer.SerializeToElement(await ApiEndpoints.ScheduleTodayAsync(db, Clock), JsonSerializerOptions.Web);
        Assert.Equal([true, false, true, true, false],
            today.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("ghostProtected").GetBoolean()));
        Assert.Equal([true, true, false, false, true], blocks.Select(b => b.Protected));
        Assert.DoesNotContain(db.AppSecrets, s => s.Key.Contains("Appointment") || s.Value.Contains("Lunch"));

        // A schedule reimport gives the same block a new row ID, but an adjacent block
        // with the same title or the same block on a different day should not inherit it.
        var replacements = ScheduleParser.Parse("""
            ## Friday
            | 08:00 | 2h | Deep work | |
            | 10:00 | 1h | Deep work | |
            ## Saturday
            | 08:00 | 2h | Deep work | |
            """);
        Assert.Same(replacements[0], Assert.Single(await GhostProtection.ResolveAsync(db, replacements)));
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
