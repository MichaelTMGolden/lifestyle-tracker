using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>
/// The Writing pillar: Practise Hub writing sessions, Garmin "Writing" workouts, and one
/// credit per overlapping window. (Ported from feat/writing-pillar-sync without its
/// automatic bulk song exchange; shared songs use the v2 expected-revision commands.)
/// </summary>
public class WritingPillarTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    /// <summary>The Practise Hub session below ends here and ran 30 minutes (16:30 to 17:00 UTC).</summary>
    private static readonly DateTimeOffset SessionEnd = Now.AddHours(-1);
    private static DateOnly UtcDay(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);

    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    private static async Task<(AppDbContext db, int writing)> WithWritingHabit(string name = "Songwriting")
    {
        var db = Database();
        var writing = new Habit { Name = name, TracksTime = true };
        db.Habits.AddRange(new Habit { Name = "Reading" }, new Habit { Name = "Guitar", TracksTime = true }, writing);
        await db.SaveChangesAsync();
        return (db, writing.Id);
    }

    private static PractiseSessionInput Writing(string id, int minutes = 30, DateTimeOffset? end = null) =>
        new(id, "writing", "rhythm_prosody", "writing:prosody.scratch", "session", "Prosody scratch", null,
            null, null, null, null, null, minutes, Today, end ?? SessionEnd);

    private static GarminSyncService.GarminWorkout Garmin(string id, DateTimeOffset start, int minutes = 28,
        string type = "other", string? title = "Songwriting") => new(id, type, title, start, minutes, null, null, null, null);

    private static async Task<int> Minutes(AppDbContext db, int habit) =>
        (await db.HabitLogs.AsNoTracking().Where(l => l.HabitId == habit).ToListAsync()).Sum(l => l.Minutes);

    // ---- Practise Hub "writing" instrument ----

    [Fact]
    public async Task Writing_sessions_are_accepted_and_go_to_the_writing_habit()
    {
        var (db, writing) = await WithWritingHabit();
        var r = await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now);
        Assert.Empty(r.Rejected);
        Assert.Equal((1, 30), (r.Created, r.MinutesAdded));
        Assert.Equal(writing, (await db.PractiseSessions.SingleAsync()).HabitId);
        Assert.Equal(30, await Minutes(db, writing));
    }

    [Fact]
    public void Writing_has_the_six_lyric_analyzer_areas()
    {
        Assert.Equal(["observation_ideas", "imagery_wordcraft", "hooks_central_line", "rhythm_prosody", "structure_arc", "revision_finishing"],
            PractiseProgress.AreasFor["writing"]);
        var session = new PractiseSession
        {
            ExternalId = "w", Instrument = "writing", Area = "hooks_central_line", Activity = "writing:hook",
            DurationMinutes = 20, RecordedOn = Today, RecordedAt = SessionEnd,
        };
        var progress = PractiseProgress.Build("writing", [session], Today);
        Assert.Equal(6, progress.Areas.Count);
        Assert.Equal(20, progress.Areas.Single(a => a.Area == "hooks_central_line").Minutes30);
    }

    [Theory]
    [InlineData("Writing")]
    [InlineData("Write every day")]
    [InlineData("Lyrics")]
    [InlineData("Songwriting")]
    public async Task The_writing_habit_is_found_by_name(string name)
    {
        var (db, writing) = await WithWritingHabit(name);
        var habits = await PractiseHubEndpoints.ResolvedHabitsAsync(db);
        Assert.Equal(writing, habits.Writing);
        Assert.Null(habits.Voice);
    }

    [Fact]
    public async Task Unknown_instruments_are_still_rejected()
    {
        var (db, _) = await WithWritingHabit();
        var r = await PractiseHubEndpoints.IngestAsync(db, [Writing("x") with { Instrument = "drums" }], Today, Now);
        Assert.Contains("writing", Assert.Single(r.Rejected).Reason);
    }

    // ---- Garmin "Writing" workouts ----

    [Theory]
    [InlineData("writing", "Writing")]
    [InlineData("Songwriting", "Writing")]
    [InlineData("lyrics", "Writing")]
    [InlineData("Running", "Run")]
    [InlineData("other", "Other")]
    public void Writing_types_normalize(string raw, string expected) => Assert.Equal(expected, WorkoutStore.NormalizeType(raw));

    [Fact]
    public async Task A_garmin_writing_workout_credits_the_writing_habit_once()
    {
        var (db, writing) = await WithWritingHabit();
        var start = SessionEnd.AddMinutes(-30);
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", start)], Today, UtcDay);
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", start)], Today, UtcDay); // re-sync
        Assert.Equal("Writing", (await db.Workouts.SingleAsync()).Type);
        Assert.Equal(28, await Minutes(db, writing));
    }

    [Fact]
    public async Task Without_a_writing_habit_the_workout_goes_to_other()
    {
        var db = Database();
        var other = new Habit { Name = "Creative time", TracksTime = true };
        db.Habits.Add(other);
        await db.SaveChangesAsync();
        await WorkoutStore.SaveHabitsAsync(db, new WorkoutHabits(null, null, other.Id));
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", SessionEnd, type: "writing", title: null)], Today, UtcDay);
        Assert.Equal(28, await Minutes(db, other.Id));
    }

    [Fact]
    public async Task A_run_named_after_lyrics_stays_a_run()
    {
        var (db, writing) = await WithWritingHabit();
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("r1", SessionEnd, type: "running", title: "Lyrics run")], Today, UtcDay);
        Assert.Equal("Run", (await db.Workouts.SingleAsync()).Type);
        Assert.Equal(0, await Minutes(db, writing));
    }

    // ---- One credit per overlapping window (+/-5 minutes), both directions ----

    [Fact]
    public async Task A_session_after_an_overlapping_garmin_workout_adds_nothing_but_is_kept()
    {
        var (db, writing) = await WithWritingHabit();
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", SessionEnd.AddMinutes(-27))], Today, UtcDay);
        var r = await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now);
        Assert.Equal((1, 0, 1), (r.Created, r.MinutesAdded, r.AlreadyCounted));
        var again = await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now); // resend
        Assert.Equal((1, 0), (again.Updated, again.MinutesAdded));
        Assert.Equal(28, await Minutes(db, writing));
        Assert.Single(db.PractiseSessions);
        Assert.Single(db.Workouts);
    }

    [Fact]
    public async Task A_garmin_workout_after_an_overlapping_session_adds_nothing_but_is_kept()
    {
        var (db, writing) = await WithWritingHabit();
        await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now);
        // Starts four minutes after the session ended: inside the five-minute tolerance.
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", SessionEnd.AddMinutes(4))], Today, UtcDay);
        Assert.Equal(30, await Minutes(db, writing));
        Assert.Equal("Writing", (await db.Workouts.SingleAsync()).Type);
        Assert.Single(db.PractiseSessions);
    }

    [Fact]
    public async Task Windows_more_than_five_minutes_apart_both_count()
    {
        var (db, writing) = await WithWritingHabit();
        await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now);
        await GarminSyncService.UpsertWorkoutsAsync(db, [Garmin("g1", SessionEnd.AddMinutes(6))], Today, UtcDay);
        var later = await PractiseHubEndpoints.IngestAsync(db, [Writing("w2", 10, SessionEnd.AddMinutes(-60))], Today, Now);
        Assert.Equal((10, 0), (later.MinutesAdded, later.AlreadyCounted));
        Assert.Equal(30 + 28 + 10, await Minutes(db, writing));
    }

    [Fact]
    public async Task A_garmin_workout_that_never_credited_does_not_block_the_session()
    {
        // The workout landed in the past backfill window (too old to credit), so the session must still count.
        var (db, writing) = await WithWritingHabit();
        var source = await WorkoutStore.SourceAsync(db, SourceKind.Garmin, "Garmin");
        db.Workouts.Add(new Workout
        {
            DataSourceId = source.Id, ExternalId = "uncredited", Type = "Writing",
            StartedAt = SessionEnd.AddMinutes(-30), DurationMinutes = 30,
        });
        await db.SaveChangesAsync();
        var r = await PractiseHubEndpoints.IngestAsync(db, [Writing("w1")], Today, Now);
        Assert.Equal((30, 0), (r.MinutesAdded, r.AlreadyCounted));
        Assert.Equal(30, await Minutes(db, writing));
    }
}
