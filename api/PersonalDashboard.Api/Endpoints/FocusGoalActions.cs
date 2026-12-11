using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Endpoints;

public sealed record FocusGoalChoice(int Id, string Title, string Placement);
public sealed record FocusGoalContext(int HabitId, string HabitName, SkillGoals.GoalRow? FocusedGoal,
    List<FocusGoalChoice> Alternatives);
public sealed record FocusGoalCommand(string Kind, int? GoalId = null, int? StepId = null,
    string? Title = null, string? Horizon = null, string? ExpectedTitle = null);
public sealed record FocusGoalActionInput([property: JsonRequired] int? ExpectedFocusGoalId,
    FocusGoalCommand? Command, Guid RequestId);
public sealed record FocusGoalResult(bool Applied, string Message, [property: JsonIgnore] int Status = 200);

public static partial class SkillGoals
{
    internal static async Task<FocusGoalContext?> ReadFocusContextAsync(AppDbContext db, int habitId, CancellationToken ct)
    {
        var habit = await db.Habits.AsNoTracking().Where(h => h.Id == habitId && !h.Archived)
            .Select(h => h.Name).SingleOrDefaultAsync(ct);
        if (habit == null) return null;
        // Read the open goal set and only the active goal's steps in one query. A switch
        // cannot appear half-applied, even with a large backlog that has steps of its own.
        var open = await db.SkillGoals.AsNoTracking().Where(g => g.HabitId == habitId && g.DoneOn == null)
            .Include(g => g.Steps.Where(s => db.SkillGoals.Any(f => f.Id == s.SkillGoalId && f.Placement == "focus")))
            .OrderBy(g => g.Placement == "backlog").ThenBy(g => g.Title).ThenBy(g => g.Id)
            .AsSingleQuery().ToListAsync(ct);
        var focused = open.SingleOrDefault(g => g.Placement == "focus");
        return new(habitId, habit, focused == null ? null : Row(focused),
            open.Where(g => g.Placement != "focus").Select(g => new FocusGoalChoice(g.Id, g.Title, g.Placement)).ToList());
    }

