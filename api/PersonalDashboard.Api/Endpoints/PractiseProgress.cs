using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Endpoints;

public record PractiseWeek(DateOnly WeekStart, int Minutes, int Sessions);
public record PractiseArea(string Area, int Minutes30, int MinutesPrev30, int Sessions30, DateOnly? LastPractised);
public record PractisePoint(DateOnly Date, double Value, string? Display);
public record PractiseSkill(
    string Activity, string Name, string Area, string Kind, string? Unit, bool HigherIsBetter,
    int Runs, int Days, string? FirstDisplay, string? LatestDisplay, string? BestDisplay,
    /// <summary>+ = better, as a percentage of where it started (null when the start was 0).</summary>
    int? ChangePct, DateOnly LastPractised, IReadOnlyList<PractisePoint> Points);
public record PractiseBest(string Kind, string Activity, string Name, string? Display, string? PreviousDisplay, DateOnly Date);
public record PractiseTotals(int Minutes, int Sessions, int ActiveDays, DateOnly? FirstDay);
public record PractiseCompare(int Minutes, int Sessions, int Days);
public record PractiseProgressResult(
    string Instrument, bool HasData, DateTimeOffset? LastSessionAt,
    PractiseTotals Totals, PractiseCompare ThisWeek, PractiseCompare LastWeek,
    IReadOnlyList<PractiseWeek> Weeks, IReadOnlyList<PractiseArea> Areas,
    string? FocusArea, IReadOnlyList<string> QuietAreas,
    IReadOnlyList<PractiseSkill> Skills, IReadOnlyList<PractiseBest> RecentBests,
    /// <summary>Every record broken in the last 30 days (RecentBests keeps only the latest per activity).</summary>
    int PersonalBests30);

/// <summary>
/// How practice in one instrument is going: time per week and per skill area,
/// each scored activity's trend from its first days to its latest, and recent
/// personal bests. Pure over the stored sessions so it can be tested.
/// </summary>
public static class PractiseProgress
{
    /// <summary>The skill areas Practise Hub reports for each instrument.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> AreasFor = new Dictionary<string, string[]>
    {
        ["voice"] = ["pitch_ear", "breath_efficiency", "range_register", "distortion_extreme"],
        ["guitar"] = ["technique_speed", "fretboard_harmony", "ear_fluency", "rhythm_groove"],
        ["writing"] = ["observation_ideas", "imagery_wordcraft", "hooks_central_line", "rhythm_prosody", "structure_arc", "revision_finishing"],
    };

    private const int Weeks = 12;
    private const int SkillDays = 180;

    public static PractiseProgressResult Build(string instrument, IReadOnlyList<PractiseSession> all, DateOnly today)
    {
        var rows = all.Where(s => s.Instrument == instrument).OrderBy(s => s.RecordedAt).ToList();
        // Benchmarks logged alongside a session carry 0 minutes: they count as scores, not as time.
        var timed = rows.Where(s => s.DurationMinutes > 0).ToList();

        PractiseCompare Window(DateOnly from, DateOnly to)
        {
            var w = timed.Where(s => s.RecordedOn >= from && s.RecordedOn <= to).ToList();
            return new(w.Sum(s => s.DurationMinutes), w.Count, w.Select(s => s.RecordedOn).Distinct().Count());
        }

        var totals = new PractiseTotals(timed.Sum(s => s.DurationMinutes), timed.Count, timed.Select(s => s.RecordedOn).Distinct().Count(),
            rows.Count > 0 ? rows.Min(s => s.RecordedOn) : null);

        // Weeks start on Monday; the last one is the current week so far.
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var weeks = Enumerable.Range(0, Weeks).Select(i =>
        {
            var start = monday.AddDays(-7 * (Weeks - 1 - i));
            var w = timed.Where(s => s.RecordedOn >= start && s.RecordedOn < start.AddDays(7)).ToList();
            return new PractiseWeek(start, w.Sum(s => s.DurationMinutes), w.Count);
        }).ToList();

        var known = AreasFor.TryGetValue(instrument, out var a) ? a : [];
        var areas = known.Concat(rows.Select(s => s.Area).Distinct().Where(x => !known.Contains(x))).Select(area =>
        {
            var inArea = timed.Where(s => s.Area == area).ToList();
            var recent = inArea.Where(s => s.RecordedOn > today.AddDays(-30)).ToList();
            var before = inArea.Where(s => s.RecordedOn <= today.AddDays(-30) && s.RecordedOn > today.AddDays(-60)).ToList();
            var last = rows.Where(s => s.Area == area).Select(s => (DateOnly?)s.RecordedOn).DefaultIfEmpty(null).Max();
            return new PractiseArea(area, recent.Sum(s => s.DurationMinutes), before.Sum(s => s.DurationMinutes), recent.Count, last);
        }).ToList();

        // Focus: where most of the last two weeks went. Quiet: areas untouched for two weeks.
        var focus = timed.Where(s => s.RecordedOn > today.AddDays(-14)).GroupBy(s => s.Area)
            .Select(g => (area: g.Key, minutes: g.Sum(s => s.DurationMinutes))).OrderByDescending(x => x.minutes).FirstOrDefault();
        var quiet = areas.Where(x => x.LastPractised is null || x.LastPractised <= today.AddDays(-14)).Select(x => x.Area).ToList();

        var (bests, bestCount) = Bests(rows, today);
        return new PractiseProgressResult(
            instrument, rows.Count > 0, rows.Count > 0 ? rows[^1].RecordedAt : null,
            totals, Window(today.AddDays(-6), today), Window(today.AddDays(-13), today.AddDays(-7)),
            weeks, areas, focus.minutes > 0 ? focus.area : null, rows.Count > 0 ? quiet : [],
            Skills(rows, today), bests, bestCount);
    }

