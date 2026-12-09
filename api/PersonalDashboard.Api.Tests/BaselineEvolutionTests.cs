using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Health;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class BaselineEvolutionTests
{
    private static MetricSample Sample(DataSource ds, string key, DateOnly day, double value) => new()
    {
        DataSourceId = ds.Id,
        DataSource = ds,
        MetricKey = key,
        RecordedAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(7, 0)), TimeSpan.Zero),
        Value = value,
        Unit = key == "hrv" ? "ms" : key == "resting_hr" ? "bpm" : "score",
    };

    [Fact]
    public void Tracks_Rhr_Drop_And_Hrv_Rise_As_Improving()
    {
        var today = new DateOnly(2026, 11, 20);
        var ds = new DataSource { Id = 1, Name = "Garmin (live)", Kind = SourceKind.Garmin };
        var samples = new List<MetricSample>();

        // Starting baseline window ~120d ago: RHR 64 bpm, HRV 38 ms
        for (var i = 120; i >= 107; i--)
        {
            samples.Add(Sample(ds, "resting_hr", today.AddDays(-i), 64));
            samples.Add(Sample(ds, "hrv", today.AddDays(-i), 38));
        }
        // 90d ago window: RHR 61 bpm, HRV 44 ms
        for (var i = 95; i >= 85; i--)
        {
            samples.Add(Sample(ds, "resting_hr", today.AddDays(-i), 61));
            samples.Add(Sample(ds, "hrv", today.AddDays(-i), 44));
        }
        // Recent 14d window: RHR 56 bpm, HRV 53 ms
        for (var i = 10; i >= 0; i--)
        {
            samples.Add(Sample(ds, "resting_hr", today.AddDays(-i), 56));
            samples.Add(Sample(ds, "hrv", today.AddDays(-i), 53));
        }

        var res = BaselineEvolution.Compute(samples, today, new DashboardSettings());
        var rhr = res.Metrics.First(m => m.Key == "resting_hr");
        var hrv = res.Metrics.First(m => m.Key == "hrv");

        Assert.Equal(64, rhr.StartingBaseline);
        Assert.Equal(61, rhr.NinetyDaysAgo);
        Assert.Equal(56, rhr.Current14d);
        Assert.Equal(-8, rhr.DeltaFromStart);
        Assert.Equal("improving", rhr.Direction);

        Assert.Equal(38, hrv.StartingBaseline);
        Assert.Equal(44, hrv.NinetyDaysAgo);
        Assert.Equal(53, hrv.Current14d);
        Assert.Equal(15, hrv.DeltaFromStart);
        Assert.Equal("improving", hrv.Direction);
    }

    [Fact]
    public void Settings_Anchors_Override_Earliest_Observed_Baseline()
    {
        var today = new DateOnly(2026, 11, 20);
        var ds = new DataSource { Id = 1, Name = "Garmin", Kind = SourceKind.Garmin };
        var samples = Enumerable.Range(0, 10).Select(i => Sample(ds, "resting_hr", today.AddDays(-i), 58)).ToList();
        var settings = new DashboardSettings { BaselineRestingHr = 68, TargetRestingHr = 52 };

        var res = BaselineEvolution.Compute(samples, today, settings);
        var rhr = res.Metrics.First(m => m.Key == "resting_hr");

        Assert.Equal(68, rhr.StartingBaseline);
        Assert.Equal(58, rhr.Current14d);
        Assert.Equal(-10, rhr.DeltaFromStart);
        Assert.Equal(52, rhr.Target);
        Assert.Equal("improving", rhr.Direction);
    }

    [Fact]
    public void Dynamic_Readiness_Uses_Rolling_Median_And_Optional_Hrv()
    {
        var clock = new ClientClock(0) { UtcNow = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc) };
        var ds = new DataSource { Id = 1, Name = "Garmin (live)", Kind = SourceKind.Garmin };
        var samples = new List<MetricSample>();

        // Test 1: no HRV history at all -> 3-component readiness falls back gracefully
        for (var i = 1; i <= 10; i++)
            samples.Add(Sample(ds, "resting_hr", clock.Today.AddDays(-i), 56));

        // Fresh today readings (no HRV yet)
        samples.Add(Sample(ds, "sleep_score", clock.Today, 88));
        samples.Add(Sample(ds, "resting_hr", clock.Today, 56));
        samples.Add(Sample(ds, "stress_avg", clock.Today, 20));

        var withoutHrv = ReadinessCalculator.CalculateDynamic(samples, clock, fallbackRhrBaseline: 65);
        Assert.NotNull(withoutHrv.Score);
        Assert.DoesNotContain(withoutHrv.Components, c => c.Key == "hrv");

        // Test 2: add trailing HRV baseline + fresh today HRV above median (58 vs 50)
        for (var i = 1; i <= 10; i++)
            samples.Add(Sample(ds, "hrv", clock.Today.AddDays(-i), 50));
        samples.Add(Sample(ds, "hrv", clock.Today, 58));

        var withTodayHrv = ReadinessCalculator.CalculateDynamic(samples, clock, fallbackRhrBaseline: 65);
        Assert.NotNull(withTodayHrv.Score);
        Assert.Contains(withTodayHrv.Components, c => c.Key == "hrv" && c.Status == "fresh");
    }
}
