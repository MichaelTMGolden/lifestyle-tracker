using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Health;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Writing;

namespace PersonalDashboard.Api.Pillars;

public record SpokeScoreRow(
    string Key,
    string Label,
    double ObjectiveBase,
    double Momentum,
    double Total,
    int Minutes28d,
    string SourceSummary,
    int LockedLadderCount,
    int ProvisionalLadderCount);

public record PillarSummaryRow(
    string Key,
    string Name,
    string Subtitle,
    int? HabitId,
    double AverageScore,
    int TotalMinutes28d,
    List<SpokeScoreRow> Spokes,
    int ActiveBossesCount);

public record LadderTierState(
    string Code,
    string PillarKey,
    string SpokeKey,
    string Chain,
    string ChainLabel,
    int Level,
    string Label,
    string Criteria,
    double BaseFloor,
    string Status,
    int DistinctDays,
    List<DateOnly> PassedDates,
    List<long> PassIds);

public record TelemetrySummaryRow(
    long Id,
    string PillarKey,
    string SpokeKey,
    double Score,
    string? ExerciseName,
    int? DurationMinutes,
    DateOnly RecordedOn);

public record PillarsOverviewResponse(
    DateOnly AsOf,
    double BodyweightKg,
    bool BodyweightIsFallback,
    DateOnly? BodyweightDate,
    int IronMarksCount,
    int LockedTiersTotal,
    List<PillarSummaryRow> Pillars,
    List<LadderTierState> Ladders,
    List<TelemetrySummaryRow> RecentTelemetry);

