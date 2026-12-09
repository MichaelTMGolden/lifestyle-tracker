using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Health;

public record ReadinessComponent(string Key, string Label, double? Value,
    DateTimeOffset? RecordedAt, string Status, double? Score);
public record ReadinessResult(int? Score, string Label, IReadOnlyList<ReadinessComponent> Components);

/// <summary>A descriptive estimate, requiring all three recent measurements. Missing values never receive defaults.</summary>
public static class ReadinessCalculator
{
    public static ReadinessResult Calculate(IEnumerable<MetricSample> samples, ClientClock clock, double restingHrBaseline)
    {
        var data = samples.ToList();
        ReadinessComponent Component(string key, string label, Func<double, bool> valid, Func<double, double> score)
        {
            // Day-level Garmin data may be timestamped later in the current calendar day.
            var candidates = data.Where(m => m.MetricKey == key && m.RecordedAt < clock.TodayEndUtc)
                .OrderByDescending(m => m.RecordedAt).ThenByDescending(m => m.Id).ToList();
            // An invalid import or sample record must not shadow a genuine recent reading.
            var latest = candidates.FirstOrDefault(m => double.IsFinite(m.Value) && valid(m.Value) &&
                !(m.DataSource?.Name ?? "").Contains("(sample)", StringComparison.OrdinalIgnoreCase) &&
                !(m.DataSource?.Name ?? "").Contains("(imported)", StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault();
            if (latest is null) return new(key, label, null, null, "missing", null);
            var source = latest.DataSource?.Name ?? "";
            var status = source.Contains("(sample)", StringComparison.OrdinalIgnoreCase) ? "sample"
                : source.Contains("(imported)", StringComparison.OrdinalIgnoreCase) ? "derived"
                : !double.IsFinite(latest.Value) || !valid(latest.Value) ? "invalid"
                : latest.RecordedAt < clock.TodayStartUtc.AddDays(-1) ? "stale" : "fresh";
            return new(key, label, double.IsFinite(latest.Value) ? latest.Value : null,
                latest.RecordedAt, status, status == "fresh" ? Math.Clamp(score(latest.Value), 0, 100) : null);
        }

        var components = new[]
        {
            Component("sleep_score", "Sleep", v => v is >= 0 and <= 100, v => v),
            Component("resting_hr", "Resting HR", v => v is >= 20 and <= 250,
                v => 100 - (v - restingHrBaseline) * 8),
            Component("stress_avg", "Stress", v => v is >= 0 and <= 100, v => 100 - v),
        };
        if (components.Any(c => c.Score is null))
            return new(null, components.Any(c => c.Status == "stale") ? "Needs fresh data" : "Needs data", components);
        var value = (int)Math.Round(.45 * components[0].Score!.Value + .25 * components[1].Score!.Value
            + .30 * components[2].Score!.Value, MidpointRounding.AwayFromZero);
        return new(value, value >= 80 ? "Primed" : value >= 65 ? "Steady" : value >= 45 ? "Strained" : "Depleted", components);
    }

    /// <summary>
    /// Dynamic readiness using a rolling 28-day median RHR and optional HRV baseline.
    /// Falls back cleanly to the 3-component Garmin formula when fresh HRV is not available.
    /// </summary>
    public static ReadinessResult CalculateDynamic(
        IEnumerable<MetricSample> samples, ClientClock clock, double fallbackRhrBaseline, double? fallbackHrvBaseline = null)
    {
        var data = samples.ToList();
        var daily = DailyMetricAggregation.Select(data);
        var windowEnd = clock.Today.AddDays(-1);
        var windowStart = clock.Today.AddDays(-28);

        var rhrBaseline = BaselineEvolution.RollingMedian(daily, "resting_hr", windowStart, windowEnd, minSamples: 5)
            ?? fallbackRhrBaseline;
        var hrvBaseline = BaselineEvolution.RollingMedian(daily, "hrv", windowStart, windowEnd, minSamples: 5)
            ?? fallbackHrvBaseline;

        ReadinessComponent Component(string key, string label, Func<double, bool> valid, Func<double, double> score)
        {
            var candidates = data.Where(m => m.MetricKey == key && m.RecordedAt < clock.TodayEndUtc)
                .OrderByDescending(m => m.RecordedAt).ThenByDescending(m => m.Id).ToList();
            var latest = candidates.FirstOrDefault(m => double.IsFinite(m.Value) && valid(m.Value) &&
                !(m.DataSource?.Name ?? "").Contains("(sample)", StringComparison.OrdinalIgnoreCase) &&
                !(m.DataSource?.Name ?? "").Contains("(imported)", StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault();
            if (latest is null) return new(key, label, null, null, "missing", null);
            var source = latest.DataSource?.Name ?? "";
            var status = source.Contains("(sample)", StringComparison.OrdinalIgnoreCase) ? "sample"
                : source.Contains("(imported)", StringComparison.OrdinalIgnoreCase) ? "derived"
                : !double.IsFinite(latest.Value) || !valid(latest.Value) ? "invalid"
                : latest.RecordedAt < clock.TodayStartUtc.AddDays(-1) ? "stale" : "fresh";
            return new(key, label, double.IsFinite(latest.Value) ? latest.Value : null,
                latest.RecordedAt, status, status == "fresh" ? Math.Clamp(score(latest.Value), 0, 100) : null);
        }

        var sleep = Component("sleep_score", "Sleep", v => v is >= 0 and <= 100, v => v);
        var rhr = Component("resting_hr", "Resting HR", v => v is >= 20 and <= 250, v => 100 - (v - rhrBaseline) * 8);
        var stress = Component("stress_avg", "Stress", v => v is >= 0 and <= 100, v => 100 - v);
        var hrv = Component("hrv", "HRV", v => v is >= 5 and <= 250,
            v => hrvBaseline is double hb ? 70 + (v - hb) * 3.0 : 75);

        var components = hrv.Status == "missing"
            ? new[] { sleep, rhr, stress }
            : new[] { sleep, rhr, stress, hrv };

        if (sleep.Score is null || rhr.Score is null || stress.Score is null)
        {
            var coreStale = new[] { sleep, rhr, stress }.Any(c => c.Status == "stale");
            return new(null, coreStale ? "Needs fresh data" : "Needs data", components);
        }

        double raw = hrv.Score is double hrvScore
            ? .35 * sleep.Score.Value + .20 * rhr.Score.Value + .20 * stress.Score.Value + .25 * hrvScore
            : .45 * sleep.Score.Value + .25 * rhr.Score.Value + .30 * stress.Score.Value;

        var value = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
        return new(value, value >= 80 ? "Primed" : value >= 65 ? "Steady" : value >= 45 ? "Strained" : "Depleted", components);
    }
}
