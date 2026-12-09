using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Endpoints;

public static partial class SkillGoals
{
    private sealed record GoalPlan(int HabitId, string Horizon, string Tier, string Placement,
        int? ParentGoalId, int? ChallengeId, int? CountTarget, string? CountUnit);

    private static int TierXp(string tier) => tier switch { "trial" => 250, "ordeal" => 600, "great-boss" => 1500, _ => 0 };
    private const string CountChanged = "The count changed on another device. Check the latest count and log again.";

    // Serialize focus handovers and goal moves (including parent changes). Reads remain lock-free.
    // The timer takes the same lock when capturing its target or crediting a practice session.
    internal static async Task<IDbContextTransaction> LockPlanningAsync(AppDbContext db)
    {
        var transaction = await db.Database.BeginTransactionAsync();
        if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520904)");
        return transaction;
    }

    private static async Task<string?> ApplyPlanAsync(AppDbContext db, SkillGoal goal, GoalPlan plan)
    {
        if (plan.Horizon is not ("short" or "medium" or "long")) return "choose a short, medium or long timeframe";
        if (TierXp(plan.Tier) == 0) return "choose a valid difficulty";
        var hasUnit = !string.IsNullOrWhiteSpace(plan.CountUnit);
        if (plan.CountTarget is <= 0 || plan.CountTarget.HasValue != hasUnit)
            return "a counted goal needs a positive target and a unit";
        if (plan.CountUnit?.Length > 40) return "the count unit must be 40 characters or fewer";
        if (plan.CountTarget < goal.CountValue) return "the target cannot be below the count already logged";
        if (goal.CountValue > 0 && plan.CountTarget is null) return "clear the count before removing its target";
        if (goal.DoneOn.HasValue && (plan.CountTarget != goal.CountTarget || plan.CountUnit != goal.CountUnit))
            return "reopen this goal before changing its count target";
        if (goal.DoneOn.HasValue && goal.PlanningTier != plan.Tier) return "reopen this goal before changing its difficulty";
        if (!await db.Habits.AnyAsync(h => h.Id == plan.HabitId && !h.Archived)) return "that habit no longer exists";
        if (plan.ChallengeId.HasValue && plan.ChallengeId != goal.ChallengeId &&
            !await db.Challenges.AnyAsync(c => c.Id == plan.ChallengeId && !c.Archived)) return "that challenge is unavailable";
        if (goal.Id != 0 && goal.HabitId != plan.HabitId &&
            await db.SkillGoals.AnyAsync(g => g.ParentGoalId == goal.Id)) return "a goal and its milestones must share a habit";
        if (plan.ParentGoalId.HasValue && (plan.ParentGoalId != goal.ParentGoalId || plan.HabitId != goal.HabitId))
        {
            var parentId = plan.ParentGoalId;
            var seen = new HashSet<int> { goal.Id };
            while (parentId is int ancestor)
            {
                if (!seen.Add(ancestor)) return "a goal cannot be its own ancestor";
                var parent = await db.SkillGoals.Where(g => g.Id == ancestor)
                    .Select(g => new { g.HabitId, g.ParentGoalId }).SingleOrDefaultAsync();
                if (parent is null || parent.HabitId != plan.HabitId) return "a parent goal must belong to the same habit";
                parentId = parent.ParentGoalId;
            }
        }

        var placement = goal.DoneOn.HasValue && plan.Placement == "done" ? "backlog" : plan.Placement;
        if (await ApplyPlacementAsync(db, goal, plan.HabitId, placement) is { } invalid) return invalid;
        goal.HabitId = plan.HabitId;
        goal.Horizon = plan.Horizon;
        // A completed goal keeps the XP actually awarded, including pre-migration rewards.
        if (!goal.DoneOn.HasValue) goal.RewardXp = TierXp(plan.Tier);
        goal.PlanningTier = plan.Tier;
        goal.ParentGoalId = plan.ParentGoalId;
        goal.ChallengeId = plan.ChallengeId;
        goal.CountTarget = plan.CountTarget;
        goal.CountUnit = plan.CountTarget.HasValue ? plan.CountUnit : null;
        return null;
    }

    private static async Task<string?> ApplyPlacementAsync(AppDbContext db, SkillGoal goal, int habitId, string placement)
    {
        if (placement is not ("focus" or "next" or "backlog")) return "choose focus, up next or backlog";
        if (goal.DoneOn.HasValue && placement != "backlog") return "reopen this goal before placing it";
        if (placement == "focus")
        {
            var previous = await db.SkillGoals.FirstOrDefaultAsync(g => g.HabitId == habitId && g.Id != goal.Id &&
                g.DoneOn == null && g.Placement == "focus");
            if (previous is not null)
            {
                previous.Placement = "next";
                // Free the filtered unique index before claiming it in this same transaction.
                await db.SaveChangesAsync();
            }
        }
        goal.Placement = placement;
        return null;
    }

    public static async Task<(GoalRow? Goal, string? Error)> SetPlacementAsync(AppDbContext db, int id, string placement)
    {
        await using var tx = await LockPlanningAsync(db);
        if (await LoadAsync(db, id) is not { } goal) return (null, null);
        if (goal.DoneOn.HasValue) return (null, "reopen this goal before placing it");
        if (await ApplyPlacementAsync(db, goal, goal.HabitId, placement) is { } invalid) return (null, invalid);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (Row(goal), null);
    }

    public static async Task<(GoalRow? Goal, string? Error)> SetCountAsync(AppDbContext db, int id, SkillGoalCount input)
    {
        await using var tx = await LockPlanningAsync(db);
        if (await LoadAsync(db, id) is not { } goal) return (null, null);
        if (input.RequestId == Guid.Empty) return (null, "the count request ID must be a valid UUID");
        if (input.RequestId is Guid receipt && await db.AppliedRequests.AnyAsync(r => r.Id == receipt))
            return (Row(goal), null);
        if (goal.DoneOn.HasValue || goal.CountTarget is null) return (null, "only an open counted goal can log progress");
        if (input.Value < 0 || input.Value > goal.CountTarget) return (null, "the count must be between zero and the target");
        // A legacy absolute PUT can be retried if the requested value is already present.
        // A distinct receipted action must never silently claim somebody else's increment.
        if (input.ExpectedValue != goal.CountValue && (input.RequestId.HasValue || input.Value != goal.CountValue))
            return (null, CountChanged);
        if (input.RequestId is Guid key) db.AppliedRequests.Add(new AppliedRequest { Id = key, AppliedAt = DateTimeOffset.UtcNow });
        goal.CountValue = input.Value;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (Row(goal), null);
    }
}
