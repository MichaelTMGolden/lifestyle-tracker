using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Goals;

namespace PersonalDashboard.Api.Alerts;

// Personal targets come from the same settings used by the dashboard.

/// <summary>Z-score anomalies on key metrics vs the trailing-28-day mean ± stddev.</summary>
public class MetricAnomalyDetector : IAlertDetector
{
    private static readonly (string Key, string Label, string Unit)[] Metrics =
    {
        ("resting_hr", "Resting HR", "bpm"),
        ("hrv", "HRV", "ms"),
        ("sleep_score", "Sleep score", ""),
        ("stress_avg", "Stress", ""),
    };

    public async Task<IEnumerable<Alert>> DetectAsync(AlertContext ctx, CancellationToken ct = default)
    {
        if (await ctx.Db.LightDays.AsNoTracking().AnyAsync(d => d.Date == ctx.Today || d.Date == ctx.Today.AddDays(-1), ct))
            return Array.Empty<Alert>();

        var alerts = new List<Alert>();
        var since = new DateTimeOffset(ctx.Today.AddDays(-29).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        foreach (var (key, label, unit) in Metrics)
        {
            var samples = await ctx.Db.MetricSamples
                .Where(m => m.MetricKey == key && m.RecordedAt >= since)
                .Select(m => new { m.RecordedAt, m.Value })
                .ToListAsync(ct);
            if (samples.Count == 0) continue;

            var byDay = samples
                .GroupBy(s => DateOnly.FromDateTime(s.RecordedAt.UtcDateTime.Date))
                .ToDictionary(g => g.Key, g => g.Average(x => x.Value));
            if (!byDay.TryGetValue(ctx.Today, out var todayVal)) continue;

            var baseline = byDay.Where(kv => kv.Key < ctx.Today).Select(kv => kv.Value).ToList();
            if (baseline.Count < 7) continue; // not enough history to judge

            var mean = baseline.Average();
            var sd = Math.Sqrt(baseline.Sum(v => (v - mean) * (v - mean)) / baseline.Count);
            if (sd < 1e-6) continue;

            var z = (todayVal - mean) / sd;
            if (Math.Abs(z) < 2) continue;

            var kind = z > 0 ? "MetricSpike" : "MetricDrop";
            var unitSuffix = unit.Length > 0 ? " " + unit : "";
            var low = Math.Round(mean - sd);
            var high = Math.Round(mean + sd);
            alerts.Add(new Alert
            {
                Kind = kind, Severity = Math.Abs(z) >= 3 ? "Urgent" : "Watch",
                SubjectType = "Metric", SubjectKey = key,
                Title = $"{label} {Math.Round(todayVal)}{unitSuffix}",
                Detail = $"Your usual is {low:0}–{high:0}{unitSuffix}.",
                Value = Math.Round(todayVal, 1), ExpectedLow = low, ExpectedHigh = high,
                ForDate = ctx.Today, DetectedAt = ctx.Now,
                DedupeKey = $"{kind}:{key}:{ctx.Today:yyyy-MM-dd}",
            });
        }
        return alerts;
    }
}

/// <summary>Accumulated sleep deficit over the trailing 7 days vs an 8h/night target.</summary>
public class SleepDebtDetector : IAlertDetector
{
    private const double DebtThresholdHours = 5;

    public async Task<IEnumerable<Alert>> DetectAsync(AlertContext ctx, CancellationToken ct = default)
    {
        var since = new DateTimeOffset(ctx.Today.AddDays(-6).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var settings = await ctx.Db.DashboardSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new DashboardSettings();
        var targetHours = settings.SleepMinutesTarget / 60.0;
        var samples = await ctx.Db.MetricSamples
            .Where(m => m.MetricKey == "sleep_total_min" && m.RecordedAt >= since)
            .Select(m => new { m.RecordedAt, m.Value })
            .ToListAsync(ct);
        if (samples.Count == 0) return Array.Empty<Alert>();

        var byDay = samples
            .GroupBy(s => DateOnly.FromDateTime(s.RecordedAt.UtcDateTime.Date))
            .ToDictionary(g => g.Key, g => g.Average(x => x.Value) / 60.0);

        double debt = 0;
        for (var i = 0; i < 7; i++)
            if (byDay.TryGetValue(ctx.Today.AddDays(-i), out var hrs))
                debt += Math.Max(0, targetHours - hrs);

        if (debt < DebtThresholdHours) return Array.Empty<Alert>();
        return new[]
        {
            new Alert
            {
                Kind = "SleepDebt", Severity = debt >= 10 ? "Urgent" : "Watch",
                SubjectType = "Metric", SubjectKey = "sleep_total_min",
                Title = $"Sleep debt {Math.Round(debt)}h this week",
                Detail = $"You're ~{Math.Round(debt)}h under your {targetHours:0.#}h/night target across {byDay.Count} recorded nights in the last 7 days.",
                Value = Math.Round(debt, 1), ForDate = ctx.Today, DetectedAt = ctx.Now,
                DedupeKey = $"SleepDebt:{ctx.Today:yyyy-MM-dd}",
            },
        };
    }
}

/// <summary>A fresh broken streak (≥5 days) per habit, plus a single inactivity alert.</summary>
public class StreakBreakDetector : IAlertDetector
{
    private const int MinStreak = 5;
    private const int InactivityDays = 3;

