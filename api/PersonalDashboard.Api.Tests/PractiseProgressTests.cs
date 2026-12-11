using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>Practise Hub progress: weekly time, skill areas, score trends and recent bests.</summary>
public class PractiseProgressTests
{
    // A Friday.
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static int _n;

    private static PractiseSession S(int daysAgo, string activity = "practice:match", double? value = 50, int minutes = 10,
        string instrument = "voice", string area = "pitch_ear", bool? higher = true, string kind = "session", string? name = null) => new()
    {
        ExternalId = $"x{_n++}", Instrument = instrument, Area = area, Activity = activity, Kind = kind,
        Name = name ?? activity, Value = value, HigherIsBetter = higher, Unit = "of reps in tune",
        Display = value is { } v ? $"{v}%" : null, DurationMinutes = minutes,
        RecordedOn = Today.AddDays(-daysAgo), RecordedAt = new DateTimeOffset(Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(18, 0)), TimeSpan.Zero).AddMinutes(_n),
    };

    [Fact]
    public void Empty_history_is_marked_as_no_data()
    {
        var r = PractiseProgress.Build("voice", [], Today);
        Assert.False(r.HasData);
        Assert.Equal(12, r.Weeks.Count);
        Assert.Equal(4, r.Areas.Count);
        Assert.Empty(r.QuietAreas);
        Assert.Empty(r.Skills);
    }

    [Fact]
    public void Counts_time_by_week_and_compares_this_week_with_last()
    {
        var rows = new[] { S(0, minutes: 20), S(2, minutes: 10), S(8, minutes: 15), S(9, minutes: 0, kind: "bench"), S(1, instrument: "guitar", area: "technique_speed", minutes: 99) };
        var r = PractiseProgress.Build("voice", rows, Today);
        Assert.Equal(new PractiseCompare(30, 2, 2), r.ThisWeek);
        Assert.Equal(new PractiseCompare(15, 1, 1), r.LastWeek);
        Assert.Equal(45, r.Totals.Minutes);
        Assert.Equal(3, r.Totals.Sessions);
        // Weeks start on Monday 7 Dec: today and Wednesday land in the last week, the 3rd in the one before.
        Assert.Equal(new DateOnly(2026, 12, 7), r.Weeks[^1].WeekStart);
        Assert.Equal(30, r.Weeks[^1].Minutes);
        Assert.Equal(15, r.Weeks[^2].Minutes);
    }

    [Fact]
    public void Shows_where_time_goes_the_focus_and_quiet_areas()
    {
        var rows = new[]
        {
            S(1, minutes: 30), S(3, activity: "breath:straw", area: "breath_efficiency", minutes: 5),
            S(20, activity: "grit:fry", area: "distortion_extreme", minutes: 10), S(40, minutes: 12),
        };
        var r = PractiseProgress.Build("voice", rows, Today);
        Assert.Equal("pitch_ear", r.FocusArea);
        var pitch = r.Areas.Single(a => a.Area == "pitch_ear");
        Assert.Equal((30, 12), (pitch.Minutes30, pitch.MinutesPrev30));
        Assert.Equal(["range_register", "distortion_extreme"], r.QuietAreas);
    }

    [Fact]
    public void Skill_trend_uses_each_days_best_and_handles_lower_is_better()
    {
        var rows = new[]
        {
            S(10, value: 40), S(10, value: 30), S(6, value: 50), S(3, value: 55), S(1, value: 60),
            S(9, activity: "breath:check", value: 20, higher: false), S(1, activity: "breath:check", value: 10, higher: false),
            S(2, activity: "games:blind", value: 300),
        };
        var r = PractiseProgress.Build("voice", rows, Today);
        var match = r.Skills.Single(s => s.Activity == "practice:match");
        Assert.Equal(4, match.Days);
        Assert.Equal(5, match.Runs);
        Assert.Equal([40d, 50, 55, 60], match.Points.Select(p => p.Value));
        // Average of the first two days (45) to the last two (57.5): 28% better.
        Assert.Equal(28, match.ChangePct);
        Assert.Equal("60%", match.BestDisplay);
        Assert.Equal(50, r.Skills.Single(s => s.Activity == "breath:check").ChangePct);
        // Improving skills first; one-day skills last.
        Assert.Equal(["breath:check", "practice:match", "games:blind"], r.Skills.Select(s => s.Activity));
        Assert.Null(r.Skills.Single(s => s.Activity == "games:blind").ChangePct);
    }

    [Fact]
    public void A_zero_on_a_tempo_test_is_not_a_starting_score()
    {
        var rows = new[] { S(5, activity: "scales:x", value: 0), S(3, activity: "scales:x", value: 80), S(1, activity: "scales:x", value: 100) };
        var skill = PractiseProgress.Build("voice", rows, Today).Skills.Single();
        Assert.Equal(25, skill.ChangePct);
        Assert.Equal("80%", skill.FirstDisplay);
    }

    [Fact]
    public void Session_and_benchmark_bests_of_one_activity_are_listed_separately()
    {
        var rows = new[]
        {
            S(10, value: 40), S(2, value: 50),
            S(9, value: 20, kind: "bench"), S(5, value: 30, kind: "bench"),
        };
        var r = PractiseProgress.Build("voice", rows, Today);
        Assert.Equal([("session", "50%"), ("bench", "30%")], r.RecentBests.Select(b => (b.Kind, b.Display)));
    }

    [Fact]
    public void Counts_every_recent_best_beyond_the_six_listed()
    {
        var rows = Enumerable.Range(0, 8).SelectMany(i => new[] { S(40, activity: $"games:g{i}", value: 10), S(2, activity: $"games:g{i}", value: 20) }).ToArray();
        var r = PractiseProgress.Build("voice", rows, Today);
        Assert.Equal(6, r.RecentBests.Count);
        Assert.Equal(8, r.PersonalBests30);
    }

    [Fact]
    public void Shows_the_bare_number_when_no_display_was_sent()
    {
        var rows = new[] { S(3, value: 55.25), S(1, value: 61.5) };
        foreach (var r in rows) r.Display = null;
        var skill = PractiseProgress.Build("voice", rows, Today).Skills.Single();
        Assert.Equal(("55.3", "61.5"), (skill.FirstDisplay, skill.LatestDisplay));
    }

    [Fact]
    public void Two_bests_on_one_day_show_the_later_one()
    {
        var rows = new[] { S(5, value: 40), S(1, value: 45), S(1, value: 50) };
        var r = PractiseProgress.Build("voice", rows, Today);
        var b = Assert.Single(r.RecentBests);
        Assert.Equal(("50%", "45%"), (b.Display, b.PreviousDisplay));
        // Both records count, though the list shows the latest.
        Assert.Equal(2, r.PersonalBests30);
    }

    [Fact]
    public void Recent_bests_skip_first_runs_and_keep_the_latest_per_activity()
    {
        var rows = new[]
        {
            S(50, value: 10), S(20, value: 30), S(5, value: 40), S(3, value: 35), S(2, value: 45),
            S(4, activity: "games:echo", value: 500),
        };
        var r = PractiseProgress.Build("voice", rows, Today);
        var b = Assert.Single(r.RecentBests);
        Assert.Equal(("45%", "40%", Today.AddDays(-2)), (b.Display, b.PreviousDisplay, b.Date));
    }
}