    // AppliedRequests is shared with offline habit and goal writes. Bind this receipt to its
    // intent as well, so a replay cannot use the same request ID to act on a different goal.
    // Store only a one-way fingerprint alongside it, never chat messages or goal titles.
    private static string ReceiptKey(Guid requestId) => "focus-goal.request.v1." + requestId.ToString("N");
    private static string Fingerprint(int habitId, int? expectedFocusGoalId, FocusGoalCommand? command, string? message)
    {
        var payload = JsonSerializer.Serialize(new { habitId, expectedFocusGoalId, command = message == null ? command : null, message });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    internal static Task<FocusGoalResult?> ReadFocusReplayAsync(AppDbContext db, int habitId, int? expectedFocusGoalId,
        Guid requestId, string message, CancellationToken ct) =>
        FocusReplayAsync(db, requestId, Fingerprint(habitId, expectedFocusGoalId, null, message), ct);

    private static async Task<FocusGoalResult?> FocusReplayAsync(AppDbContext db, Guid id, string fingerprint, CancellationToken ct)
    {
        if (!await db.AppliedRequests.AsNoTracking().AnyAsync(r => r.Id == id, ct)) return null;
        var key = ReceiptKey(id);
        var recorded = await db.AppSecrets.AsNoTracking().Where(r => r.Key == key).Select(r => r.Value).SingleOrDefaultAsync(ct);
        return recorded == fingerprint ? new(true, "This goal change was already saved.")
            : new(false, "This request was already used for a different change. Check your goal and try again.", 409);
    }

    internal static async Task<FocusGoalResult> ApplyFocusCommandAsync(AppDbContext db, int habitId, int? expectedFocusGoalId,
        FocusGoalCommand command, Guid requestId, DateOnly today, CancellationToken ct, string? message = null)
    {
        if (requestId == Guid.Empty || habitId <= 0 || expectedFocusGoalId is <= 0)
            return new(false, "Choose a habit and submit a valid goal request.", 400);
        var fingerprint = Fingerprint(habitId, expectedFocusGoalId, command, message);
        await using var tx = await LockPlanningAsync(db);
        if (await FocusReplayAsync(db, requestId, fingerprint, ct) is { } replay) return replay;
        // Deleting/archiving a habit through a different dashboard control cannot change
        // the habit between validation and the save.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT 1 FROM "Habits" WHERE "Id" = {habitId} FOR SHARE""", ct);
        var habit = await db.Habits.AsNoTracking().Where(h => h.Id == habitId && !h.Archived)
            .Select(h => h.Name).SingleOrDefaultAsync(ct);
        if (habit == null) return new(false, "This habit is no longer available.", 404);
        var focused = await db.SkillGoals.SingleOrDefaultAsync(g => g.HabitId == habitId && g.DoneOn == null &&
            g.Placement == "focus", ct);
        if (focused?.Id != expectedFocusGoalId)
            return new(false, "The focused goal changed. Check the current goal and try again.", 409);

        string reply;
        switch (command)
        {
            case { Kind: "step_done", GoalId: int goalId, StepId: int stepId, Title: null, Horizon: null }:
                if (goalId != focused?.Id || await db.SkillGoalSteps.SingleOrDefaultAsync(s =>
                    s.Id == stepId && s.SkillGoalId == goalId, ct) is not { } step)
                    return new(false, "That step no longer belongs to the focused goal. Choose a current step.", 409);
                if (command.ExpectedTitle != null && command.ExpectedTitle != step.Title)
                    return new(false, "That step was renamed. Check the current step and try again.", 409);
                reply = step.DoneOn.HasValue ? $"“{step.Title}” is already complete."
                    : $"Marked “{step.Title}” done for “{focused.Title}”.";
                SetStepDone(step, true, today);
                break;
            case { Kind: "switch_focus", GoalId: int targetId, StepId: null, Title: null, Horizon: null }:
                var target = await db.SkillGoals.SingleOrDefaultAsync(g => g.Id == targetId &&
                    g.HabitId == habitId && g.DoneOn == null, ct);
                if (target == null)
                    return new(false, "That goal is no longer available for this habit. Choose an open goal.", 409);
                if (command.ExpectedTitle != null && command.ExpectedTitle != target.Title)
                    return new(false, "That goal was renamed. Check its current title and try again.", 409);
                if (await ApplyPlacementAsync(db, target, habitId, "focus") is { } invalid)
                    return new(false, invalid, 409);
                reply = $"“{target.Title}” is in focus for {habit}.";
                if (focused != null && focused.Id != target.Id) reply += $" “{focused.Title}” moved to Up next.";
                break;
            case { Kind: "backlog_add", GoalId: null, StepId: null, Title: { } title, ExpectedTitle: null } when !title.Any(char.IsControl):
                var created = await CreateUnderPlanningLockAsync(db, new(habitId, title, null, null, Horizon: command.Horizon), today);
                if (created.Goal == null) return new(false, created.Error ?? "The goal could not be added.", 400);
                reply = $"Added “{created.Goal.Title}” to the {habit} backlog.";
                break;
            default:
                return new(false, "Choose a step, a backlog goal title, or a goal to focus.", 400);
        }
        db.AppliedRequests.Add(new AppliedRequest { Id = requestId, AppliedAt = DateTimeOffset.UtcNow });
        db.AppSecrets.Add(new AppSecret { Key = ReceiptKey(requestId), Value = fingerprint });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, reply);
    }

    private static void MapFocusGoalActions(RouteGroupBuilder api)
    {
        api.MapGet("/habits/{habitId:int}/focus-goals", async (int habitId, AppDbContext db, CancellationToken ct) =>
            await ReadFocusContextAsync(db, habitId, ct) is { } context ? Results.Ok(context)
                : Results.NotFound(new { error = "This habit is no longer available." }));
        api.MapPost("/habits/{habitId:int}/focus-goals/actions", async (int habitId, FocusGoalActionInput input,
            AppDbContext db, HttpRequest req, CancellationToken ct) => {
            var result = input.Command == null ? new FocusGoalResult(false, "Choose a goal action.", 400)
                : await ApplyFocusCommandAsync(db, habitId, input.ExpectedFocusGoalId, input.Command,
                    input.RequestId, ClientClock.From(req).Today, ct);
            return result.Applied ? Results.Ok(result)
                : Results.Json(new { result.Applied, result.Message, error = result.Message }, statusCode: result.Status);
        });
    }
}
