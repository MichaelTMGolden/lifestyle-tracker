using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>
/// The Writing pillar: Practise Hub writing sessions, the SongAnvil sync behind the
/// ingest key, Garmin "Writing" workouts, and one credit per overlapping window.
/// </summary>
public class WritingPillarTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    /// <summary>The Practise Hub session below ends here and ran 30 minutes (16:30 to 17:00 UTC).</summary>
    private static readonly DateTimeOffset SessionEnd = Now.AddHours(-1);
    private static DateOnly UtcDay(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);
    private const string Key = "fixture-practise-hub-key";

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

    // ---- /api/ingest/practise-hub/songs ----

    private static async Task<AppDbContext> SongsDatabase()
    {
        var db = Database();
        await PractiseHubEndpoints.ReplaceKeyAsync(db, PractiseHubEndpoints.Hash(Key));
        return db;
    }

    private static HttpRequest Request(string? key, string? json = null)
    {
        var context = new DefaultHttpContext();
        if (key is not null) context.Request.Headers.Authorization = $"Bearer {key}";
        if (json is not null)
        {
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        }
        return context.Request;
    }

    private static int? Status(IResult r) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode;

    private static async Task<SongSyncResult> Post(AppDbContext db, string json)
    {
        var r = await PractiseHubEndpoints.SongsPostAsync(Request(Key, json), db);
        Assert.Equal(200, Status(r));
        return Assert.IsType<SongSyncResult>(Assert.IsAssignableFrom<IValueHttpResult>(r).Value);
    }

    private static SongSyncInput Song(string clientId, DateTimeOffset updatedAt, string stage = "vault", int? id = null, string? lyrics = null) =>
        new(id, clientId, $"Song {clientId}", stage, null, null, null, null, lyrics, null, null, updatedAt);

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task Songs_refuse_a_missing_or_wrong_key(string? key)
    {
        await using var db = await SongsDatabase();
        Assert.Equal(401, Status(await PractiseHubEndpoints.SongsGetAsync(Request(key), db)));
        Assert.Equal(401, Status(await PractiseHubEndpoints.SongsPostAsync(Request(key, """{"songs":[]}"""), db)));
        Assert.Empty(db.SongProjects);
    }

    [Fact]
    public async Task Songs_refuse_every_key_when_none_was_issued()
    {
        await using var db = Database();
        Assert.Equal(401, Status(await PractiseHubEndpoints.SongsGetAsync(Request(Key), db)));
    }

    [Fact]
    public async Task Songs_get_lists_the_server_rows_with_the_right_key()
    {
        await using var db = await SongsDatabase();
        await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Breaking Point", CentralLine: "Hold the line"));
        var r = await PractiseHubEndpoints.SongsGetAsync(Request(Key), db);
        Assert.Equal(200, Status(r));
        var body = Assert.IsType<SongSyncResult>(Assert.IsAssignableFrom<IValueHttpResult>(r).Value);
        var row = Assert.Single(body.Songs);
        Assert.Equal(("Breaking Point", "vault", "Hold the line"), (row.Title, row.Stage, row.CentralLine));
        Assert.Equal((2, 30, 6), (body.AnvilMax, body.VaultMax, body.CampaignMax));
    }

    [Fact]
    public async Task A_new_song_is_created_and_echoes_the_client_id_and_a_resend_maps_to_it()
    {
        await using var db = await SongsDatabase();
        const string json = """
            {"songs":[{"clientId":"local-1","title":"God Bless","stage":"anvil","currentLyricsText":"first line",
              "notes":"{\"dossier\":{\"premise\":\"x\"}}","updatedAt":"2026-12-11T10:00:00Z"}]}
            """;
        var first = await Post(db, json);
        var outcome = Assert.Single(first.Results);
        Assert.Equal(("created", "local-1", 0), (outcome.Status, outcome.ClientId, outcome.Index));
        var row = Assert.Single(first.Songs);
        Assert.Equal((outcome.Id!.Value, "local-1", true, "first line"), (row.Id, row.ClientId, row.InAnvil, row.InitialDraftText));
        Assert.Equal("{\"dossier\":{\"premise\":\"x\"}}", row.Notes); // stored as sent

        var resent = await Post(db, json); // the reply was lost; the app sends the create again
        Assert.Equal(("stale", outcome.Id), (resent.Results[0].Status, resent.Results[0].Id));
        Assert.Single(db.SongProjects);
    }

    [Fact]
    public async Task Last_write_wins_on_updated_at()
    {
        await using var db = await SongsDatabase();
        var t0 = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        var id = (await SongAnvilEndpoints.SyncAsync(db, [Song("c1", t0, lyrics: "server draft")], Now)).Results[0].Id;

        var older = await SongAnvilEndpoints.SyncAsync(db, [Song("c1", t0.AddMinutes(-1), id: id, lyrics: "older draft")], Now);
        Assert.Equal("stale", older.Results[0].Status);
        Assert.Equal("server draft", older.Songs.Single().CurrentLyricsText); // the app pulls this one

        var same = await SongAnvilEndpoints.SyncAsync(db, [Song("c1", t0, id: id, lyrics: "same stamp")], Now);
        Assert.Equal("stale", same.Results[0].Status);

        var newer = await SongAnvilEndpoints.SyncAsync(db, [Song("c1", t0.AddMinutes(1), id: id, lyrics: "newer draft")], Now);
        Assert.Equal("updated", newer.Results[0].Status);
        var row = newer.Songs.Single();
        Assert.Equal(("newer draft", "server draft", t0.AddMinutes(1)), (row.CurrentLyricsText, row.InitialDraftText, row.UpdatedAt));
    }

    [Fact]
    public async Task A_cap_break_rejects_only_that_row()
    {
        await using var db = await SongsDatabase();
        var t = Now.AddHours(-2);
        await SongAnvilEndpoints.SyncAsync(db, [Song("a1", t, "anvil"), Song("a2", t, "anvil")], Now);
        var r = await SongAnvilEndpoints.SyncAsync(db, [Song("a3", t, "anvil"), Song("v1", t)], Now);
        Assert.Equal("rejected", r.Results[0].Status);
        Assert.Contains("Anvil", r.Results[0].Reason);
        Assert.Equal("a3", r.Results[0].ClientId);
        Assert.Equal("created", r.Results[1].Status);
        Assert.Equal(3, r.Songs.Count);
    }

    [Fact]
    public async Task Moving_one_song_out_of_the_anvil_and_another_in_works_in_either_order()
    {
        await using var db = await SongsDatabase();
        var t = Now.AddHours(-2);
        var seeded = await SongAnvilEndpoints.SyncAsync(db, [Song("a1", t, "anvil"), Song("a2", t, "anvil"), Song("v1", t)], Now);
        var (a1, v1) = (seeded.Results[0].Id, seeded.Results[2].Id);
        var r = await SongAnvilEndpoints.SyncAsync(db, [Song("v1", t.AddMinutes(5), "anvil", v1), Song("a1", t.AddMinutes(5), "shipped", a1)], Now);
        Assert.Equal(["updated", "updated"], r.Results.Select(x => x.Status));
        Assert.Equal(2, r.Songs.Count(s => s.InAnvil));
    }

    [Fact]
    public async Task Bad_rows_are_rejected_with_a_reason()
    {
        await using var db = await SongsDatabase();
        var r = await SongAnvilEndpoints.SyncAsync(db,
        [
            Song("ok", Now.AddMinutes(-1)),
            Song("nostamp", Now) with { UpdatedAt = null },
            Song("future", Now.AddDays(2)),
            Song("badstage", Now, "drawer"),
            Song("gone", Now, id: 999),
            Song("../x", Now),
        ], Now);
        Assert.Equal(["created", "rejected", "rejected", "rejected", "rejected", "rejected"], r.Results.Select(x => x.Status));
        Assert.All(r.Results.Skip(1), x => Assert.False(string.IsNullOrWhiteSpace(x.Reason)));
    }

    [Fact]
    public void The_reply_uses_camel_case_field_names()
    {
        var result = new SongSyncResult(Now, 2, 30, 6, [new(0, "c1", 7, "created")],
            [new(7, "c1", "T", "vault", false, false, false, null, "", "", null, null, Now, Now, null)]);
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var name in new[] { "\"serverTime\"", "\"results\"", "\"songs\"", "\"clientId\"", "\"status\"", "\"updatedAt\"", "\"currentLyricsText\"", "\"anvilMax\"" })
            Assert.Contains(name, json);
    }
}
