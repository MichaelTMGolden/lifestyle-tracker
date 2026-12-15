using System.Net.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PersonalDashboard.Api.Alerts;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Goals;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class DashboardSweepTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 13, 0, 0, TimeSpan.Zero);

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"sweep-tests-{Guid.NewGuid()}")
            .Options);

    [Fact]
    public async Task PractiseHub_ingest_credits_active_focused_SkillGoal_and_creates_FocusSession_once()
    {
        await using var db = NewDb();
        var guitar = new Habit { Name = "Guitar", Cadence = "daily", TargetPerPeriod = 1, TracksTime = true };
        db.Habits.Add(guitar);
        await db.SaveChangesAsync();

        var goal = new SkillGoal
        {
            HabitId = guitar.Id,
            Title = "Clean 16th-note alternate picking at 130 BPM",
            Placement = "focus",
            Horizon = "short",
            PlanningTier = "trial",
            RewardXp = 250,
            CreatedOn = Today.AddDays(-5),
        };
        db.SkillGoals.Add(goal);
        await db.SaveChangesAsync();

        var input = new PractiseSessionInput(
            ExternalId: "ph-session-1",
            Instrument: "guitar",
            Area: "technique_speed",
            Activity: "scales:major.linear",
            Kind: "session",
            Name: "Major scale speed",
            Label: null,
            Value: 128,
            Unit: "bpm",
            HigherIsBetter: true,
            Display: "128 bpm",
            DurationMinutes: 20,
            RecordedOn: Today,
            RecordedAt: Now,
            Metrics: null);

        var first = await PractiseHubEndpoints.IngestAsync(db, [input], Today, Now);
        Assert.Equal(20, first.MinutesAdded);

        // Resending the identical externalId must not double-credit InvestedMinutes or FocusSessions.
        var second = await PractiseHubEndpoints.IngestAsync(db, [input], Today, Now);
        Assert.Equal(0, second.MinutesAdded);

        var updatedGoal = await db.SkillGoals.SingleAsync(g => g.Id == goal.Id);
        Assert.Equal(20, updatedGoal.InvestedMinutes);

        var session = await db.FocusSessions.SingleAsync();
        Assert.Equal(guitar.Id, session.HabitId);
        Assert.Equal(goal.Id, session.SkillGoalId);
        Assert.Equal(20, session.Minutes);
    }

    [Fact]
    public async Task DayPlan_usual_action_removes_persisted_LightDay_row_and_exits_light_mode()
    {
        await using var db = NewDb();
        db.LightDays.Add(new LightDay { Date = Today, Mode = "sick" });
        db.TodoItems.Add(new TodoItem
        {
            Title = "Review chord voicings",
            Priority = 2,
            PlannedFor = Today,
            CreatedAt = Now.AddDays(-1),
        });
        await db.SaveChangesAsync();

        var clock = new ClientClock(0) { UtcNow = Now.UtcDateTime };
        var stub = new OfflinePlanStub();
        var service = stub.Create(db);

        var before = await service.ReadAsync(clock, default);
        Assert.Equal("sick", before.LightDayMode);

        var after = await service.WriteAsync(clock, new DayAction("usual", Today), default);
        Assert.NotNull(after);
        Assert.Null(after!.LightDayMode);
        Assert.False(after.Lighter);
        Assert.Empty(await db.LightDays.ToListAsync());
    }

    [Fact]
    public async Task StreakBreakDetector_skips_LightDays_and_out_of_season_habits()
    {
        await using var db = NewDb();
        var guitar = new Habit { Name = "Guitar", Cadence = "daily", TargetPerPeriod = 1, TracksTime = true };
        var reading = new Habit { Name = "Reading", Cadence = "daily", TargetPerPeriod = 1, TracksTime = false };
        db.Habits.AddRange(guitar, reading);
        await db.SaveChangesAsync();

        // Both habits had a 6-day streak ending 2 days ago (normally triggers StreakBreak).
        for (var i = 7; i >= 2; i--)
        {
            db.HabitLogs.Add(new HabitLog { HabitId = guitar.Id, Date = Today.AddDays(-i), Completed = true, Minutes = 25 });
            db.HabitLogs.Add(new HabitLog { HabitId = reading.Id, Date = Today.AddDays(-i), Completed = true, Minutes = 0 });
        }
        // Season focuses only on Guitar; Reading is out of focus.
        db.Seasons.Add(new Season { Name = "Music focus", StartsOn = Today.AddDays(-10), HabitIds = [guitar.Id] });
        await db.SaveChangesAsync();

        var seasonAlerts = (await new StreakBreakDetector().DetectAsync(new AlertContext(db, Today, Now))).ToList();
        Assert.Contains(seasonAlerts, a => a.SubjectKey == guitar.Id.ToString() && a.Kind == "StreakBreak");
        Assert.DoesNotContain(seasonAlerts, a => a.SubjectKey == reading.Id.ToString());

        // Marking today as a travel LightDay suppresses streak-break nagging altogether.
        db.LightDays.Add(new LightDay { Date = Today, Mode = "travel" });
        await db.SaveChangesAsync();
        var lightAlerts = await new StreakBreakDetector().DetectAsync(new AlertContext(db, Today, Now));
        Assert.Empty(lightAlerts);
    }

    [Fact]
    public async Task TodosAsync_with_completedSince_excludes_old_completed_tasks_for_TodayBundle()
    {
        await using var db = NewDb();
        db.TodoItems.AddRange(
            new TodoItem { Title = "Open task", CreatedAt = Now.AddDays(-3) },
            new TodoItem { Title = "Done today", CreatedAt = Now.AddDays(-1), CompletedAt = Now.AddHours(-1) },
            new TodoItem { Title = "Done last month", CreatedAt = Now.AddDays(-40), CompletedAt = Now.AddDays(-30) });
        await db.SaveChangesAsync();

        var dayStart = new DateTimeOffset(Today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var todayView = await ApiEndpoints.TodosAsync(db, completedSince: dayStart);
        Assert.Equal(2, todayView.Count);
        Assert.DoesNotContain(todayView, t => t.Title == "Done last month");

        var fullView = await ApiEndpoints.TodosAsync(db);
        Assert.Equal(3, fullView.Count);
    }

    [Fact]
    public async Task GoalPacing_grouped_projection_computes_accurate_totals_and_rates()
    {
        await using var db = NewDb();
        var singing = new Habit { Name = "Singing", Cadence = "daily", TargetPerPeriod = 1, TracksTime = true };
        db.Habits.Add(singing);
        await db.SaveChangesAsync();

        db.HabitLogs.AddRange(
            new HabitLog { HabitId = singing.Id, Date = Today.AddDays(-20), Completed = true, Minutes = 60 },
            new HabitLog { HabitId = singing.Id, Date = Today.AddDays(-3), Completed = true, Minutes = 80 });
        var goal = new Goal
        {
            Name = "100h Singing",
            TargetMinutes = 6000,
            StartDate = Today.AddDays(-30),
            CountAllTime = true,
            Sources = [new GoalSource { HabitId = singing.Id }],
        };
        db.Goals.Add(goal);
        await db.SaveChangesAsync();

        var list = await GoalPacingService.ComputeAsync(db, Today);
        var p = Assert.Single(list);
        Assert.Equal(140, p.AccumulatedMinutes);
        Assert.Equal(80, p.WeeklyMinutes);
        Assert.Equal(5.0, p.DailyRateMinutes);
    }

    private sealed class OfflinePlanStub : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        private readonly IConfiguration _cfg = new ConfigurationBuilder().AddInMemoryCollection().Build();
        public DayPlanService Create(AppDbContext db) => new(db, this, _cfg, this, NullLogger<DayPlanService>.Instance);
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            throw new WorkConnectionException(503, "Offline");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }
}
