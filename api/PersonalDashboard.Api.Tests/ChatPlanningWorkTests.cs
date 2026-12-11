using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatPlanningWorkTests
{
    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Excludes_agent_work_and_PR_reviews_but_preserves_a_distinct_owner_decision()
    {
        await using var db = Database();
        var clock = new ClientClock(0);
        async Task Record(string title, string? ticket, string status) =>
            Assert.Equal(204, (await AgentLogStore.RecordAsync(db, new(Guid.NewGuid(), Guid.NewGuid(), title,
                "Local agent", status, ticket, clock.UtcNow, "Agent status, not an assignment"), default)).StatusCode);
        await Record("Assemble photos for the album", null, "started");
        await Record("Resolve calendar duplication", "BAE-31", "started");
        await Record("Update draft itinerary", null, "finished");
        await Record("Prepare launch outline", "BAE-45", "finished");
        var work = await AgentBriefOverlay.ReadAsync(null, db, default);
        var result = await ChatPlanningWork.ReadAsync(db, clock, work, [
            "Continue work on Assemble photos for the album", "Implement BAE-31", "Update draft itinerary",
            "Review PR for BAE-31", "Decide BAE-31 design direction", "Implement next stage for BAE-45", "Practice guitar"
        ], default);
        Assert.Equal(["Continue work on Assemble photos for the album", "Implement BAE-31", "Update draft itinerary", "Review PR for BAE-31"],
            result.AgentCoveredCandidates);
    }

    [Fact]
    public async Task Counts_only_currently_completed_plan_tasks_in_the_device_day_up_to_now()
    {
        await using var db = Database();
        var clock = new ClientClock(-120) { UtcNow = new DateTime(2026, 12, 14, 23, 30, 0, DateTimeKind.Utc) };
        var start = clock.TodayStartUtc;
        db.TodoItems.AddRange(
            new TodoItem { Title = "Current day despite UTC date", CompletedAt = start },
            new TodoItem { Title = "Just finished", CompletedAt = clock.UtcNow },
            new TodoItem { Title = "Yesterday", CompletedAt = start.AddSeconds(-1) },
            new TodoItem { Title = "Reopened", CompletedAt = null },
            new TodoItem { Title = "After now", CompletedAt = clock.UtcNow.AddMinutes(1) });
        await db.SaveChangesAsync();

        var result = await ChatPlanningWork.ReadAsync(db, clock, null, [], default);
        Assert.Equal(["Just finished", "Current day despite UTC date"], result.CompletedTodosToday);
        Assert.False(result.CompletedTodoListTruncated);
    }

    [Fact]
    public async Task Finds_today_completed_goals_after_focus_and_steps_on_open_goals_using_their_own_dates()
    {
        await using var db = Database();
        var clock = new ClientClock(-120) { UtcNow = new DateTime(2026, 12, 14, 23, 30, 0, DateTimeKind.Utc) };
        var writing = new Habit { Name = "Writing" };
        var singing = new Habit { Name = "Singing" };
        db.SkillGoals.AddRange(
            new SkillGoal { Habit = writing, Title = "Publish story", Placement = "backlog", DoneOn = clock.Today,
                Steps = [new() { Title = "Old outline", DoneOn = clock.Today.AddDays(-1) }] },
            new SkillGoal { Habit = singing, Title = "Prepare a set", Placement = "focus", Steps = [
                new() { Title = "Pick a key", DoneOn = clock.Today },
                new() { Title = "Rehearse second song" }] },
            new SkillGoal { Habit = singing, Title = "Future set", Placement = "backlog" },
            new SkillGoal { Habit = singing, Title = "Older set", DoneOn = clock.Today.AddDays(-1) });
        await db.SaveChangesAsync();

        var result = await ChatPlanningWork.ReadAsync(db, clock, null, [], default);
        Assert.Equal([new ChatPlanningWork.CompletedGoal("Writing", "Publish story")], result.CompletedGoalsToday);
        Assert.Equal([new ChatPlanningWork.CompletedStep("Singing", "Prepare a set", "Pick a key")],
            result.CompletedGoalStepsToday);
        Assert.False(result.CompletedGoalListTruncated);
        Assert.False(result.CompletedGoalStepListTruncated);
    }

    [Fact]
    public async Task Considers_agent_claims_beyond_the_shortened_overview_and_marks_partial_completion_history()
    {
        await using var db = Database();
        var clock = new ClientClock(0) { UtcNow = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc) };
        var work = new WorkBriefResult(clock.Today, null, [], [], []) {
            InProgress = Enumerable.Range(1, 30).Select(i => new BriefItem($"agent_{i}", $"Cover item {i}", "", [])
                { AgentLog = new("Agent", null, clock.UtcNow, null, null) }).ToList()
        };
        db.TodoItems.AddRange(Enumerable.Range(1, 25).Select(i => new TodoItem {
            Title = $"Completed {i}", CompletedAt = clock.TodayStartUtc.AddMinutes(i) }));
        await db.SaveChangesAsync();
        var result = await ChatPlanningWork.ReadAsync(db, clock, work, ["Cover item 30", "New item"], default);
        Assert.Equal(["Cover item 30"], result.AgentCoveredCandidates);
        Assert.Equal(24, result.CompletedTodosToday.Count);
        Assert.True(result.CompletedTodoListTruncated);
    }
}
