using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class FocusGoalActionsTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private readonly DateOnly today = new(2026, 12, 11);

    private async Task<int> Habit(string name)
    {
        var habit = new Habit { Name = name, TracksTime = true };
        db.Add(habit);
        await db.SaveChangesAsync();
        return habit.Id;
    }

    private async Task<SkillGoals.GoalRow> Goal(int habit, string title, string placement, params string[] steps)
    {
        var created = await SkillGoals.CreateAsync(db, new(habit, title, null, [.. steps], Placement: placement), today);
        return Assert.IsType<SkillGoals.GoalRow>(created.Goal);
    }

    private Task<FocusGoalResult> Apply(int habit, int? focus, FocusGoalCommand command, Guid? id = null, string? intent = null) =>
        SkillGoals.ApplyFocusCommandAsync(db, habit, focus, command, id ?? Guid.NewGuid(), today, default, intent);

    [Fact]
    public async Task Switch_uses_the_shown_habit_and_preserves_a_running_session_and_other_habits()
    {
        var guitar = await Habit("Guitar"); var voice = await Habit("Voice");
        var course = await Goal(guitar, "Picking", "focus", "Day one", "Day two");
        var next = await Goal(guitar, "Learn the fretboard", "backlog", "E string");
        var singing = await Goal(voice, "Singing in pitch", "focus");
        var finished = await Goal(guitar, "Old course", "backlog");
        await SkillGoals.SetDoneAsync(db, finished.Id, true, today);
        var view = await SkillGoals.ReadFocusContextAsync(db, guitar, default);
        Assert.Equal("Guitar", view!.HabitName);
        Assert.Equal(["Day one", "Day two"], view.FocusedGoal!.Steps.Select(s => s.Title));
        Assert.Equal(next.Id, Assert.Single(view.Alternatives).Id);
        var now = DateTimeOffset.UtcNow;
        await FocusPractice.StartAsync(db, guitar, false, course.Id, now);
        Assert.True((await Apply(guitar, course.Id, new("switch_focus", next.Id, ExpectedTitle: next.Title))).Applied);
        Assert.Equal("next", (await db.SkillGoals.FindAsync(course.Id))!.Placement);
        Assert.Equal("focus", (await db.SkillGoals.FindAsync(singing.Id))!.Placement);
        Assert.Equal(next.Id, (await SkillGoals.ReadFocusContextAsync(db, guitar, default))!.FocusedGoal!.Id);
        await FocusPractice.StopAsync(db, guitar, (await db.HabitTimers.SingleAsync()).Id, now.AddMinutes(10), today);
        Assert.Equal(course.Id, Assert.Single(db.FocusSessions).SkillGoalId);
    }

    [Fact]
    public async Task Goal_and_step_ids_are_rechecked_even_when_names_match_and_no_stale_placement_is_swapped()
    {
        var guitar = await Habit("Guitar"); var bass = await Habit("Bass");
        var first = await Goal(guitar, "Course", "focus", "Lesson one");
        var second = await Goal(guitar, "Second course", "next", "Lesson one");
        var another = await Goal(bass, "Course", "focus", "Lesson one");
        foreach (var command in new FocusGoalCommand[] {
            new("step_done", first.Id, another.Steps[0].Id), new("step_done", second.Id, second.Steps[0].Id),
            new("switch_focus", another.Id), new("switch_focus", second.Id, ExpectedTitle: "Old title") })
            Assert.False((await Apply(guitar, first.Id, command)).Applied);
        await SkillGoals.EditStepAsync(db, first.Id, first.Steps[0].Id, new("Revised", null), today);
        Assert.False((await Apply(guitar, first.Id, new("step_done", first.Id, first.Steps[0].Id, ExpectedTitle: "Lesson one"))).Applied);
        await SkillGoals.SetPlacementAsync(db, second.Id, "focus");
        Assert.False((await Apply(guitar, first.Id, new("step_done", first.Id, first.Steps[0].Id))).Applied);
        Assert.False((await Apply(guitar, null, new("switch_focus", first.Id))).Applied);
        Assert.All(await db.SkillGoalSteps.ToListAsync(), s => Assert.Null(s.DoneOn));
        Assert.Empty(db.AppliedRequests);
    }

    [Fact]
    public async Task Ticking_a_step_replays_without_another_step_or_goal_being_completed()
    {
        var guitar = await Habit("Guitar");
        var goal = await Goal(guitar, "Course", "focus", "First", "Second");
        var command = new FocusGoalCommand("step_done", goal.Id, goal.Steps[0].Id);
        var request = Guid.NewGuid();
        Assert.True((await Apply(guitar, goal.Id, command, request, "mark next step done")).Applied);
        Assert.True((await SkillGoals.ReadFocusReplayAsync(db, guitar, goal.Id, request, "mark next step done", default))!.Applied);
        Assert.True((await Apply(guitar, goal.Id, command, request, "mark next step done")).Applied);
        Assert.False((await SkillGoals.ReadFocusReplayAsync(db, guitar, goal.Id, request, "add a goal", default))!.Applied);
        var row = (await SkillGoals.ReadFocusContextAsync(db, guitar, default))!.FocusedGoal!;
        Assert.Null(row.DoneOn);
        Assert.Equal(today, row.Steps[0].DoneOn);
        Assert.Null(row.Steps[1].DoneOn);
        Assert.Single(db.AppliedRequests);
    }

    [Fact]
    public async Task Backlog_only_creates_once_and_default_planning_values_agree_with_the_editor()
    {
        var guitar = await Habit("Guitar");
        var request = Guid.NewGuid();
        var command = new FocusGoalCommand("backlog_add", Title: "Learn the fretboard");
        Assert.True((await Apply(guitar, null, command, request)).Applied);
        var row = Assert.Single(await db.SkillGoals.ToListAsync());
        Assert.Equal(("backlog", "short", "trial", 250, today), (row.Placement, row.Horizon, row.PlanningTier, row.RewardXp, row.CreatedOn));
        Assert.True((await Apply(guitar, null, new("switch_focus", row.Id))).Applied);
        Assert.True((await Apply(guitar, null, command, request)).Applied);
        Assert.False((await Apply(guitar, null, command with { Title = "Another goal" }, request)).Applied);
        Assert.Single(db.SkillGoals);
        Assert.False((await Apply(guitar, row.Id, command with { Horizon = "season" })).Applied);
        Assert.True((await Apply(guitar, row.Id, command with { Title = "Play a recital", Horizon = "long" })).Applied);
        Assert.Equal("long", (await db.SkillGoals.SingleAsync(g => g.Title == "Play a recital")).Horizon);
        Assert.Equal(row.Id, (await SkillGoals.ReadFocusContextAsync(db, guitar, default))!.FocusedGoal!.Id);
    }

    [Fact]
    public async Task No_goal_can_be_created_on_an_archived_habit_or_by_mistake_with_an_omitted_baseline()
    {
        var guitar = await Habit("Guitar");
        (await db.Habits.FindAsync(guitar))!.Archived = true;
        await db.SaveChangesAsync();
        Assert.Null(await SkillGoals.ReadFocusContextAsync(db, guitar, default));
        Assert.False((await Apply(guitar, null, new("backlog_add", Title: "New goal"))).Applied);
        Assert.False((await Apply(guitar, null, new("backlog_add", Title: "New goal"), Guid.Empty)).Applied);
        Assert.Empty(db.AppliedRequests);
        const string omitted = """{"command":{"kind":"switch_focus","goalId":1},"requestId":"56928300-fb2b-47b6-8a4c-566a86b03262"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FocusGoalActionInput>(omitted, JsonSerializerOptions.Web));
    }

    public void Dispose() => db.Dispose();
}
