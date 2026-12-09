using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Health;

public record MetricTrajectory(
    string Key,
    string Label,
    string Unit,
    bool BetterWhenHigher,
    double? StartingBaseline,
    double? NinetyDaysAgo,
    double? Current14d,
    double? Rolling28dMedian,
    double? DeltaFromStart,
    double? DeltaFrom90d,
    string Direction,
    int SampleCount,
    double? Target);

public record HealthTrajectoryResponse(DateOnly AsOf, List<MetricTrajectory> Metrics);

/// <summary>
/// Tracks "where you started -> 90 days ago -> rolling 14 days now" for HRV, Resting HR,
/// Sleep, and VO2max so physiological improvements over time stay visible even as dynamic readiness adapts.
/// </summary>
public static class BaselineEvolution
{
    private record MetricSpec(string Key, string Label, string Unit, bool BetterWhenHigher, double Deadband);

    private static readonly MetricSpec[] Specs =
    {
        new("resting_hr", "Resting HR", "bpm", false, 1.0),
        new("hrv", "HRV", "ms", true, 2.0),
        new("sleep_score", "Sleep Score", "score", true, 2.0),
        new("sleep_total_min", "Sleep Duration", "min", true, 10.0),
        new("vo2_max", "VO2 Max", "ml/kg/min", true, 0.5),
    };

    public static double? Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.Where(double.IsFinite).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return null;
        var mid = sorted.Length / 2;
        var m = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        return Math.Round(m, 1);
    }

    public static double? RollingMedian(IEnumerable<MetricSample> dailySamples, string key, DateOnly fromInclusive, DateOnly toInclusive, int minSamples = 1)
    {
        var vals = dailySamples
            .Where(s => s.MetricKey == key && double.IsFinite(s.Value))
            .Select(s => (Day: DateOnly.FromDateTime(s.RecordedAt.UtcDateTime), s.Value))
            .Where(x => x.Day >= fromInclusive && x.Day <= toInclusive)
            .Select(x => x.Value)
            .ToList();
        return vals.Count >= minSamples ? Median(vals) : null;
    }

    public static HealthTrajectoryResponse Compute(IEnumerable<MetricSample> samples, DateOnly today, DashboardSettings settings)
    {
        var daily = DailyMetricAggregation.Select(samples);
        var list = new List<MetricTrajectory>(Specs.Length);

        foreach (var spec in Specs)
        {
            var points = daily
                .Where(m => m.MetricKey == spec.Key && double.IsFinite(m.Value))
                .Select(m => (Day: DateOnly.FromDateTime(m.RecordedAt.UtcDateTime), m.Value))
                .Where(x => x.Day <= today)
                .OrderBy(x => x.Day)
                .ToList();

            double? anchor = spec.Key switch
            {
                "resting_hr" => settings.BaselineRestingHr,
                "hrv" => settings.BaselineHrvMs,
                _ => null,
            };
            double? target = spec.Key switch
            {
                "resting_hr" => settings.TargetRestingHr,
                "hrv" => settings.TargetHrvMs,
                "sleep_score" => settings.SleepScoreTarget,
                "sleep_total_min" => settings.SleepMinutesTarget,
                _ => null,
            };

            var startBaseline = anchor ?? Median(points.Take(14).Select(p => p.Value).ToList());
            var ninetyAgo = Median(points.Where(p => p.Day >= today.AddDays(-104) && p.Day <= today.AddDays(-76)).Select(p => p.Value).ToList());
            var current14 = Median(points.Where(p => p.Day >= today.AddDays(-13) && p.Day <= today).Select(p => p.Value).ToList());
            var rolling28 = Median(points.Where(p => p.Day >= today.AddDays(-27) && p.Day <= today).Select(p => p.Value).ToList());

            var deltaStart = current14 is not null && startBaseline is not null
                ? Math.Round(current14.Value - startBaseline.Value, 1)
                : (double?)null;
            var delta90 = current14 is not null && ninetyAgo is not null
                ? Math.Round(current14.Value - ninetyAgo.Value, 1)
                : (double?)null;

            var refDelta = deltaStart ?? delta90;
            var direction = "steady";
            if (refDelta is double d)
            {
                var signed = spec.BetterWhenHigher ? d : -d;
                if (signed >= spec.Deadband) direction = "improving";
                else if (signed <= -spec.Deadband) direction = "declining";
            }

            list.Add(new MetricTrajectory(
                spec.Key, spec.Label, spec.Unit, spec.BetterWhenHigher,
                startBaseline, ninetyAgo, current14, rolling28,
                deltaStart, delta90, direction, points.Count, target));
        }

        return new HealthTrajectoryResponse(today, list);
    }
}
