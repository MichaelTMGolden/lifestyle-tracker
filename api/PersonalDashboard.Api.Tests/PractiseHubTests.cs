using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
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
}