/// <summary>
/// Blended Deterministic Scoring Engine:
/// Spoke Score (0-10) = Objective Base (0.0-8.5) + Practice Momentum (0.0-1.5).
/// Zero subjective self-rating sliders.
/// </summary>
public static class PillarScoringService
{
    public static async Task<PillarsOverviewResponse> ComputeAllAsync(
        AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        var settings = await db.DashboardSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new DashboardSettings();

        var habits = await db.Habits.AsNoTracking().Where(h => !h.Archived).ToListAsync(ct);
        var since28 = today.AddDays(-27);
        var since90 = today.AddDays(-89);
        var since90Utc = new DateTimeOffset(since90.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var since28Utc = new DateTimeOffset(since28.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var since365Utc = new DateTimeOffset(today.AddDays(-365).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var habitLogs28 = await db.HabitLogs.AsNoTracking()
            .Where(l => l.Date >= since28 && l.Date <= today && l.Minutes > 0)
            .ToListAsync(ct);

        var spokeLogs28 = await db.SpokePracticeLogs.AsNoTracking()
            .Where(l => l.Date >= since28 && l.Date <= today && l.Minutes > 0)
            .ToListAsync(ct);

        var passes = await db.SkillLadderPasses.AsNoTracking()
            .OrderBy(p => p.PassedOn)
            .ToListAsync(ct);

        var telemetry90 = await db.SkillTelemetryRecords.AsNoTracking()
            .Where(t => t.RecordedOn >= since90 && t.RecordedOn <= today)
            .OrderByDescending(t => t.RecordedOn).ThenByDescending(t => t.Id)
            .ToListAsync(ct);

        var workouts365 = await db.Workouts.AsNoTracking()
            .Include(w => w.Sets)
            .Include(w => w.DataSource)
            .Where(w => w.StartedAt >= since365Utc)
            .OrderBy(w => w.StartedAt)
            .ToListAsync(ct);

        var overrides = (await db.ExerciseClassifications.AsNoTracking().ToListAsync(ct))
            .ToDictionary(x => x.NormalizedName, x => x, StringComparer.OrdinalIgnoreCase);

        var weightSamples = DailyMetricAggregation.Select(
            await db.MetricSamples.AsNoTracking().Include(m => m.DataSource)
                .Where(m => m.MetricKey == "weight_kg" && m.Value > 25 && m.Value < 250)
                .ToListAsync(ct));
        var latestWeight = weightSamples.OrderByDescending(m => m.RecordedAt).FirstOrDefault();
        var fallbackBw = settings.FallbackBodyweightKg > 25 ? settings.FallbackBodyweightKg : 75.0;
        var bwKg = latestWeight is not null ? Math.Round(latestWeight.Value, 1) : fallbackBw;
        var bwFallback = latestWeight is null;
        var bwDate = latestWeight is not null ? DateOnly.FromDateTime(latestWeight.RecordedAt.UtcDateTime) : (DateOnly?)null;

        var vo2Sample = DailyMetricAggregation.Select(
            await db.MetricSamples.AsNoTracking().Include(m => m.DataSource)
                .Where(m => m.MetricKey == "vo2_max" && m.RecordedAt >= since365Utc && m.Value > 15 && m.Value < 95)
                .ToListAsync(ct))
            .OrderByDescending(m => m.RecordedAt)
            .FirstOrDefault();

        var songs = await db.SongProjects.AsNoTracking()
            .Where(s => s.Stage != "archived")
            .ToListAsync(ct);

        var openSkillGoals = await db.SkillGoals.AsNoTracking()
            .Where(g => g.DoneOn == null)
            .ToListAsync(ct);

        // --- Build 2-separate-day ladder status ---
        var passesByTier = passes.GroupBy(p => p.TierCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var ladderStates = PillarCatalog.Ladders.Select(tier =>
        {
            var list = passesByTier.GetValueOrDefault(tier.Code) ?? [];
            var distinctDates = list.Select(x => x.PassedOn).Distinct().OrderBy(d => d).ToList();
            var status = distinctDates.Count >= 2 ? "locked" : distinctDates.Count == 1 ? "provisional" : "open";
            return new LadderTierState(
                tier.Code, tier.PillarKey, tier.SpokeKey, tier.Chain, tier.ChainLabel, tier.Level,
                tier.Label, tier.Criteria, tier.BaseFloor, status, distinctDates.Count,
                distinctDates, list.Select(x => x.Id).ToList());
        }).ToList();

        // --- Hevy PR Iron Marks ---
        var ironMarks = CountHevyIronMarks(workouts365);

        // --- Athleticism deterministic metrics ---
        var strengthComputed = ComputeStrengthBase(workouts365.Where(w => w.StartedAt >= since90Utc), overrides, bwKg);
        var hypertrophyComputed = ComputeHypertrophyBase(workouts365.Where(w => w.StartedAt >= since28Utc), overrides);
        var calisthenicsComputed = ComputeLadderChainsBase(ladderStates, "athleticism", "calisthenics", 4);
        var mobilityComputed = ComputeLadderChainsBase(ladderStates, "athleticism", "mobility", 3);
        var cardioComputed = ComputeCardioBase(workouts365.Where(w => w.StartedAt >= since28Utc), vo2Sample?.Value);

        // --- Writing deterministic metrics ---
        var writingComputed = ComputeWritingBases(songs);

        // --- Assemble all 4 pillars ---
        var pillarRows = new List<PillarSummaryRow>(PillarCatalog.Pillars.Count);
        foreach (var pDef in PillarCatalog.Pillars)
        {
            var matchingHabits = habits.Where(h =>
                string.Equals(h.PillarKey, pDef.Key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(h.Name, pDef.Key, StringComparison.OrdinalIgnoreCase)
                || (pDef.Key == "athleticism" && string.Equals(h.Name, "Mobility", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var primaryHabit = habits.FirstOrDefault(h => string.Equals(h.PillarKey, pDef.Key, StringComparison.OrdinalIgnoreCase))
                ?? matchingHabits.FirstOrDefault();

            var pillarHabitIds = matchingHabits.Select(h => h.Id).ToHashSet();
            var habitMin28 = habitLogs28.Where(l => pillarHabitIds.Contains(l.HabitId)).Sum(l => l.Minutes);
            var workoutMin28 = pDef.Key == "athleticism"
                ? workouts365.Where(w => w.StartedAt >= since28Utc).Sum(w => w.DurationMinutes)
                : 0;

            var directBySpoke = spokeLogs28
                .Where(l => string.Equals(l.PillarKey, pDef.Key, StringComparison.OrdinalIgnoreCase))
                .GroupBy(l => l.SpokeKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Minutes), StringComparer.OrdinalIgnoreCase);

            var totalDirectMin = directBySpoke.Values.Sum();
            var totalPoolMin = Math.Max(totalDirectMin, habitMin28 + workoutMin28);
            var unassignedMin = Math.Max(0, totalPoolMin - totalDirectMin);
            var sharedPerSpoke = pDef.Spokes.Count > 0 ? unassignedMin / (double)pDef.Spokes.Count : 0;

            var spokeRows = new List<SpokeScoreRow>(pDef.Spokes.Count);
            foreach (var sDef in pDef.Spokes)
            {
                var spokeLadders = ladderStates
                    .Where(l => l.PillarKey == pDef.Key && l.SpokeKey == sDef.Key)
                    .ToList();
                var lockedCount = spokeLadders.Count(l => l.Status == "locked");
                var provisionalCount = spokeLadders.Count(l => l.Status == "provisional");

                var (objBase, summary) = ResolveSpokeBase(
                    pDef.Key, sDef.Key, spokeLadders, telemetry90,
                    strengthComputed, hypertrophyComputed, calisthenicsComputed, mobilityComputed, cardioComputed, writingComputed);

                var directMin = directBySpoke.GetValueOrDefault(sDef.Key);
                var effectiveMin = directMin + sharedPerSpoke;
                // 120m direct (or equivalent blended pool) in 28d saturates the 1.5 Practice Momentum cap
                var momentum = Math.Round(Math.Clamp(effectiveMin / 120.0 * 1.5, 0, 1.5), 2);
                var total = Math.Round(Math.Clamp(objBase + momentum, 0, 10.0), 2);

                spokeRows.Add(new SpokeScoreRow(
                    sDef.Key, sDef.Label, Math.Round(objBase, 2), momentum, total,
                    (int)Math.Round(directMin > 0 ? directMin : sharedPerSpoke),
                    summary, lockedCount, provisionalCount));
            }

            var avgScore = spokeRows.Count > 0 ? Math.Round(spokeRows.Average(s => s.Total), 2) : 0;
            var activeBosses = openSkillGoals.Count(g => pillarHabitIds.Contains(g.HabitId));

            pillarRows.Add(new PillarSummaryRow(
                pDef.Key, pDef.Name, pDef.Subtitle, primaryHabit?.Id,
                avgScore, totalPoolMin, spokeRows, activeBosses));
        }

        var lockedTotal = ladderStates.Count(l => l.Status == "locked");
        var recentTelem = telemetry90.Take(30)
            .Select(t => new TelemetrySummaryRow(t.Id, t.PillarKey, t.SpokeKey, t.Score, t.ExerciseName, t.DurationMinutes, t.RecordedOn))
            .ToList();

        return new PillarsOverviewResponse(
            today, bwKg, bwFallback, bwDate, ironMarks, lockedTotal, pillarRows, ladderStates, recentTelem);
    }

    public static int CountHevyIronMarks(IEnumerable<Workout> chronologicalWorkouts)
    {
        var bestByExercise = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var marks = 0;
        foreach (var w in chronologicalWorkouts.OrderBy(x => x.StartedAt))
        {
            if (w.Sets.Count == 0) continue;
            var sessionBest = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in w.Sets)
            {
                if (string.Equals(s.Kind, "warmup", StringComparison.OrdinalIgnoreCase)) continue;
                if (s.WeightKg is not > 0 || s.Reps is not (>= 1 and <= 15)) continue;
                var e1Rm = s.WeightKg.Value * (1.0 + s.Reps.Value / 30.0);
                var norm = ExerciseClassifier.NormalizeName(s.Exercise);
                if (norm.Length == 0) continue;
                if (!sessionBest.TryGetValue(norm, out var cur) || e1Rm > cur)
                    sessionBest[norm] = e1Rm;
            }
            foreach (var (ex, e1Rm) in sessionBest)
            {
                if (!bestByExercise.TryGetValue(ex, out var prev))
                {
                    bestByExercise[ex] = e1Rm;
                }
                else if (e1Rm >= prev + 0.25)
                {
                    bestByExercise[ex] = e1Rm;
                    marks++;
                }
            }
        }
        return marks;
    }

    private static (double Base, string Summary) ResolveSpokeBase(
        string pillarKey, string spokeKey,
        List<LadderTierState> spokeLadders, List<SkillTelemetryRecord> telemetry,
        (double Base, string Summary) strength,
        (double Base, string Summary) hypertrophy,
        (double Base, string Summary) calisthenics,
        (double Base, string Summary) mobility,
        (double Base, string Summary) cardio,
        (Dictionary<string, double> Spokes, string Summary) writing)
    {
        if (pillarKey == "athleticism")
        {
            return spokeKey switch
            {
                "strength" => strength,
                "hypertrophy" => hypertrophy,
                "calisthenics" => calisthenics,
                "cardio_engine" => cardio,
                "mobility" => mobility,
                _ => (0, "No data"),
            };
        }

        if (pillarKey == "writing")
        {
            var val = writing.Spokes.GetValueOrDefault(spokeKey);
            return (val, writing.Summary);
        }

        // Singing & Guitar: max(locked 2-day ladder base, latest telemetry 90d)
        var lockedFloor = spokeLadders.Where(l => l.Status == "locked").Select(l => l.BaseFloor).DefaultIfEmpty(0).Max();
        var latestTelem = telemetry.FirstOrDefault(t =>
            string.Equals(t.PillarKey, pillarKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.SpokeKey, spokeKey, StringComparison.OrdinalIgnoreCase));
        var telemScore = latestTelem is not null ? Math.Clamp(latestTelem.Score, 0, 8.5) : 0;
        var winner = Math.Max(lockedFloor, telemScore);

        string summary;
        if (winner == 0) summary = "Confirm a 2-day ladder or sync Studio Rig";
        else if (telemScore > lockedFloor && latestTelem is not null)
            summary = $"Studio Rig telemetry {telemScore:0.0} ({latestTelem.ExerciseName ?? latestTelem.RecordedOn.ToString("MMM d")})";
        else
            summary = $"Locked 2-day ladder floor ({lockedFloor:0.0}/8.5)";

        return (winner, summary);
    }

    private static (double Base, string Summary) ComputeStrengthBase(
        IEnumerable<Workout> workouts90, IReadOnlyDictionary<string, ExerciseClassification> overrides, double bwKg)
    {
        var targets = new Dictionary<string, (double Mult, string Label)>
        {
            ["squat"] = (1.75, "Squat"),
            ["hinge"] = (2.00, "Hinge"),
            ["horizontal_push"] = (1.25, "Push"),
            ["vertical_push"] = (0.85, "OHP"),
            ["vertical_pull"] = (1.35, "Pull"),
        };

        var bestPerBucket = new Dictionary<string, double>();
        foreach (var w in workouts90)
        {
            foreach (var s in w.Sets)
            {
                if (string.Equals(s.Kind, "warmup", StringComparison.OrdinalIgnoreCase)) continue;
                if (s.Reps is not (>= 1 and <= 12) || s.WeightKg is not > 0) continue;

                var c = ExerciseClassifier.Classify(s.Exercise, overrides);
                if (!targets.ContainsKey(c.MovementBucket)) continue;

                var load = s.WeightKg.Value;
                var lower = s.Exercise.ToLowerInvariant();
                // Bodyweight pull-up/chin-up adds user bodyweight to logged external plate weight
                if (c.MovementBucket == "vertical_pull" && !lower.Contains("pulldown") && load < bwKg * 0.9)
                    load += bwKg;

                var e1Rm = load * (1.0 + s.Reps.Value / 30.0);
                if (!bestPerBucket.TryGetValue(c.MovementBucket, out var prev) || e1Rm > prev)
                    bestPerBucket[c.MovementBucket] = e1Rm;
            }
        }

        if (bestPerBucket.Count == 0)
            return (0, $"Log Hevy compound lifts (BW ref {bwKg:0.#}kg)");

        var scores = new List<double>();
        var parts = new List<string>();
        foreach (var (bucket, (mult, lbl)) in targets)
        {
            if (!bestPerBucket.TryGetValue(bucket, out var e1Rm)) continue;
            var ratio = e1Rm / (bwKg * mult);
            scores.Add(Math.Min(8.5, ratio * 8.5));
            parts.Add($"{lbl} {e1Rm / bwKg:0.00}x");
        }

        // Require at least 3 distinct movement patterns for an unscaled 8.5 score
        var coverage = Math.Min(1.0, scores.Count / 3.0);
        var val = Math.Round(scores.Average() * coverage, 2);
        return (val, $"{string.Join(" · ", parts)} (BW {bwKg:0.#}kg)");
    }

    private static (double Base, string Summary) ComputeHypertrophyBase(
        IEnumerable<Workout> workouts28, IReadOnlyDictionary<string, ExerciseClassification> overrides)
    {
        int push = 0, pull = 0, legs = 0;
        foreach (var w in workouts28)
        {
            foreach (var s in w.Sets)
            {
                if (string.Equals(s.Kind, "warmup", StringComparison.OrdinalIgnoreCase)) continue;
                var c = ExerciseClassifier.Classify(s.Exercise, overrides);
                if (c.PplGroup == "push") push++;
                else if (c.PplGroup == "pull") pull++;
                else if (c.PplGroup == "legs") legs++;
            }
        }

        if (push + pull + legs == 0)
            return (0, "0 working sets in trailing 28d");

        const double targetPerGroup = 40.0; // ~10 hard sets/week per PPL group
        var avgRatio = (Math.Min(1.0, push / targetPerGroup)
            + Math.Min(1.0, pull / targetPerGroup)
            + Math.Min(1.0, legs / targetPerGroup)) / 3.0;

        return (Math.Round(avgRatio * 8.5, 2), $"28d PPL hard sets: {push}P / {pull}Pull / {legs}L");
    }

    private static (double Base, string Summary) ComputeLadderChainsBase(
        List<LadderTierState> allLadders, string pillarKey, string spokeKey, int expectedChains)
    {
        var chains = allLadders
            .Where(l => l.PillarKey == pillarKey && l.SpokeKey == spokeKey)
            .GroupBy(l => l.Chain)
            .ToList();

        var lockedFloors = chains
            .Select(g => g.Where(t => t.Status == "locked").Select(t => t.BaseFloor).DefaultIfEmpty(0).Max())
            .ToList();

        var avg = lockedFloors.Count > 0
            ? Math.Round(lockedFloors.Sum() / Math.Max(expectedChains, lockedFloors.Count), 2)
            : 0;

        var unlockedChains = lockedFloors.Count(v => v > 0);
        var prov = allLadders.Count(l => l.PillarKey == pillarKey && l.SpokeKey == spokeKey && l.Status == "provisional");
        var summary = unlockedChains == 0 && prov == 0
            ? $"0/{expectedChains} chains locked (needs 2 separate days)"
            : $"{unlockedChains}/{expectedChains} chains locked" + (prov > 0 ? $" · {prov} provisional (1/2)" : "");
        return (avg, summary);
    }

    private static (double Base, string Summary) ComputeCardioBase(IEnumerable<Workout> workouts28, double? vo2Max)
    {
        var runs = workouts28.Where(w => string.Equals(WorkoutStore.NormalizeType(w.Type), "Run", StringComparison.OrdinalIgnoreCase)).ToList();
        var km28 = runs.Sum(r => r.DistanceMeters ?? 0) / 1000.0;
        if (runs.Count == 0 && vo2Max is null)
            return (0, "Sync Garmin or Strava runs");

        double val;
        if (vo2Max is double v)
        {
            var kmPts = Math.Min(4.5, km28 / 80.0 * 4.5);
            var vo2Pts = Math.Clamp((v - 35.0) / 25.0, 0, 1.0) * 4.0;
            val = Math.Round(kmPts + vo2Pts, 2);
            return (val, $"{km28:0.#} km ({runs.Count} runs / 28d) · VO2 {v:0.#}");
        }

        val = Math.Round(Math.Min(6.0, km28 / 80.0 * 6.0) + Math.Min(2.5, runs.Count / 12.0 * 2.5), 2);
        return (val, $"{km28:0.#} km across {runs.Count} runs (28d)");
    }

    private static (Dictionary<string, double> Spokes, string Summary) ComputeWritingBases(List<SongProject> songs)
    {
        var keys = new[]
        {
            "observation_ideas", "imagery_wordcraft", "hooks_central_line",
            "rhythm_prosody", "structure_arc", "revision_finishing",
        };
        var empty = keys.ToDictionary(k => k, _ => 0.0);
        if (songs.Count == 0)
            return (empty, "Add drafts to Song Vault or Anvil");

        var activeOrShipped = songs.Where(s => s.InAnvil || s.InCampaign || s.Stage is "anvil" or "campaign" or "shipped").ToList();
        var sampleSet = activeOrShipped.Count > 0 ? activeOrShipped : songs;

        var analyses = sampleSet
            .Select(s => (Song: s, Analysis: LyricAnalyzer.Analyze(s.CurrentLyricsText, s.InitialDraftText, s.CentralLine)))
            .Where(x => x.Analysis.WordCount > 0)
            .ToList();

        if (analyses.Count == 0)
            return (empty, $"{songs.Count} songs in Vault (add lyrics to grade)");

        var spokes = new Dictionary<string, double>();
        foreach (var k in keys)
        {
            spokes[k] = Math.Round(analyses.Average(a => a.Analysis.SpokeScores.GetValueOrDefault(k)), 2);
        }

        // Factor Anvil Finish Rate + Band Lock bonus + CriticScore into revision_finishing
        var shippedCount = songs.Count(s => s.Stage == "shipped");
        var bandLockedCount = songs.Count(s => s.BandLocked);
        var anvilOpen = songs.Count(s => s.InAnvil);
        var finishDenom = shippedCount + anvilOpen;
        var finishRate = finishDenom > 0 ? (double)shippedCount / finishDenom : 0;
        var criticAvg = sampleSet.Where(s => s.CriticScore is > 0).Select(s => s.CriticScore!.Value).ToList();

        var revBoost = finishRate * 1.4 + Math.Min(1.2, bandLockedCount * 0.6);
        spokes["revision_finishing"] = Math.Round(Math.Clamp(spokes["revision_finishing"] + revBoost, 0, 8.5), 2);

        if (criticAvg.Count > 0)
        {
            var cScore = criticAvg.Average();
            foreach (var k in keys)
                spokes[k] = Math.Round(Math.Clamp(0.75 * spokes[k] + 0.25 * cScore, 0, 8.5), 2);
        }

        var vaultCount = songs.Count(s => s.Stage != "shipped");
        var summary = $"{anvilOpen}/2 Anvil · {vaultCount}/30 Vault · {shippedCount} Shipped"
            + (bandLockedCount > 0 ? $" · {bandLockedCount} Band Locked" : "");
        return (spokes, summary);
    }
}
