using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Pillars;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class PillarScoringTests
{
    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"pillar-tests-{Guid.NewGuid()}")
            .Options);

    [Fact]
    public void ExerciseClassifier_Categorizes_Big5_And_Overrides()
    {
        var sq = ExerciseClassifier.Classify("Barbell Back Squat");
        Assert.Equal(("squat", "legs", true), (sq.MovementBucket, sq.PplGroup, sq.IsCompound));

        var bp = ExerciseClassifier.Classify("Incline Bench Press (Dumbbell)");
        Assert.Equal(("horizontal_push", "push", true), (bp.MovementBucket, bp.PplGroup, bp.IsCompound));

        var row = ExerciseClassifier.Classify("Chest Supported T-Bar Row");
        Assert.Equal(("horizontal_pull", "pull", true), (row.MovementBucket, row.PplGroup, row.IsCompound));

        var ov = new Dictionary<string, ExerciseClassification>
        {
            ["nordic curl"] = new ExerciseClassification { NormalizedName = "nordic curl", MovementBucket = "hinge", PplGroup = "legs", IsCompound = true },
        };
        var nordic = ExerciseClassifier.Classify("Nordic Curl", ov);
        Assert.Equal(("hinge", "legs", true), (nordic.MovementBucket, nordic.PplGroup, nordic.IsCompound));
    }

    [Fact]
    public async Task TwoSeparateDay_Ladder_Rule_And_Telemetry_Max_Rule_Work()
    {
        await using var db = NewDb();
        await SanctuarySeeder.SeedRealScaffoldAsync(db);
        var today = new DateOnly(2026, 11, 20);

        // 1 pass = provisional -> 0.0 objective floor
        db.SkillLadderPasses.Add(new SkillLadderPass
        {
            PillarKey = "athleticism", SpokeKey = "calisthenics", TierCode = "cal_mu_1", PassedOn = today, RecordedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        var ov1 = await PillarScoringService.ComputeAllAsync(db, today);
        var cal1 = ov1.Pillars.First(p => p.Key == "athleticism").Spokes.First(s => s.Key == "calisthenics");
        Assert.Equal(0, cal1.ObjectiveBase);
        Assert.Equal(1, cal1.ProvisionalLadderCount);
        Assert.Equal(0, cal1.LockedLadderCount);

        // 2nd pass on a DIFFERENT calendar day locks Tier 1 (floor 2.0 averaged across 4 chains = 0.5)
        db.SkillLadderPasses.Add(new SkillLadderPass
        {
            PillarKey = "athleticism", SpokeKey = "calisthenics", TierCode = "cal_mu_1", PassedOn = today.AddDays(-1), RecordedAt = DateTimeOffset.UtcNow,
        });
        // Studio telemetry for singing pitch_ear beats zero ladder floor, plus spoke practice momentum
        db.SkillTelemetryRecords.Add(new SkillTelemetryRecord
        {
            Source = SourceKind.StudioRig,
            ExternalId = "session-1",
            PillarKey = "singing",
            SpokeKey = "pitch_ear",
            Score = 6.8,
            ExerciseName = "Interval Drill 120bpm",
            RecordedOn = today,
            RecordedAt = DateTimeOffset.UtcNow,
        });
        db.SpokePracticeLogs.Add(new SpokePracticeLog
        {
            PillarKey = "singing",
            SpokeKey = "pitch_ear",
            Date = today,
            Minutes = 60, // 60/120 * 1.5 = 0.75 momentum
            LoggedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        var ov2 = await PillarScoringService.ComputeAllAsync(db, today);
        var cal2 = ov2.Pillars.First(p => p.Key == "athleticism").Spokes.First(s => s.Key == "calisthenics");
        Assert.Equal(0.5, cal2.ObjectiveBase);
        Assert.Equal(1, cal2.LockedLadderCount);

        var pitch = ov2.Pillars.First(p => p.Key == "singing").Spokes.First(s => s.Key == "pitch_ear");
        Assert.Equal(6.8, pitch.ObjectiveBase);
        Assert.Equal(0.75, pitch.Momentum);
        Assert.Equal(7.55, pitch.Total);
    }

    [Fact]
    public async Task Hevy_Strength_Hypertrophy_And_IronMarks_Score_Deterministically()
    {
        await using var db = NewDb();
        await SanctuarySeeder.SeedRealScaffoldAsync(db);
        var today = new DateOnly(2026, 11, 20);
        var hevy = new DataSource { Name = "Hevy", Kind = SourceKind.Hevy };
        db.DataSources.Add(hevy);
        await db.SaveChangesAsync();

        db.Workouts.AddRange(
            new Workout
            {
                DataSourceId = hevy.Id, ExternalId = "h1", Type = "Strength", Title = "Push + Legs",
                StartedAt = new DateTimeOffset(today.AddDays(-10).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero),
                DurationMinutes = 60,
                Sets =
                [
                    new WorkoutSet { ExerciseIndex = 0, Exercise = "Back Squat", SetIndex = 0, Kind = "normal", WeightKg = 100, Reps = 5 },
                    new WorkoutSet { ExerciseIndex = 1, Exercise = "Bench Press", SetIndex = 0, Kind = "normal", WeightKg = 80, Reps = 5 },
                    new WorkoutSet { ExerciseIndex = 2, Exercise = "Deadlift", SetIndex = 0, Kind = "normal", WeightKg = 140, Reps = 5 },
                ],
            },
            new Workout
            {
                DataSourceId = hevy.Id, ExternalId = "h2", Type = "Strength", Title = "PR Day",
                StartedAt = new DateTimeOffset(today.AddDays(-2).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero),
                DurationMinutes = 60,
                Sets =
                [
                    new WorkoutSet { ExerciseIndex = 0, Exercise = "Back Squat", SetIndex = 0, Kind = "normal", WeightKg = 115, Reps = 5 }, // PR Iron Mark!
                ],
            });
        await db.SaveChangesAsync();

        var ov = await PillarScoringService.ComputeAllAsync(db, today);
        var ath = ov.Pillars.First(p => p.Key == "athleticism");
        var strength = ath.Spokes.First(s => s.Key == "strength");
        var hyper = ath.Spokes.First(s => s.Key == "hypertrophy");

        Assert.Equal(75, ov.BodyweightKg); // fallback bodyweight
        Assert.True(ov.BodyweightIsFallback);
        Assert.True(ov.IronMarksCount >= 1);
        Assert.True(strength.ObjectiveBase > 5.0);
        Assert.True(hyper.ObjectiveBase > 0);
    }

    [Fact]
    public async Task WorkoutStore_Deduplicates_CrossSource_Within_Five_Minutes()
    {
        await using var db = NewDb();
        var today = new DateOnly(2026, 11, 20);
        var garmin = await WorkoutStore.SourceAsync(db, SourceKind.Garmin, "Garmin (live)");
        var strava = await WorkoutStore.SourceAsync(db, SourceKind.Strava, "Strava");
        var start = new DateTimeOffset(2026, 11, 20, 7, 0, 0, TimeSpan.Zero);

        var created1 = await WorkoutStore.UpsertAsync(
            db, garmin,
            new IncomingWorkout("g1", "Run", "Morning Run", start, start.AddMinutes(32), 32, 5400, 380, null),
            today, null, WorkoutStore.OwnDay);

        // Strava copy arrives 3 minutes offset, bringing HR
        var created2 = await WorkoutStore.UpsertAsync(
            db, strava,
            new IncomingWorkout("s1", "Run", "Strava Morning Run", start.AddMinutes(3), start.AddMinutes(35), 32, 5420, null, 152),
            today, null, WorkoutStore.OwnDay);

        Assert.True(created1);
        Assert.False(created2);
        var all = await db.Workouts.ToListAsync();
        Assert.Single(all);
        Assert.Equal(152, all[0].AverageHeartRate);
        Assert.Equal(380, all[0].Calories);
    }
}
