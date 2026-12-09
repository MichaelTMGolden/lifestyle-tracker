using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class SkillGoalTests
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    private static async Task<(AppDbContext Db, int HabitId)> Setup()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var h = new Habit { Name = "Guitar" };
        db.Habits.Add(h);
        await db.SaveChangesAsync();
        return (db, h.Id);
    }

    [Fact]
    public async Task A_goal_is_made_with_its_steps_in_order()
    {
        var (db, habit) = await Setup();
        var (g, error) = await SkillGoals.CreateAsync(db, new(habit, "  Learn the solo ", null, ["Intro", " ", "Bends", "Full speed"]), Today);
        Assert.Null(error);
        Assert.Equal("Learn the solo", g!.Title);
        Assert.Equal(Today, g.CreatedOn);
        Assert.Null(g.DoneOn);
        Assert.Equal(["Intro", "Bends", "Full speed"], g.Steps.Select(s => s.Title));
    }

    [Fact]
    public async Task Bad_input_is_refused()
    {
        var (db, habit) = await Setup();
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(habit, " ", null, null), Today)).Error);
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(habit, new string('x', 121), null, null), Today)).Error);
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(habit, "ok", new string('x', 501), null), Today)).Error);
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(habit, "ok", null, Enumerable.Repeat("s", 31).ToList()), Today)).Error);
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(habit + 99, "ok", null, null), Today)).Error);
        Assert.False(await db.SkillGoals.AnyAsync());
    }

    [Fact]
    public async Task A_backlog_can_grow_without_activating_any_goals()
    {
        var (db, habit) = await Setup();
        for (var i = 0; i < 50; i++) Assert.Null((await SkillGoals.CreateAsync(db, new(habit, $"G{i}", null, null), Today)).Error);
        Assert.Equal(50, await db.SkillGoals.CountAsync(g => g.Placement == "backlog"));
    }

    [Fact]
    public async Task Reaching_keeps_the_first_date_and_reopening_clears_it()
    {
        var (db, habit) = await Setup();
        var (g, _) = await SkillGoals.CreateAsync(db, new(habit, "Finish the song", null, null), Today);
        Assert.Equal(Today, (await SkillGoals.SetDoneAsync(db, g!.Id, true, Today)).Goal!.DoneOn);
        Assert.Equal(Today, (await SkillGoals.SetDoneAsync(db, g.Id, true, Today.AddDays(2))).Goal!.DoneOn);
        Assert.Null((await SkillGoals.SetDoneAsync(db, g.Id, false, Today)).Goal!.DoneOn);
        Assert.Null((await SkillGoals.SetDoneAsync(db, 999, true, Today)).Goal);
    }

    [Fact]
    public async Task Steps_are_added_ticked_renamed_and_removed()
    {
        var (db, habit) = await Setup();
        var (g, _) = await SkillGoals.CreateAsync(db, new(habit, "Learn the solo", null, ["Intro"]), Today);
        var (added, _) = await SkillGoals.AddStepAsync(db, g!.Id, new("Outro"));
        Assert.Equal(["Intro", "Outro"], added!.Steps.Select(s => s.Title));

        var outro = added.Steps[1].Id;
        var (ticked, _) = await SkillGoals.EditStepAsync(db, g.Id, outro, new(null, true), Today);
        Assert.Equal(Today, ticked!.Steps[1].DoneOn);
        var (renamed, _) = await SkillGoals.EditStepAsync(db, g.Id, outro, new("Outro at tempo", null), Today);
        Assert.Equal("Outro at tempo", renamed!.Steps[1].Title);
        Assert.Equal(Today, renamed.Steps[1].DoneOn);
        var (unticked, _) = await SkillGoals.EditStepAsync(db, g.Id, outro, new(null, false), Today);
        Assert.Null(unticked!.Steps[1].DoneOn);

        Assert.NotNull((await SkillGoals.EditStepAsync(db, g.Id, outro, new(" ", null), Today)).Error);
        var removed = await SkillGoals.RemoveStepAsync(db, g.Id, outro);
        Assert.Equal(["Intro"], removed!.Steps.Select(s => s.Title));
        Assert.Equal(1, await db.SkillGoalSteps.CountAsync());
    }

    [Fact]
    public async Task A_step_of_another_goal_is_not_found()
    {
        var (db, habit) = await Setup();
        var (a, _) = await SkillGoals.CreateAsync(db, new(habit, "A", null, ["a1"]), Today);
        var (b, _) = await SkillGoals.CreateAsync(db, new(habit, "B", null, null), Today);
        var r = await SkillGoals.EditStepAsync(db, b!.Id, a!.Steps[0].Id, new(null, true), Today);
        Assert.Null(r.Goal);
        Assert.Null(r.Error);
        Assert.Null(await SkillGoals.RemoveStepAsync(db, b.Id, a.Steps[0].Id));
    }

    [Fact]
    public async Task Steps_stop_at_the_limit()
    {
        var (db, habit) = await Setup();
        var (g, _) = await SkillGoals.CreateAsync(db, new(habit, "Big", null, Enumerable.Range(0, SkillGoals.MaxSteps).Select(i => $"s{i}").ToList()), Today);
        Assert.NotNull((await SkillGoals.AddStepAsync(db, g!.Id, new("too many"))).Error);
    }

    [Fact]
    public async Task Editing_changes_the_name_and_note()
    {
        var (db, habit) = await Setup();
        var (g, _) = await SkillGoals.CreateAsync(db, new(habit, "Song", "draft", null), Today);
        var (edited, _) = await SkillGoals.EditAsync(db, g!.Id, new("Finish 'Night Drive'", "  "));
        Assert.Equal("Finish 'Night Drive'", edited!.Title);
        Assert.Null(edited.Note);
    }

    [Fact]
    public async Task Replacing_focus_moves_only_that_habits_previous_goal()
    {
        var (db, habit) = await Setup();
        var running = new Habit { Name = "Running" };
        db.Add(running);
        await db.SaveChangesAsync();
        var (first, _) = await SkillGoals.CreateAsync(db, new(habit, "Solo", null, null, Placement: "focus"), Today);
        var (run, _) = await SkillGoals.CreateAsync(db, new(running.Id, "Race", null, null, Placement: "focus"), Today);
        var (second, _) = await SkillGoals.CreateAsync(db, new(habit, "Picking", null, null), Today);
        await SkillGoals.SetPlacementAsync(db, second!.Id, "focus");
        Assert.Equal("next", (await db.SkillGoals.FindAsync(first!.Id))!.Placement);
        Assert.Equal("focus", (await db.SkillGoals.FindAsync(run!.Id))!.Placement);
        Assert.Equal("focus", (await db.SkillGoals.FindAsync(second.Id))!.Placement);
    }

    [Fact]
    public async Task Count_is_guarded_respects_retry_and_rewards_only_on_explicit_completion()
    {
        var (db, habit) = await Setup();
        var (goal, _) = await SkillGoals.CreateAsync(db, new(habit, "Course", null, null,
            Horizon: "long", Tier: "great-boss", Placement: "focus", CountTarget: 2, CountUnit: "lessons"), Today);
        var id = goal!.Id;
        Assert.NotNull((await SkillGoals.SetDoneAsync(db, id, true, Today)).Error);
        Assert.Equal(1, (await SkillGoals.SetCountAsync(db, id, new(1, 0))).Goal!.CountValue);
        Assert.Equal(1, (await SkillGoals.SetCountAsync(db, id, new(1, 0))).Goal!.CountValue);
        Assert.NotNull((await SkillGoals.SetCountAsync(db, id, new(2, 0))).Error);
        Assert.Null((await SkillGoals.SetCountAsync(db, id, new(2, 1))).Goal!.DoneOn);
        var completed = (await SkillGoals.SetDoneAsync(db, id, true, Today)).Goal!;
        Assert.Equal(("done", 1500), (completed.Placement, completed.RewardXp));
        Assert.Equal("backlog", (await SkillGoals.SetDoneAsync(db, id, false, Today)).Goal!.Placement);
    }

    [Fact]
    public async Task Count_distinguishes_a_replay_from_two_devices_logging_at_the_same_time()
    {
        var (db, habit) = await Setup();
        var (goal, _) = await SkillGoals.CreateAsync(db, new(habit, "Course", null, null, CountTarget: 3, CountUnit: "lessons"), Today);
        var first = new SkillGoalCount(1, 0, Guid.NewGuid());
        var second = new SkillGoalCount(1, 0, Guid.NewGuid());
        Assert.Null((await SkillGoals.SetCountAsync(db, goal!.Id, first)).Error);
        Assert.NotNull((await SkillGoals.SetCountAsync(db, goal.Id, second)).Error);
        // After refreshing, the second device can apply its distinct lesson.
        Assert.Equal(2, (await SkillGoals.SetCountAsync(db, goal.Id, second with { Value = 2, ExpectedValue = 1 })).Goal!.CountValue);
        // Retrying the first request after a later increment never winds the count back.
        Assert.Equal(2, (await SkillGoals.SetCountAsync(db, goal.Id, first)).Goal!.CountValue);
    }

    [Fact]
    public async Task Linked_milestones_reject_cycles_and_cross_habit_parents()
    {
        var (db, habit) = await Setup();
        var reading = new Habit { Name = "Reading" };
        db.Add(reading);
        await db.SaveChangesAsync();
        var parent = (await SkillGoals.CreateAsync(db, new(habit, "Parent", null, null), Today)).Goal!;
        var child = (await SkillGoals.CreateAsync(db, new(habit, "Child", null, null, ParentGoalId: parent.Id), Today)).Goal!;
        Assert.NotNull((await SkillGoals.EditAsync(db, parent.Id, new("Parent", null, Horizon: "short", ParentGoalId: child.Id))).Error);
        Assert.NotNull((await SkillGoals.EditAsync(db, parent.Id, new("Parent", null, HabitId: reading.Id, Horizon: "short"))).Error);
        Assert.NotNull((await SkillGoals.CreateAsync(db, new(reading.Id, "Another child", null, null, ParentGoalId: parent.Id), Today)).Error);
    }
}
