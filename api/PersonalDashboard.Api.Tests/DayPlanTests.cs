using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class DayPlanTests
{
    private static readonly ClientClock Clock = new(-60) { UtcNow = new DateTime(2026, 6, 19, 7, 0, 0, DateTimeKind.Utc) };
    private static readonly DateTimeOffset Now = Clock.UtcNow;
    private static readonly PlanCandidate Guitar = new("habit-1", "habit", "1", "Guitar", "Lesson one", 25, GoalId: 7, TracksTime: true);
    private static readonly PlanCandidate TaskItem = new("task-2", "task", "2", "Return books", "Planned today", 15);
    private static readonly PlanCandidate Deadline = new("task-3", "task", "3", "Pay bill", "Due today", 15, Urgent: true);
    private static readonly PlanCandidate Reply = new("brief-4", "brief", "4", "Reply to A", "Direct request", 10, Work: true);

    private static ClientClock Later(int minutes) => Clock with { UtcNow = Clock.UtcNow.AddMinutes(minutes) };
    private static SavedPlan Ranked(params PlanCandidate[] candidates) => new(Clock.Today)
    {
        GeneratedAt = Now, LastAttempt = Now,
        Picks = candidates.Select(c => new PlanPick(c.Id, c.Minutes, "AI rationale", "Anytime")).ToArray(),
        Fingerprints = candidates.ToDictionary(c => c.Id, DayPlan.Stamp)
    };

    private static SavedPlan? Edit(SavedPlan plan, PlanInputs input, string action, string? id = null) =>
        DayPlan.Adjust(plan, DayPlan.Build(input, plan, Clock), new(action, Clock.Today, id), Now);

    [Theory]
    [InlineData("Afternoon")]
    [InlineData("After lunch")]
    public void Reflows_by_time_of_day_and_leaves_work_outside_working_hours_for_explicit_choice(string later)
    {
        var input = new PlanInputs([Reply, Guitar], []);
        var plan = Ranked(Reply, Guitar);
        plan = plan with { Picks = [plan.Picks[0] with { When = later }, plan.Picks[1] with { When = "Morning" }] };
        Assert.Equal(Guitar.Id, DayPlan.Build(input, plan, Clock).Current?.Id);
        Assert.Equal(Reply.Id, DayPlan.Build(input, plan, Later(300)).Current?.Id);
        Assert.Equal(Guitar.Id, DayPlan.Build(input, plan, Later(630)).Current?.Id);
        var weekend = Later(1440);
        var workOnly = new PlanInputs([Reply], []);
        var view = DayPlan.Build(workOnly, new(weekend.Today), weekend);
        Assert.Null(view.Current);
        Assert.Equal(Reply.Id, Assert.Single(view.Later).Id);
        var chosen = DayPlan.Adjust(new(weekend.Today), view, new("choose", weekend.Today, Reply.Id), weekend.UtcNow);
        Assert.Equal(Reply.Id, DayPlan.Build(workOnly, chosen!, weekend).Current?.Id);
    }

    [Fact]
    public void Pinning_a_later_habit_does_not_override_a_new_deadline_or_keep_work_active_after_hours()
    {
        var input = new PlanInputs([Reply, Guitar], []);
        var plan = Edit(Ranked(Reply, Guitar), input, "pin", Guitar.Id)!;
        Assert.Equal(Reply.Id, DayPlan.Build(input, plan, Clock).Current?.Id);
        Assert.Equal(Deadline.Id, DayPlan.Build(input with { Candidates = [Reply, Guitar, Deadline] }, plan, Clock).Current?.Id);
        Assert.Equal(Guitar.Id, DayPlan.Build(input, plan, Later(630)).Current?.Id);
    }

    [Fact]
    public void Old_day_edits_and_stale_goal_reasons_never_override_fresh_records()
    {
        var plan = Ranked(Guitar, TaskItem) with { Pins = [Guitar.Id], Deferred = [TaskItem.Id] };
        var changed = new PlanInputs([Guitar with { Detail = "Lesson two" }, TaskItem], []);
        var next = DayPlan.Build(changed, plan, Clock);
        Assert.True(next.Current!.Pinned);
        Assert.False(next.Current.Ai);
        Assert.Equal("Lesson two", next.Current.Detail);
        Assert.DoesNotContain("AI rationale", next.Current.Reason);
        Assert.Single(next.Aside);
        var tomorrow = DayPlan.Build(changed, plan with { Lighter = true }, Later(1440));
        Assert.False(tomorrow.Lighter);
        Assert.False(tomorrow.Current!.Pinned);
        Assert.Empty(tomorrow.Aside);
        Assert.True(tomorrow.NeedsPlan);
        Assert.Null(tomorrow.GeneratedAt);
    }

    [Fact]
    public void Preserves_pins_and_due_items_when_lightening_a_day_and_rejects_unsafe_actions()
    {
        var input = new PlanInputs([TaskItem, Guitar, Deadline], []);
        var plan = Edit(Ranked(TaskItem, Guitar), input, "pin", Guitar.Id)!;
        Assert.Null(Edit(plan, input, "pin", "missing"));
        Assert.Null(Edit(plan, input, "defer", Guitar.Id));
        Assert.Null(Edit(plan, input, "defer", Deadline.Id));
        plan = Edit(plan, input, "light")!;
        var light = DayPlan.Build(input, plan, Clock);
        Assert.Equal(Deadline.Id, light.Current?.Id);
        Assert.True(Assert.Single(light.Later).Pinned);
        Assert.Equal(TaskItem.Id, Assert.Single(light.Aside).Id);
        Assert.Null(Edit(plan, input, "choose", TaskItem.Id));
        var remaining = input with { Candidates = [TaskItem, Guitar] };
        Assert.Null(DayPlan.Build(remaining, plan, Clock).Current);
        var normal = Edit(plan, remaining, "usual")!;
        Assert.Equal(Guitar.Id, DayPlan.Build(remaining, normal, Clock).Current?.Id);
        var sick = DayPlan.Build(remaining with { LightDayMode = "sick" }, normal, Clock);
        Assert.Null(sick.Current);
        Assert.Equal("sick", sick.LightDayMode);
        Assert.Equal(TaskItem.Id, Assert.Single(sick.Aside).Id);
    }

    [Fact]
    public void A_deferred_pool_does_not_trigger_repeated_catch_up_and_can_be_restored()
    {
        var input = new PlanInputs([Guitar], []);
        var plan = Edit(new(Clock.Today), input, "defer", Guitar.Id)!;
        var view = DayPlan.Build(input, plan, Clock);
        Assert.Null(view.Current);
        Assert.False(view.NeedsPlan);
        Assert.Single(view.Aside);
        Assert.True(DayPlan.Build(input, Edit(plan, input, "restore", Guitar.Id)!, Clock).NeedsPlan);
        var due = DayPlan.Build(input with { Candidates = [Guitar with { Urgent = true }] }, plan, Clock);
        Assert.True(due.NeedsPlan);
        Assert.True(due.Current!.Urgent);
    }

    [Fact]
    public void Ten_minutes_favours_short_work_and_only_compresses_timed_practice()
    {
        var input = new PlanInputs([TaskItem, Guitar, Reply], []);
        var plan = Edit(Ranked(TaskItem, Guitar, Reply), input, "short")!;
        var shortView = DayPlan.Build(input, plan, Clock);
        Assert.True(shortView.Short);
        Assert.Equal(10, shortView.Available);
        Assert.Equal(Reply.Id, shortView.Current?.Id);
        Assert.Contains(shortView.Later, x => x.Id == TaskItem.Id && x.Minutes == 15 && !x.Fits);
        Assert.Null(Edit(plan, input, "choose", TaskItem.Id));
        var practice = DayPlan.Build(input with { Candidates = [TaskItem, Guitar] }, plan, Clock);
        Assert.Equal(Guitar.Id, practice.Current?.Id);
        Assert.Equal(10, practice.Current!.Minutes);
        var expired = DayPlan.Build(input, plan, Later(10));
        Assert.False(expired.Short);
        Assert.Equal(TaskItem.Id, expired.Current?.Id);
    }

    [Fact]
    public void Preview_the_next_idea_without_shortening_it_or_starting_during_a_commitment()
    {
        var input = new PlanInputs([Guitar], [
            new("Lunch", Now.AddMinutes(25), Now.AddMinutes(45), "protected"),
            new("Standup", Now.AddMinutes(20), Now.AddMinutes(30), "work"),
            new("Finished", Now.AddMinutes(-60), Now, "personal")
        ]);
        var plan = Ranked(Guitar);
        var view = DayPlan.Build(input, plan, Clock);
        Assert.Equal(2, view.Events.Length);
        Assert.Equal(15, view.Available);
        Assert.Equal(25, view.Current?.Minutes);
        Assert.False(view.Current!.Fits);
        foreach (var minute in new[] { 10, 20, 32, 44 })
            Assert.True(DayPlan.Build(input, plan, Later(minute)).Current is { Id: "habit-1", Minutes: 25, Fits: false });
        Assert.Equal(25, DayPlan.Build(input, plan, Later(45)).Current?.Minutes);
        Assert.True(DayPlan.Build(input, plan, Later(45)).Current!.Fits);
        var clear = input with { Events = [] };
        Assert.False(DayPlan.Build(clear with { ActiveTimer = "Writing" }, plan, Clock).Current!.Fits);
        var call = Edit(plan, clear, "call")!;
        Assert.False(DayPlan.Build(clear, call, Later(29)).Current!.Fits);
        Assert.Equal(Guitar.Id, DayPlan.Build(clear, call, Later(30)).Current?.Id);
        Assert.Equal(Guitar.Id, DayPlan.Build(clear, Edit(call, clear, "free")!, Clock).Current?.Id);
    }

    [Fact]
    public void Small_gap_does_not_replace_a_priority_and_choosing_an_alternative_is_not_a_start()
    {
        var input = new PlanInputs([Deadline, Guitar, Reply], [
            new("Appointment", Now.AddMinutes(16), Now.AddMinutes(60), "personal")]);
        var plan = Ranked(Guitar, Reply);
        var view = DayPlan.Build(input, plan, Clock);
        Assert.Equal(Deadline.Id, view.Current!.Id);
        Assert.False(view.Current.Fits);
        Assert.True(view.Later.Single(x => x.Id == Reply.Id).Fits);
        var next = Edit(plan, input, "choose", Guitar.Id);
        var preview = DayPlan.Build(input, next!, Clock);
        Assert.Equal(Guitar.Id, preview.Current!.Id);
        Assert.False(preview.Current.Fits);
        Assert.Null(preview.ActiveTimer);
        Assert.Null(Edit(plan, input, "pause", Deadline.Id));
        Assert.Null(Edit(Edit(plan, input, "pin", Guitar.Id)!, input, "pause", Guitar.Id));
    }

    [Fact]
    public async Task Repeated_snoozes_prompt_a_check_in_and_week_pause_survives_devices_without_touching_the_todo()
    {
        var options = Database();
        await using var db = new AppDbContext(options);
        await using var second = new AppDbContext(options);
        using var model = new Model();
        var desktop = model.Service(db);
        var phone = model.Service(second);
        db.TodoItems.Add(new() { Id = 12, Title = "Organise email", CreatedAt = Now.AddDays(-40) });
        await db.SaveChangesAsync();
        var first = await phone.ReadAsync(Clock, default);
        var id = first.Current!.Id;
        Assert.Equal("backlog-12", id);
        Assert.Contains("sender", first.Current.Reason);
        Assert.False(first.Current.CheckIn);
        Assert.Null((await desktop.WriteAsync(Clock, new("defer", Clock.Today, id), default))!.Current);
        Assert.Null((await phone.ReadAsync(Clock, default)).Current);
        Assert.Null(await phone.WriteAsync(Clock, new("defer", Clock.Today, id), default));
        var tomorrow = Later(1440);
        Assert.False((await phone.ReadAsync(tomorrow, default)).Current!.CheckIn);
        await phone.WriteAsync(tomorrow, new("defer", tomorrow.Today, id), default);
        var third = Later(2880);
        Assert.True((await desktop.ReadAsync(third, default)).Current!.CheckIn);
        await desktop.WriteAsync(third, new("pause", third.Today, id), default);
        var paused = await phone.ReadAsync(Later(8 * 1440), default);
        Assert.Null(paused.Current);
        Assert.False(paused.NeedsPlan);
        Assert.Equal(third.Today.AddDays(7), Assert.Single(paused.Aside).PauseUntil);
        var resume = Later(9 * 1440);
        Assert.Equal(id, (await phone.ReadAsync(resume, default)).Current!.Id);
        var kept = await desktop.WriteAsync(resume, new("restore", resume.Today, id), default);
        Assert.False(kept!.Current!.CheckIn);
        Assert.False((await phone.ReadAsync(resume, default)).Current!.CheckIn);
        var todo = await db.TodoItems.AsNoTracking().SingleAsync();
        Assert.Null(todo.PlannedFor);
        Assert.Null(todo.CompletedAt);
        Assert.Null(todo.DueAt);
        Assert.Empty(db.HabitLogs);
        Assert.Empty(db.HabitTimers);
        Assert.Equal(0, model.Calls);
    }

    private static DbContextOptions<AppDbContext> Database() => new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private static async Task SaveBrief(AppDbContext db, ClientClock clock)
    {
        var brief = new WorkBriefResult(clock.Today, null, [], [], []) { RefreshedAt = clock.UtcNow };
        var snapshot = new DailyBriefRefresh.Snapshot(brief, null);
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(snapshot)) });
        await db.SaveChangesAsync();
    }

    private sealed class Model : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        private readonly IConfiguration _config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["OPENAI_API_KEY"] = "mock-secret", ["OPENAI_MODEL"] = "test-model" }).Build();
        public DayPlanService Service(AppDbContext db) => new(db, this, _config, this, NullLogger<DayPlanService>.Instance);
        public int Calls { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            throw new WorkConnectionException(503, "Offline");
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://api.openai.com/v1/chat/completions", req.RequestUri!.AbsoluteUri);
            Calls++;
            await Task.Yield();
            var picks = new[] { new { id = "a1", minutes = 15, reason = "Use the first open slot.", when = "Morning" } };
            var message = new { role = "assistant", content = JsonSerializer.Serialize(new { picks }) };
            return new(Status) { Content = JsonContent.Create(new { choices = new[] { new { finish_reason = "stop", message } } }) };
        }
    }

    [Theory]
    [InlineData(6, 7, -60, 0)]
    [InlineData(12, 8, 0, 0)]
    [InlineData(12, 8, -120, 115)]
    public async Task Dublin_morning_or_first_later_open_generates_once_across_devices(int month, int hour, int offset, int delay)
    {
        var eight = new ClientClock(offset) { UtcNow = new DateTime(2026, month, 12, hour, 0, 0, DateTimeKind.Utc) };
        var before = eight with { UtcNow = eight.UtcNow.AddSeconds(-1) };
        var open = eight with { UtcNow = eight.UtcNow.AddMinutes(delay) };
        var options = Database();
        await using var db = new AppDbContext(options);
        await using var phoneDb = new AppDbContext(options);
        db.Habits.Add(new Habit { Id = 1, Name = "Guitar", TracksTime = true });
        await db.SaveChangesAsync();
        using var model = new Model();
        var desktop = model.Service(db);
        var phone = model.Service(phoneDb);
        var ensure = new DayAction("ensure", eight.Today);
        Assert.False((await desktop.WriteAsync(before, ensure, default))!.NeedsPlan);
        Assert.False((await phone.ReadAsync(eight, default)).NeedsPlan);
        Assert.False((await desktop.WriteAsync(eight, ensure, default))!.NeedsPlan);
        if (delay == 0) await SaveBrief(db, eight);
        Assert.True((await phone.ReadAsync(open, default)).NeedsPlan);
        Assert.Equal(0, model.Calls);
        var results = await Task.WhenAll(desktop.WriteAsync(open, ensure, default), phone.WriteAsync(open, ensure, default));
        Assert.All(results, result => Assert.True(result!.Current!.Ai));
        Assert.Equal(1, model.Calls);
        var saved = await phone.ReadAsync(open, default);
        Assert.Equal(new DateTimeOffset(open.UtcNow), saved.GeneratedAt);
        Assert.False(saved.NeedsPlan);
        Assert.NotNull((await phone.WriteAsync(open, new("replan", open.Today), default))!.Message);
        Assert.Null(await desktop.WriteAsync(open, new("replan", open.Today.AddDays(-1)), default));
        Assert.Null(await phone.WriteAsync(open, new("pin", open.Today, "missing"), default));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Earlier_manual_plan_allows_morning_ranking_and_preserves_a_deferred_item_across_replan()
    {
        await using var db = new AppDbContext(Database());
        db.Habits.Add(new Habit { Id = 1, Name = "Guitar", TracksTime = true });
        db.DailyTodos.Add(new() { Id = 9, Date = Clock.Today, Title = "Collect parcel" });
        await db.SaveChangesAsync();
        using var model = new Model();
        var service = model.Service(db);
        var early = await service.WriteAsync(Later(-10), new("replan", Clock.Today), default);
        Assert.Equal("daily-9", early!.Current?.Id);
        await service.WriteAsync(Later(-5), new("defer", Clock.Today, "daily-9"), default);
        await SaveBrief(db, Clock);
        Assert.True((await service.ReadAsync(Clock, default)).NeedsPlan);
        var morning = await service.WriteAsync(Clock, new("ensure", Clock.Today), default);
        Assert.Equal(Guitar.Id, morning!.Current?.Id);
        Assert.True(morning.Current!.Ai);
        Assert.Equal("daily-9", Assert.Single(morning.Aside).Id);
        Assert.False(morning.NeedsPlan);
        Assert.Equal(2, model.Calls);
    }

    [Fact]
    public async Task Completing_a_checklist_task_and_logging_practice_rebuilds_saved_plan_without_model_calls()
    {
        await using var db = new AppDbContext(Database());
        var habit = new Habit { Id = 1, Name = "Guitar", TracksTime = true };
        var daily = new DailyTodo { Date = Clock.Today, Title = "Collect parcel" };
        db.Habits.Add(habit);
        db.DailyTodos.Add(daily);
        await db.SaveChangesAsync();
        using var model = new Model();
        var service = model.Service(db);
        await SaveBrief(db, Clock);
        var plan = await service.WriteAsync(Clock, new("ensure", Clock.Today), default);
        Assert.Equal("daily", plan!.Current!.Kind);
        Assert.True(plan.Current.Ai);
        await service.WriteAsync(Clock, new("pin", Clock.Today, Guitar.Id), default);
        daily.Done = true;
        await db.SaveChangesAsync();
        var next = await service.ReadAsync(Later(10), default);
        Assert.Equal(Guitar.Id, next.Current?.Id);
        Assert.True(next.Current!.Pinned);
        Assert.Empty(next.Later);
        db.HabitLogs.Add(new HabitLog { Habit = habit, Date = Clock.Today, Minutes = 10 });
        await db.SaveChangesAsync();
        var finished = await service.ReadAsync(Later(20), default);
        Assert.Null(finished.Current);
        Assert.Empty(finished.Later);
        Assert.Empty(finished.Aside);
        Assert.Null(await service.WriteAsync(Later(20), new("choose", Clock.Today, Guitar.Id), default));
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task Provider_failure_falls_back_once_and_preserves_a_successful_plan_on_failed_replan()
    {
        await using var db = new AppDbContext(Database());
        db.Habits.Add(new Habit { Id = 1, Name = "Guitar", TracksTime = true });
        await db.SaveChangesAsync();
        using var model = new Model { Status = HttpStatusCode.TooManyRequests };
        var service = model.Service(db);
        await SaveBrief(db, Clock);
        var ensure = new DayAction("ensure", Clock.Today);
        var replan = new DayAction("replan", Clock.Today);
        var fallback = await service.WriteAsync(Clock, ensure, default);
        Assert.Null(fallback!.GeneratedAt);
        Assert.NotNull(fallback.LastAttempt);
        Assert.False(fallback.Current!.Ai);
        Assert.False((await service.WriteAsync(Later(1), ensure, default))!.NeedsPlan);
        Assert.Equal(1, model.Calls);
        model.Status = HttpStatusCode.OK;
        var newPlan = await service.WriteAsync(Later(1), replan, default);
        Assert.True(newPlan!.Current!.Ai);
        model.Status = HttpStatusCode.ServiceUnavailable;
        var kept = await service.WriteAsync(Later(2), replan, default);
        Assert.Equal(newPlan.GeneratedAt, kept!.GeneratedAt);
        Assert.Equal(newPlan.Current, kept.Current);
        Assert.NotEqual(newPlan.LastAttempt, kept.LastAttempt);
        Assert.Equal(3, model.Calls);
    }
}