    private static bool Better(double a, double b, bool higher) => higher ? a > b : a < b;

    /// <summary>The score as Practise Hub showed it, or the bare number when it sent none.</summary>
    private static string Shown(PractiseSession s) =>
        s.Display is { Length: > 0 } d ? d : Math.Round(s.Value!.Value, Math.Abs(s.Value.Value) >= 100 ? 0 : 1, MidpointRounding.AwayFromZero).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Scored rows only. A 0 on a higher-is-better test is "no clean pass yet", not a score.</summary>
    private static IEnumerable<PractiseSession> Scored(IEnumerable<PractiseSession> rows) =>
        rows.Where(s => s.Value is { } v && double.IsFinite(v) && s.HigherIsBetter is { } h && (!h || v > 0));

    private static List<PractiseSkill> Skills(List<PractiseSession> rows, DateOnly today)
    {
        var out_ = new List<PractiseSkill>();
        foreach (var g in Scored(rows).Where(s => s.RecordedOn > today.AddDays(-SkillDays)).GroupBy(s => (s.Kind, s.Activity)))
        {
            var xs = g.OrderBy(s => s.RecordedAt).ToList();
            var last = xs[^1];
            var higher = last.HigherIsBetter!.Value;
            // One point per day (that day's best) so a busy day doesn't read as a trend.
            var points = xs.GroupBy(s => s.RecordedOn)
                .Select(d => d.Aggregate((p, q) => Better(q.Value!.Value, p.Value!.Value, higher) ? q : p))
                .OrderBy(s => s.RecordedOn).Select(s => new PractisePoint(s.RecordedOn, s.Value!.Value, Shown(s))).ToList();
            var best = xs.Aggregate((p, q) => Better(q.Value!.Value, p.Value!.Value, higher) ? q : p);
            int? change = null;
            if (points.Count >= 2)
            {
                // Average the first and last two days (one each when there are few) to smooth one-off days.
                var k = points.Count >= 4 ? 2 : 1;
                var from = points.Take(k).Average(p => p.Value);
                var to = points.TakeLast(k).Average(p => p.Value);
                if (from != 0) change = (int)Math.Clamp(Math.Round((higher ? to - from : from - to) / Math.Abs(from) * 100), -999, 999);
            }
            out_.Add(new PractiseSkill(last.Activity, last.Name ?? last.Activity, last.Area, last.Kind, last.Unit, higher,
                xs.Count, points.Count, Shown(xs[0]), Shown(last), Shown(best), change, last.RecordedOn, points));
        }
        // Most improved first, then the most practised; things done once at the end.
        return out_.OrderByDescending(s => s.Days >= 2)
            .ThenByDescending(s => s.ChangePct ?? int.MinValue)
            .ThenByDescending(s => s.Runs).ToList();
    }

    /// <summary>Each time a test's best was beaten in the last 30 days, newest first (first runs don't count).</summary>
    private static (List<PractiseBest> Latest, int Count) Bests(List<PractiseSession> rows, DateOnly today)
    {
        var bests = new List<PractiseBest>();
        foreach (var g in Scored(rows).GroupBy(s => (s.Kind, s.Activity)))
        {
            PractiseSession? top = null;
            foreach (var s in g.OrderBy(s => s.RecordedAt))
            {
                if (top is not null && Better(s.Value!.Value, top.Value!.Value, s.HigherIsBetter!.Value) && s.RecordedOn > today.AddDays(-30))
                    bests.Add(new PractiseBest(s.Kind, s.Activity, s.Name ?? s.Activity, Shown(s), Shown(top), s.RecordedOn));
                if (top is null || Better(s.Value!.Value, top.Value!.Value, s.HigherIsBetter!.Value)) top = s;
            }
        }
        // Each test (a kind and activity, as with skills) is scanned oldest first, so its last best is the latest.
        return (bests.GroupBy(b => (b.Kind, b.Activity)).Select(g => g.Last()).OrderByDescending(b => b.Date).Take(6).ToList(), bests.Count);
    }
}
