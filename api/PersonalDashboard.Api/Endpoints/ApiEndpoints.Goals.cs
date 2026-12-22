using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Alerts;
using PersonalDashboard.Api.Challenges;
using PersonalDashboard.Api.Garmin;
using PersonalDashboard.Api.Goals;
using PersonalDashboard.Api.Health;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Nutrition;
using PersonalDashboard.Api.Reviews;
using PersonalDashboard.Api.Schedule;

namespace PersonalDashboard.Api.Endpoints;

public record GoalInput(string Name, int TargetHours, string? ColorHex, DateOnly? StartDate, List<int>? SourceHabitIds, DateOnly? TargetDate = null, bool CountAllTime = false,
    bool SetupPending = false, int? TargetMinutes = null, GoalEditSnapshot? Expected = null);

public record GoalPinInput(bool Pinned);

// Hour goals fed by habits.
public static partial class ApiEndpoints
{
    private static void MapGoals(RouteGroupBuilder api)
    {
        // --- Goals (hour targets fed by one or more skills) ---
        api.MapGet("/goals", (AppDbContext db, HttpRequest req) =>
            GoalPacingService.ComputeAsync(db, ClientClock.From(req).Today));

        api.MapPost("/goals/preview", async (GoalPreviewRequest input, AppDbContext db, HttpRequest req, CancellationToken ct) =>
        {
            try
            {
                var result = await GoalPreview.ComputeAsync(db, input, ClientClock.From(req).Today, ct);
                return Results.Ok(result);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPut("/goals/{id:int}/pin", async (int id, GoalPinInput input, AppDbContext db, CancellationToken ct) =>
        {
            var saved = await HourGoalPins.SetAsync(db, id, input.Pinned, ct);
            return saved ? Results.Ok(new { goalId = id, pinned = input.Pinned }) : Results.NotFound();
        });

        api.MapPost("/goals", async (GoalInput input, AppDbContext db, HttpRequest req) =>
        {
            // A setup goal (the combined Music practice hours goal) keeps target, period and
            // start date unset until the owner chooses them; nothing is defaulted.
            var setup = input.SetupPending;
            if (!await ValidInputsAsync(db, input) || (!setup && RequestedMinutes(input, null) <= 0))
                return Results.BadRequest(new { error = "A name, a positive target and at least one habit are required." });
            var goal = new Goal
            {
                Name = input.Name,
                TargetMinutes = setup ? 0 : RequestedMinutes(input, null),
                ColorHex = input.ColorHex,
                StartDate = setup ? null : input.StartDate ?? ClientClock.From(req).Today,  // default: created-on date
                TargetDate = setup ? null : input.TargetDate,
                SetupPending = setup,
                CountAllTime = input.CountAllTime,
                Sources = (input.SourceHabitIds ?? new())
                    .Distinct().Select(hid => new GoalSource { HabitId = hid }).ToList(),
            };
            db.Goals.Add(goal);
            await db.SaveChangesAsync();
            return Results.Created($"/api/goals/{goal.Id}", new { goal.Id });
        });

        api.MapPut("/goals/{id:int}", UpdateHourGoalAsync);

        api.MapDelete("/goals/{id:int}", async (int id, AppDbContext db) =>
        {
            await using var tx = await HourGoalWrites.LockAsync(db);
            var goal = await db.Goals.FindAsync(id);
            if (goal is null) return Results.NotFound();
            db.Goals.Remove(goal);
            await db.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            return Results.NoContent();
        });

        // Retire a completed goal into the Completed section (and back).
        api.MapPut("/goals/{id:int}/archive", async (int id, AppDbContext db, HttpRequest req) =>
        {
            await using var tx = await HourGoalWrites.LockAsync(db);
            var goal = await db.Goals.FindAsync(id);
            if (goal is null) return Results.NotFound();
            if (goal.SetupPending) return Results.BadRequest(new { error = "Finish setup before retiring this goal." });
            goal.Archived = true;
            goal.CompletedOn ??= ClientClock.From(req).Today; // retiring effectively marks it done
            await db.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            return Results.Ok(new { goal.Id, goal.Archived });
        });

        api.MapPut("/goals/{id:int}/unarchive", async (int id, AppDbContext db) =>
        {
            await using var tx = await HourGoalWrites.LockAsync(db);
            var goal = await db.Goals.FindAsync(id);
            if (goal is null) return Results.NotFound();
            goal.Archived = false;
            await db.SaveChangesAsync();
            if (tx != null) await tx.CommitAsync();
            return Results.Ok(new { goal.Id, goal.Archived });
        });
    }

    internal static async Task<IResult> UpdateHourGoalAsync(int id, GoalInput input, AppDbContext db)
    {
        await using var tx = await HourGoalWrites.LockAsync(db);
        var goal = await db.Goals.Include(g => g.Sources).FirstOrDefaultAsync(g => g.Id == id);
        if (goal is null) return Results.NotFound();
        if (input.Expected is { } original && !original.Matches(goal))
            return Results.Conflict(new { error = "Another device changed this goal. Reopen it to review the latest values before saving." });

        var target = RequestedMinutes(input, goal);
        if (input.SetupPending || target <= 0 || !await ValidInputsAsync(db, input))
            return Results.BadRequest(new { error = "A name, a positive target and at least one habit are required." });
        if (goal.SetupPending && input.StartDate is null)
            return Results.BadRequest(new { error = "Choose a start date to finish setup." });

        goal.Name = input.Name;
        goal.TargetMinutes = target;
        goal.ColorHex = input.ColorHex;
        goal.StartDate = input.StartDate ?? goal.StartDate;
        goal.TargetDate = input.TargetDate;
        goal.CountAllTime = input.CountAllTime;
        goal.SetupPending = false;
        // Keep unchanged association IDs, even when display order changes.
        var chosen = input.SourceHabitIds!.ToHashSet();
        foreach (var link in goal.Sources.ToList())
            if (!chosen.Remove(link.HabitId)) db.GoalSources.Remove(link);
        foreach (var habitId in chosen)
            goal.Sources.Add(new GoalSource { HabitId = habitId });
        await db.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();
        return Results.Ok(new { goal.Id });
    }

    static int RequestedMinutes(GoalInput input, Goal? existing)
    {
        if (input.TargetMinutes is int exact) return exact;
        var hours = Math.Max(0, input.TargetHours);
        if (existing != null && existing.TargetMinutes % 60 != 0 && hours == existing.TargetMinutes / 60)
            return existing.TargetMinutes;
        return hours <= int.MaxValue / 60 ? hours * 60 : 0;
    }

    static async Task<bool> ValidInputsAsync(AppDbContext db, GoalInput input)
    {
        var ids = (input.SourceHabitIds ?? []).Distinct().ToList();
        return !string.IsNullOrWhiteSpace(input.Name) && ids.Count > 0 && ids.All(id => id > 0)
            && await db.Habits.CountAsync(h => ids.Contains(h.Id)) == ids.Count;
    }
}