    public async Task<IEnumerable<Alert>> DetectAsync(AlertContext ctx, CancellationToken ct = default)
    {
        if (await ctx.Db.LightDays.AsNoTracking().AnyAsync(d => d.Date == ctx.Today || d.Date == ctx.Today.AddDays(-1), ct))
            return Array.Empty<Alert>();

        var alerts = new List<Alert>();
        var season = await Seasons.CurrentAsync(ctx.Db, ctx.Today);
        var since = ctx.Today.AddDays(-400);
        var allHabits = await ctx.Db.Habits.AsNoTracking().Where(h => !h.Archived)
            .Select(h => new { h.Id, h.Name, h.TracksTime, h.Cadence, Dates = h.Logs.Where(l => l.Completed && l.Date >= since).Select(l => l.Date).ToList() })
            .ToListAsync(ct);
        var focusSet = season is { HabitIds.Count: > 0 } && allHabits.Any(h => season.HabitIds.Contains(h.Id))
            ? season.HabitIds.ToHashSet()
            : null;
        var habits = focusSet is null ? allHabits : allHabits.Where(h => focusSet.Contains(h.Id)).ToList();

        foreach (var h in habits)
        {
            if (h.Dates.Count == 0) continue;
            var set = h.Dates.ToHashSet();
            var lastDone = h.Dates.Max();
            var gap = ctx.Today.DayNumber - lastDone.DayNumber;

            var streak = 0;
            for (var c = lastDone; set.Contains(c); c = c.AddDays(-1)) streak++;

            // Fresh break: a real streak ended 1–2 full days ago.
            if (h.Cadence == "daily" && streak >= MinStreak && gap is >= 2 and <= 3)
            {
                alerts.Add(new Alert
                {
                    Kind = "StreakBreak", Severity = "Watch", SubjectType = "Habit", SubjectKey = h.Id.ToString(),
                    Title = $"{h.Name} streak broke",
                    Detail = $"Your {streak}-day {h.Name} streak ended — last logged {lastDone:MMM d}.",
                    Value = streak, ForDate = ctx.Today, DetectedAt = ctx.Now,
                    DedupeKey = $"StreakBreak:{h.Id}:{lastDone:yyyy-MM-dd}",
                });
            }
        }

        // Weekly practice allows rest days; only daily timed skills use a daily inactivity threshold.
        var timedDates = habits.Where(h => h.TracksTime && h.Cadence == "daily").SelectMany(h => h.Dates).ToList();
        if (timedDates.Count > 0)
        {
            var lastAny = timedDates.Max();
            var idle = ctx.Today.DayNumber - lastAny.DayNumber;
            if (idle >= InactivityDays)
                alerts.Add(new Alert
                {
                    Kind = "Inactivity", Severity = "Watch", SubjectType = "Habit", SubjectKey = "timed",
                    Title = $"No daily practice in {idle} days",
                    Detail = $"Nothing logged across your daily timed skills since {lastAny:MMM d}.",
                    Value = idle, ForDate = ctx.Today, DetectedAt = ctx.Now,
                    DedupeKey = $"Inactivity:{lastAny:yyyy-MM-dd}",
                });
        }
        return alerts;
    }
}

/// <summary>Goals meaningfully behind their plan (uses the same bounded pace gap the cards show).</summary>
public class GoalOffPaceDetector : IAlertDetector
{
    private const int BehindDays = 14;      // plan-days behind before it's worth an alert
    private const double MinElapsed = 0.1;  // ignore goals barely underway (no real signal yet)

    public async Task<IEnumerable<Alert>> DetectAsync(AlertContext ctx, CancellationToken ct = default)
    {
        if (await ctx.Db.LightDays.AsNoTracking().AnyAsync(d => d.Date == ctx.Today, ct))
            return Array.Empty<Alert>();

        var season = await Seasons.CurrentAsync(ctx.Db, ctx.Today);
        var activeHabitIds = await ctx.Db.Habits.AsNoTracking().Where(h => !h.Archived).Select(h => h.Id).ToListAsync(ct);
        var focusSet = season is { HabitIds.Count: > 0 } && activeHabitIds.Any(id => season.HabitIds.Contains(id))
            ? season.HabitIds.ToHashSet()
            : null;

        var pacings = await GoalPacingService.ComputeAsync(ctx.Db, ctx.Today);
        var alerts = new List<Alert>();
        foreach (var g in pacings)
        {
            if (g.Archived || g.TargetDate is null || g.State == "complete") continue;
            if (focusSet is not null && g.Sources.Count > 0 && !g.Sources.Any(s => focusSet.Contains(s.HabitId))) continue;
            if (g.AccumulatedMinutes == 0) continue;            // untouched — don't nag
            // PaceGapDays: + = behind, − = ahead of the straight-line plan. Same measure as
            // the card's pill, so the alert and the goal card never contradict each other.
            var gap = g.PaceGapDays;
            if (gap is null || gap.Value <= BehindDays) continue;
            if ((g.ExpectedFraction ?? 0) < MinElapsed) continue;

            var when = g.TargetDate.Value.ToDateTime(TimeOnly.MinValue);
            alerts.Add(new Alert
            {
                Kind = "GoalOffPace", Severity = g.State == "overdue" || gap.Value > 60 ? "Urgent" : "Watch",
                SubjectType = "Goal", SubjectKey = g.Id.ToString(),
                Title = $"{g.Name} is behind pace",
                Detail = $"You're about {FmtSpan(gap.Value)} behind the pace needed for {when:dd'/'MM'/'yyyy}.",
                Value = gap, ForDate = ctx.Today, DetectedAt = ctx.Now,
                DedupeKey = $"GoalOffPace:{g.Id}",
            });
        }
        return alerts;
    }

    private static string FmtSpan(int days)
    {
        var d = Math.Abs(days);
        return d >= 14 ? $"{d / 7} weeks" : $"{d} days";
    }
}
