using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Endpoints;

public record ManualFocusInput(int Minutes, Guid RequestId, int? SkillGoalId);

public static class FocusPractice
{
    public record TimerRow(int Id, int HabitId, string HabitName, long StartedAt, int? SkillGoalId, string? GoalTitle);
    public static async Task<IResult> StartAsync(AppDbContext db, int habitId, bool general, int? selectedGoalId, DateTimeOffset now)
    {
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        var habit = await db.Habits.AsNoTracking().FirstOrDefaultAsync(h => h.Id == habitId && !h.Archived);
        if (habit is null) return Results.NotFound();
        var timer = await db.HabitTimers.SingleOrDefaultAsync(t => t.HabitId == habitId);
        if (timer is null)
        {
            var active = general ? null : await db.SkillGoals.AsNoTracking()
                .SingleOrDefaultAsync(g => g.HabitId == habitId && g.Placement == "focus" && g.DoneOn == null);
            if (selectedGoalId.HasValue && selectedGoalId != active?.Id) return FocusChanged();
            timer = new HabitTimer { HabitId = habitId, StartedAt = now, SkillGoalId = active?.Id, GoalTitle = active?.Title };
            db.HabitTimers.Add(timer);
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return Results.Ok(new TimerRow(timer.Id, habitId, habit.Name, timer.StartedAt.ToUnixTimeMilliseconds(), timer.SkillGoalId, timer.GoalTitle));
    }

    static IResult FocusChanged() => Results.Conflict(new { message = "The active goal changed. Check the current goal and try again." });

    public static async Task<IResult> StopAsync(AppDbContext db, int habitId, int? timerId, DateTimeOffset now, DateOnly today)
    {
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        var timer = await db.HabitTimers.SingleOrDefaultAsync(t => t.HabitId == habitId);
        // A retry for an older session must never stop its successor on another device.
        if (timer is null || (timerId.HasValue && timerId != timer.Id))
            return Results.Ok(new { habitId, minutes = 0 });
        int minutes = Math.Max(0, (int)Math.Round((now - timer.StartedAt).TotalMinutes));
        db.HabitTimers.Remove(timer);
        if (minutes > 0) await HabitWrites.AddMinutesAsync(db, habitId, today, minutes, null, today);
        await RecordAsync(db, habitId, timer.SkillGoalId, timer.GoalTitle, timer.StartedAt, now, minutes);
        await tx.CommitAsync();
        return Results.Ok(new { habitId, minutes, habit = await ApiEndpoints.HabitRowAsync(db, today, habitId) });
    }

    public static async Task<IResult> LogAsync(AppDbContext db, int habitId, ManualFocusInput input, DateTimeOffset now, DateOnly today,
        Func<Task>? onApplied = null)
    {
        if (input.Minutes is < 1 or > 1440 || input.RequestId == Guid.Empty)
            return Results.BadRequest(new { message = "Enter 1 to 1440 minutes and a valid request ID." });
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        if (await db.AppliedRequests.AnyAsync(r => r.Id == input.RequestId)) return Results.NoContent();
        if (!await db.Habits.AnyAsync(h => h.Id == habitId && !h.Archived)) return Results.NotFound();
        if (await db.HabitTimers.AnyAsync(t => t.HabitId == habitId))
            return Results.Conflict(new { message = "Stop the running timer before logging practice manually." });

        string? title = null;
        if (input.SkillGoalId.HasValue)
        {
            title = await db.SkillGoals.Where(g => g.Id == input.SkillGoalId && g.HabitId == habitId
                && g.Placement == "focus" && g.DoneOn == null).Select(g => g.Title).SingleOrDefaultAsync();
            if (title is null) return FocusChanged();
        }

        var saved = await HabitWrites.AddMinutesAsync(db, habitId, today, input.Minutes, input.RequestId, today);
        if (saved == HabitWrites.Outcome.Applied)
        {
            await RecordAsync(db, habitId, input.SkillGoalId, title, null, now, input.Minutes);
            if (onApplied != null) await onApplied();
        }
        await tx.CommitAsync();
        return Results.NoContent();
    }

    static async Task RecordAsync(AppDbContext db, int habitId, int? goalId, string? title, DateTimeOffset? start, DateTimeOffset end, int minutes)
    {
        db.FocusSessions.Add(new FocusSession { HabitId = habitId, SkillGoalId = goalId, GoalTitle = title,
            StartedAt = start, EndedAt = end, Minutes = minutes });
        if (goalId is int id && minutes > 0 && await db.SkillGoals.FindAsync(id) is { } goal)
            goal.InvestedMinutes += minutes;
        await db.SaveChangesAsync();
    }
}
