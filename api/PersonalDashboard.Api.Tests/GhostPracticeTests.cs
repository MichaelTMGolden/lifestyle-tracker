using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class GhostPracticeTests : IDisposable
{
    private readonly AppDbContext db = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
    private static readonly DateOnly Day = new(2026, 12, 12);
    private static readonly GhostHub Hub = new(Day, "Fretboard", "Rhythm", [new("Scales", 5, "Timing", false)]);
    private Task<GhostContext> Sync(GhostExchange request, string key = "a") =>
        GhostPractice.ExchangeAsync(db, Day, request, key, default);
    private static GhostExchange Remember() => new(1, Hub, new(Guid.NewGuid(), "remember", "Keep it quiet"));
    public void Dispose() => db.Dispose();

    [Fact]
    public async Task Consent_is_separate_from_session_uploads_and_bound_to_one_key()
    {
        await PractiseHubEndpoints.ReplaceKeyAsync(db, "a");
        Assert.False((await Sync(Remember())).Enabled);
        await GhostPractice.SetEnabledAsync(db, true, default);
        Assert.False((await Sync(Remember(), "wrong")).Enabled);
        Assert.Null((await Sync(new(1))).Hub);
        Assert.Single((await Sync(Remember())).Memories);
        Assert.DoesNotContain("Keep it quiet", (await db.AppSecrets.FindAsync(GhostPractice.StateKey))!.Value);
        await GhostPractice.SetEnabledAsync(db, false, default);
        var off = await Sync(new(1));
        Assert.False(off.Enabled);
        Assert.Null(off.Hub);
        Assert.Empty(off.Memories);
        await GhostPractice.SetEnabledAsync(db, true, default);
        var resumed = await Sync(new(1));
        Assert.Null(resumed.Hub);
        Assert.Single(resumed.Memories);
        await PractiseHubEndpoints.ReplaceKeyAsync(db, "b");
        Assert.False((await Sync(new(1), "b")).Enabled);
        await GhostPractice.SetEnabledAsync(db, true, default);
        Assert.False((await Sync(new(1))).Enabled);
        Assert.Empty((await Sync(new(1), "b")).Memories);
        await PractiseHubEndpoints.ReplaceKeyAsync(db, null);
        Assert.Empty(db.AppSecrets);
    }

    [Fact]
    public async Task Only_mapped_practice_facts_cross_and_repeated_refresh_does_not_log_minutes()
    {
        Habit guitar = new() { Name = "Guitar" }, other = new() { Name = "Organising" };
        db.AddRange(guitar, other, new Habit { Name = "Singing" });
        await db.SaveChangesAsync();
        await SkillGoals.CreateAsync(db, new(guitar.Id, "Alternate picking", null, ["Slow down"], Placement: "focus"), Day);
        await SkillGoals.CreateAsync(db, new(other.Id, "Private task", null, [], Placement: "focus"), Day);
        db.HabitLogs.AddRange(new HabitLog { HabitId = guitar.Id, Date = Day, Minutes = 12 },
            new HabitLog { HabitId = guitar.Id, Date = Day.AddDays(-6), Minutes = 4 },
            new HabitLog { HabitId = guitar.Id, Date = Day.AddDays(-7), Minutes = 2 });
        var plan = new SavedPlan(Day) { Picks = [new($"habit-{guitar.Id}", 15, "Private reason", "Private calendar")] };
        db.AppSecrets.Add(new() { Key = "day-plan.v1.2026-12-12", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(plan)) });
        await db.SaveChangesAsync();
        await PractiseHubEndpoints.ReplaceKeyAsync(db, "a");
        await GhostPractice.SetEnabledAsync(db, true, default);
        var req = Remember();
        await Sync(req);
        var context = await Sync(req);
        Assert.Single(context.Memories);
        var first = context.Tracks.First();
        Assert.Equal(("Guitar", "Alternate picking", "Slow down", 12, 16, (int?)15),
            (first.Habit, first.Goal, first.NextStep, first.MinutesToday, first.WeekMinutes, first.SuggestedMinutes));
        Assert.Equal("Singing", context.Tracks.Last().Habit);
        var response = JsonSerializer.Serialize(context, JsonSerializerOptions.Web);
        Assert.DoesNotContain("Private", response);
        Assert.DoesNotContain("habitId", response);
        Assert.DoesNotContain("Organising", response);
        Assert.Empty(db.PractiseSessions);
        Assert.Equal(18, db.HabitLogs.Sum(l => l.Minutes));
        var tomorrow = await GhostPractice.ReadAsync(db, Day.AddDays(1), default);
        Assert.Empty(tomorrow.Hub!.Plan);
        Assert.Empty(tomorrow.Hub.Focus);
        Assert.Equal("Fretboard", tomorrow.Hub.Goals);
        Assert.Null(tomorrow.Tracks[0].SuggestedMinutes);
    }

    [Fact]
    public async Task Refuse_malformed_stale_or_secret_bearing_data_and_ignore_retried_commands()
    {
        await PractiseHubEndpoints.ReplaceKeyAsync(db, "a");
        await GhostPractice.SetEnabledAsync(db, true, default);
        await Assert.ThrowsAsync<GhostPracticeException>(() => Sync(new(2)));
        await Assert.ThrowsAsync<GhostPracticeException>(() => Sync(new(1, Hub with { Day = Day.AddDays(-1) })));
        await Assert.ThrowsAsync<GhostPracticeException>(() => Sync(new(1, Hub with { Focus = "password=example" })));
        await Assert.ThrowsAsync<GhostPracticeException>(() => Sync(new(1, Hub with { Plan = [new("Invalid", -1, "", false)] })));
        var request = Remember();
        await Sync(request);
        await Sync(new(1, Command: new(Guid.NewGuid(), "forget", "Keep it quiet")));
        Assert.Empty((await Sync(request)).Memories);
        await Assert.ThrowsAsync<GhostPracticeException>(() =>
            Sync(request with { Command = request.Command! with { Text = "Clash" } }));
    }
}
