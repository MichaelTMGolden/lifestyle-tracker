using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Challenges;

public record ChallengeEntryDto(int Id, DateOnly Date, double Amount, string? Label, bool IsSlip = false);

/// <summary>
/// A challenge plus its computed progress. The headline figure depends on the
/// mode: Daily-strict reports the current consecutive-day streak; Daily-forgiving
/// reports distinct days done; Quantity reports the summed amount.
/// </summary>
public record ChallengeDto(
    int Id, string Name, string Mode, int Target, string? Unit, bool Strict,
    DateOnly StartDate, DateOnly? TargetDate, bool Completed, DateTimeOffset? CompletedAt,
    bool Archived, string? ColorHex,
    int DaysDone, int CurrentStreak, double Total, double Progress, bool IsComplete,
    List<ChallengeEntryDto> Entries, string Kind = "do", int BestStreak = 0);

/// <summary>
/// Pure progress computation for a <see cref="Challenge"/>. Everything is derived
/// from the date-stamped entries — so filling a past gap repairs a strict chain
/// automatically (the consecutive run is recomputed from the actual dates).
///
/// Two kinds of Daily challenge:
/// <list type="bullet">
/// <item>"do": a day counts when it has an entry (ticked).</item>
/// <item>"avoid": every past day since the start counts as clean unless a slip
/// is logged; today counts once confirmed clean (a non-slip entry), so an
/// unlogged day never breaks a chain.</item>
/// </list>
/// A strict chain is finished once its best run reaches the target, so a slip
/// after finishing never takes the finish away.
/// </summary>
public static class ChallengeProgress
{
    public const string KindDo = "do";
    public const string KindAvoid = "avoid";

    public record Computed(int DaysDone, int CurrentStreak, int BestStreak, double Total, double Progress, bool IsComplete);

    public static string NormalizeKind(string? kind) =>
        string.Equals(kind?.Trim(), KindAvoid, StringComparison.OrdinalIgnoreCase) ? KindAvoid : KindDo;

    public static bool IsAvoid(Challenge c) => c.Mode == ChallengeMode.Daily && NormalizeKind(c.Kind) == KindAvoid;

    /// <summary>The days that count: ticked days ("do"), or clean days ("avoid").</summary>
    public static HashSet<DateOnly> CountedDays(Challenge c, DateOnly today)
    {
        if (!IsAvoid(c)) return c.Entries.Where(e => !e.IsSlip).Select(e => e.Date).ToHashSet();

        var slips = c.Entries.Where(e => e.IsSlip).Select(e => e.Date).ToHashSet();
        var confirmed = c.Entries.Where(e => !e.IsSlip).Select(e => e.Date).ToHashSet();
        var clean = new HashSet<DateOnly>();
        for (var d = c.StartDate; d < today; d = d.AddDays(1))
            if (!slips.Contains(d)) clean.Add(d);
        if (c.StartDate <= today && confirmed.Contains(today) && !slips.Contains(today)) clean.Add(today);
        return clean;
    }

    public static Computed Compute(Challenge c, DateOnly today)
    {
        var dates = CountedDays(c, today);
        var daysDone = dates.Count;
        // A slip today breaks the chain now, not tomorrow; an unlogged today just leaves it open.
        var slippedToday = IsAvoid(c) && c.Entries.Any(e => e.IsSlip && e.Date == today);
        var streak = slippedToday ? 0 : CurrentStreak(dates, today);
        var best = BestStreak(dates);
        var total = c.Entries.Where(e => !e.IsSlip).Sum(e => e.Amount);

        double progress;
        bool complete;
        if (c.Mode == ChallengeMode.Quantity)
        {
            progress = c.Target > 0 ? total / c.Target : 0;
            complete = total >= c.Target;
        }
        else if (c.Strict || IsAvoid(c))
        {
            complete = best >= c.Target;
            progress = complete ? 1 : c.Target > 0 ? (double)streak / c.Target : 0;
        }
        else // Daily forgiving
        {
            progress = c.Target > 0 ? (double)daysDone / c.Target : 0;
            complete = daysDone >= c.Target;
        }
        return new Computed(daysDone, streak, best, total, Math.Min(progress, 1.0), complete);
    }

    /// <summary>Consecutive counted days ending today (or yesterday if today isn't counted yet).</summary>
    private static int CurrentStreak(HashSet<DateOnly> dates, DateOnly today)
    {
        var d = today;
        if (!dates.Contains(d)) d = d.AddDays(-1);
        var n = 0;
        while (dates.Contains(d)) { n++; d = d.AddDays(-1); }
        return n;
    }

    /// <summary>The longest run of consecutive counted days.</summary>
    private static int BestStreak(HashSet<DateOnly> dates)
    {
        var best = 0;
        foreach (var d in dates)
        {
            if (dates.Contains(d.AddDays(-1))) continue; // not the start of a run
            var n = 0;
            while (dates.Contains(d.AddDays(n))) n++;
            best = Math.Max(best, n);
        }
        return best;
    }

    public static ChallengeDto ToDto(Challenge c, DateOnly today)
    {
        var p = Compute(c, today);
        var entries = c.Entries
            .OrderBy(e => e.Date).ThenBy(e => e.Id)
            .Select(e => new ChallengeEntryDto(e.Id, e.Date, e.Amount, e.Label, e.IsSlip))
            .ToList();
        return new ChallengeDto(
            c.Id, c.Name, c.Mode.ToString(), c.Target, c.Unit, c.Strict,
            c.StartDate, c.TargetDate, c.Completed, c.CompletedAt, c.Archived, c.ColorHex,
            p.DaysDone, p.CurrentStreak, p.Total, p.Progress, p.IsComplete, entries,
            c.Mode == ChallengeMode.Daily ? NormalizeKind(c.Kind) : KindDo, p.BestStreak);
    }

    /// <summary>
    /// Keep the stored Completed/CompletedAt flag in sync with current progress.
    /// Setting on first reaching target, and clearing if a retroactive edit drops
    /// it back below — so un-logging a mistake un-completes cleanly.
    /// </summary>
    public static void ApplyCompletion(Challenge c, DateOnly today, DateTimeOffset now)
    {
        var complete = Compute(c, today).IsComplete;
        if (complete && !c.Completed) { c.Completed = true; c.CompletedAt = now; }
        else if (!complete && c.Completed) { c.Completed = false; c.CompletedAt = null; }
    }
}
