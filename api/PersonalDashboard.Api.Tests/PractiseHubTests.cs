using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>Sessions pushed from Practise Hub: stored as sent, minutes counted once.</summary>
public class PractiseHubTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);

    private static async Task<(AppDbContext db, int singing, int guitar)> Database()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var singing = new Habit { Name = "Singing", TracksTime = true };
        var guitar = new Habit { Name = "Guitar practice", TracksTime = true };
        db.Habits.AddRange(new Habit { Name = "Reading" }, singing, guitar);
        await db.SaveChangesAsync();
        return (db, singing.Id, guitar.Id);
    }

    private static PractiseSessionInput Session(string id, string instrument = "guitar", int minutes = 5, DateOnly? on = null, double? value = 120) =>
        new(id, instrument, instrument == "voice" ? "pitch_ear" : "technique_speed", "scales:major.linear", "session", "Scales", "Major · Linear",
            value, "best clean tempo", true, "120 bpm", JsonDocument.Parse("""{"onTimePct":97}""").RootElement, minutes, on ?? Today, Now.AddHours(-1));

    private static Task<HabitLog?> Log(AppDbContext db, int id, DateOnly date) =>
        db.HabitLogs.AsNoTracking().FirstOrDefaultAsync(l => l.HabitId == id && l.Date == date);

    [Fact]
    public async Task Stores_the_session_as_sent_and_adds_minutes_to_the_right_habit()
    {
        var (db, singing, guitar) = await Database();
        var r = await PractiseHubEndpoints.IngestAsync(db, [Session("a1"), Session("v1", "voice", 3, value: 8.5)], Today, Now);
        Assert.Equal((2, 0, 8, 0), (r.Created, r.Updated, r.MinutesAdded, r.NotAddedToHabit));
        var row = await db.PractiseSessions.SingleAsync(s => s.ExternalId == "a1");
        Assert.Equal((120.0, "best clean tempo", true, "120 bpm"), (row.Value!.Value, row.Unit!, row.HigherIsBetter!.Value, row.Display!));
        Assert.Equal("""{"onTimePct":97}""", row.MetricsJson);
        Assert.Equal(guitar, row.HabitId);
        Assert.Equal(5, (await Log(db, guitar, Today))!.Minutes);
        Assert.Equal(3, (await Log(db, singing, Today))!.Minutes);
    }

    [Fact]
    public async Task Sending_the_same_session_again_never_adds_minutes_twice()
    {
        var (db, _, guitar) = await Database();
        await PractiseHubEndpoints.IngestAsync(db, [Session("a1")], Today, Now);
        var r = await PractiseHubEndpoints.IngestAsync(db, [Session("a1", value: 124)], Today, Now);
        Assert.Equal((0, 1, 0), (r.Created, r.Updated, r.MinutesAdded));
        Assert.Equal(5, (await Log(db, guitar, Today))!.Minutes);
        Assert.Equal(124, (await db.PractiseSessions.SingleAsync()).Value);
    }

    [Fact]
    public async Task Old_sessions_are_kept_without_backfilling_the_habit()
    {
        var (db, _, guitar) = await Database();
        var r = await PractiseHubEndpoints.IngestAsync(db, [Session("old", on: Today.AddDays(-30))], Today, Now);
        Assert.Equal((1, 0, 1), (r.Created, r.MinutesAdded, r.NotAddedToHabit));
        Assert.Null(await Log(db, guitar, Today.AddDays(-30)));
        Assert.Null((await db.PractiseSessions.SingleAsync()).HabitId);
    }

    [Fact]
    public async Task Bad_sessions_are_rejected_one_by_one()
    {
        var (db, _, _) = await Database();
        var bad = Session("x") with { Instrument = "drums" };
        var noId = Session("y") with { ExternalId = "../etc" };
        var r = await PractiseHubEndpoints.IngestAsync(db, [bad, noId, Session("ok")], Today, Now);
        Assert.Equal(1, r.Created);
        Assert.Equal(2, r.Rejected.Count);
        Assert.Contains("instrument", r.Rejected[0].Reason);
    }

    [Fact]
    public async Task Habits_are_found_by_name_unless_chosen()
    {
        var (db, singing, guitar) = await Database();
        Assert.Equal(new PractiseHabits(singing, guitar), await PractiseHubEndpoints.ResolvedHabitsAsync(db));
        db.AppSecrets.Add(new AppSecret { Key = "practisehub.habits", Value = JsonSerializer.Serialize(new PractiseHabits(guitar, null)) });
        await db.SaveChangesAsync();
        Assert.Equal(new PractiseHabits(guitar, guitar), await PractiseHubEndpoints.ResolvedHabitsAsync(db));
    }

    [Fact]
    public async Task A_timestamp_with_an_offset_is_stored_in_utc_on_its_local_day()
    {
        var (db, _, _) = await Database();
        var local = new DateTimeOffset(2026, 12, 11, 0, 30, 0, TimeSpan.FromHours(1));
        await PractiseHubEndpoints.IngestAsync(db, [Session("tz") with { RecordedOn = null, RecordedAt = local }], Today, Now);
        var row = await db.PractiseSessions.SingleAsync();
        Assert.Equal(TimeSpan.Zero, row.RecordedAt.Offset);
        Assert.Equal(local.UtcDateTime, row.RecordedAt.UtcDateTime);
        Assert.Equal(new DateOnly(2026, 12, 11), row.RecordedOn);
    }

    [Fact]
    public async Task Minutes_that_could_not_land_are_added_on_a_later_resend_once()
    {
        var (db, _, guitar) = await Database();
        var tomorrow = Today.AddDays(1);
        var first = await PractiseHubEndpoints.IngestAsync(db, [Session("early", on: tomorrow)], Today, Now);
        Assert.Equal((1, 0, 1), (first.Created, first.MinutesAdded, first.NotAddedToHabit));
        var later = await PractiseHubEndpoints.IngestAsync(db, [Session("early", on: tomorrow)], tomorrow, Now.AddDays(1));
        Assert.Equal((1, 5), (later.Updated, later.MinutesAdded));
        var again = await PractiseHubEndpoints.IngestAsync(db, [Session("early", on: tomorrow)], tomorrow, Now.AddDays(1));
        Assert.Equal(0, again.MinutesAdded);
        Assert.Equal(5, (await Log(db, guitar, tomorrow))!.Minutes);
        Assert.Equal(guitar, (await db.PractiseSessions.SingleAsync()).HabitId);
    }

    [Fact]
    public async Task Without_a_time_zone_a_session_east_of_utc_still_counts_today()
    {
        var (db, _, guitar) = await Database();
        // 23:50 UTC on the 10th is already the 11th in UTC+1; the app says the 11th.
        var now = new DateTimeOffset(2026, 12, 10, 23, 55, 0, TimeSpan.Zero);
        var s = Session("east", on: Today) with { RecordedAt = new DateTimeOffset(2026, 12, 10, 23, 50, 0, TimeSpan.Zero) };
        var r = await PractiseHubEndpoints.IngestAsync(db, [s], null, now);
        Assert.Equal(5, r.MinutesAdded);
        Assert.Equal(5, (await Log(db, guitar, Today))!.Minutes);
        // But not two days ahead.
        var far = await PractiseHubEndpoints.IngestAsync(db, [Session("far", on: Today.AddDays(2)) with { RecordedAt = now }], null, now);
        Assert.Equal(1, far.NotAddedToHabit);
    }

    [Fact]
    public async Task Minutes_already_added_by_an_unfinished_upload_are_linked_not_added_again()
    {
        var (db, _, guitar) = await Database();
        await HabitWrites.AddMinutesAsync(db, guitar, Today, 5, WorkoutStore.RequestId(SourceKind.PractiseHub, "half"), Today);
        var r = await PractiseHubEndpoints.IngestAsync(db, [Session("half")], Today, Now);
        Assert.Equal((1, 0, 0), (r.Created, r.MinutesAdded, r.NotAddedToHabit));
        Assert.Equal(guitar, (await db.PractiseSessions.SingleAsync()).HabitId);
        Assert.Equal(5, (await Log(db, guitar, Today))!.Minutes);
    }
}
