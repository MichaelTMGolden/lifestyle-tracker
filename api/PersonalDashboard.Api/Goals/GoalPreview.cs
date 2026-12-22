using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Goals;

public record GoalPreviewRequest(int? GoalId, List<int>? HabitIds, bool CountAllTime, DateOnly? StartDate, int TargetMinutes);

public record GoalPreviewResult(
    int TotalMinutes, int RecentMinutes, int RemainingMinutes, double Progress,
    List<GoalSourceDto> Sources);

// Compare the editable fields, not pace or logged minutes. Logging a new session
// while the form is open must not make an otherwise valid edit stale.
public record GoalEditSnapshot(string Name, int TargetMinutes, string? ColorHex, DateOnly? StartDate,
    DateOnly? TargetDate, bool CountAllTime, bool SetupPending, bool Archived, List<int>? SourceHabitIds)
{
    public bool Matches(Goal goal) => Name == goal.Name && TargetMinutes == goal.TargetMinutes
        && ColorHex == goal.ColorHex && StartDate == goal.StartDate && TargetDate == goal.TargetDate
        && CountAllTime == goal.CountAllTime && SetupPending == goal.SetupPending && Archived == goal.Archived
        && SourceHabitIds is not null && SourceHabitIds.ToHashSet().SetEquals(goal.Sources.Select(s => s.HabitId));
}

public static class HourGoalWrites
{
    // Keep comparison and mutation in the same transaction across devices.
    // The test provider has no transactions.
    internal static async Task<IDbContextTransaction?> LockAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Database.IsRelational()) return null;
        var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520927)", ct);
            return tx;
        }
        catch
        {
            if (tx != null) await tx.DisposeAsync();
            throw;
        }
    }
}

public static class HourGoalPins
{
    public static async Task<bool> SetAsync(AppDbContext db, int goalId, bool pinned, CancellationToken ct = default)
    {
        await using var tx = await HourGoalWrites.LockAsync(db, ct);
        if (!await db.Goals.AsNoTracking().AnyAsync(g => g.Id == goalId && (!pinned || (!g.SetupPending && !g.Archived)), ct)) return false;
        var pin = await db.HourGoalPins.FirstOrDefaultAsync(p => p.GoalId == goalId, ct);
        if (pinned && pin == null)
        {
            var order = (await db.HourGoalPins.MaxAsync(p => (int?)p.SortOrder, ct) ?? 0) + 1;
            db.HourGoalPins.Add(new HourGoalPin { GoalId = goalId, SortOrder = order, UpdatedAt = DateTimeOffset.UtcNow });
        }
        else if (!pinned && pin != null)
        {
            db.HourGoalPins.Remove(pin);
        }
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return true;
    }
}

public static class GoalPreview
{
    /// <summary>
    /// Unsaved contribution total. Reads logs and returns. Does not insert, stamp
    /// completion, or save.
    /// </summary>
    public static async Task<GoalPreviewResult> ComputeAsync(AppDbContext db, GoalPreviewRequest input, DateOnly today, CancellationToken ct = default)
    {
        if (input.GoalId is int goalId && !await db.Goals.AsNoTracking().AnyAsync(g => g.Id == goalId, ct))
            throw new ArgumentException("This target is no longer available.");
        var ids = (input.HabitIds ?? []).Distinct().ToList();
        if (ids.Any(id => id <= 0)) throw new ArgumentException("Choose habits from this dashboard.");
        var habits = ids.Count == 0
            ? []
            : await db.Habits.AsNoTracking().Where(h => ids.Contains(h.Id)).Select(h => new { h.Id, h.Name }).ToListAsync(ct);
        if (habits.Count != ids.Count)
            throw new ArgumentException("Choose habits from this dashboard.");

        var countFrom = input.CountAllTime ? DateOnly.MinValue : input.StartDate ?? today;
        var weekAgo = today.AddDays(-6);
        var logs = ids.Count == 0
            ? []
            : await db.HabitLogs.AsNoTracking()
                .Where(l => ids.Contains(l.HabitId) && l.Minutes > 0)
                .Select(l => new { l.HabitId, l.Date, l.Minutes })
                .ToListAsync(ct);
        var byHabit = logs.GroupBy(l => l.HabitId).ToDictionary(g => g.Key, g => g.Select(x => (x.Date, x.Minutes)).ToList());
        var names = habits.ToDictionary(h => h.Id, h => h.Name);
        var sources = ids.Select(id =>
        {
            var rows = byHabit.GetValueOrDefault(id) ?? [];
            return new GoalSourceDto(id, names[id], GoalMinuteFilter.SumOnOrAfter(rows, countFrom));
        }).OrderByDescending(s => s.Minutes).ToList();
        var total = sources.Sum(s => s.Minutes);
        var recent = ids.Sum(id => GoalMinuteFilter.SumOnOrAfter(
            (byHabit.GetValueOrDefault(id) ?? []).Where(l => l.Date >= countFrom && l.Date <= today), weekAgo));
        var target = Math.Max(0, input.TargetMinutes);
        var remaining = Math.Max(0, target - total);
        var progress = target > 0 ? Math.Min(1.0, total / (double)target) : 0;
        return new GoalPreviewResult(total, recent, remaining, progress, sources);
    }
}
