using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatHabitBalanceTests
{
    private static readonly DateOnly Friday = new(2026, 12, 11);
    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static async Task<JsonElement> Read(AppDbContext db) =>
        JsonSerializer.SerializeToElement(await ChatHabitBalance.ReadAsync(db, Friday, default), JsonSerializerOptions.Web);

    [Fact]
    public async Task Current_focus_matches_the_next_open_step_and_only_saved_activity_through_today()
    {
        await using var db = Database();
        var singing = new Habit { Name = "Singing", TracksTime = true };
        var retired = new Habit { Name = "Retired", Archived = true };
        db.Habits.AddRange(singing, retired);
        db.HabitLogs.AddRange(
            new() { Habit = singing, Date = Friday.AddDays(-35), Completed = true, Minutes = 10 },
            new() { Habit = singing, Date = Friday.AddDays(-8), Completed = true, Minutes = 30 },
            new() { Habit = singing, Date = Friday.AddDays(-6), Completed = true, Minutes = 15 },
            new() { Habit = singing, Date = Friday.AddDays(-1), Completed = false, Minutes = 0 },
            new() { Habit = singing, Date = Friday.AddDays(1), Completed = true, Minutes = 200 });
        db.SkillGoals.AddRange(
            new() { Habit = singing, Title = "Sing the verse in tune", Placement = "focus",
                Steps = [new() { Title = "Find the key", DoneOn = Friday, Position = 0 },
                    new() { Title = "Record chorus", Position = 2 }, new() { Title = "Rehearse verse", Position = 1 }] },
            new() { Habit = singing, Title = "Other goal", Placement = "backlog" },
            new() { Habit = retired, Title = "Retired goal", Placement = "focus" });
        db.HabitTimers.Add(new() { Habit = singing, StartedAt = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero) });
        await db.SaveChangesAsync();

        var result = await Read(db);
        var row = Assert.Single(result.GetProperty("habits").EnumerateArray());
        Assert.Equal("Singing", row.GetProperty("habit").GetString());
        Assert.Equal("2026-12-05", row.GetProperty("lastLoggedOn").GetString());
        Assert.Equal(0, row.GetProperty("minutesToday").GetInt32());
        Assert.Equal(15, row.GetProperty("minutesLast7").GetInt32());
        Assert.Equal(30, row.GetProperty("minutesPrevious7").GetInt32());
        var focus = row.GetProperty("focusedGoal");
        Assert.Equal("Sing the verse in tune", focus.GetProperty("title").GetString());
        Assert.Equal("Rehearse verse", focus.GetProperty("nextStep").GetString());
        Assert.Equal(1, focus.GetProperty("stepsCompletedToday").GetInt32());
    }

    [Fact]
    public async Task Independent_hub_practice_remains_visible_and_credited_sessions_do_not_double_count()
    {
        await using var db = Database();
        var chords = new Habit { Name = "Chord changes", TracksTime = true };
        var voice = new Habit { Name = "My vocal habit", TracksTime = true };
        db.AddRange(chords, voice);
        await db.SaveChangesAsync();
        db.HabitLogs.Add(new() { Habit = chords, Date = Friday, Minutes = 12, Completed = true });
        PractiseSession Session(string id, string instrument, DateOnly day, int? creditedHabit = null) =>
            new() { ExternalId = id, Instrument = instrument, RecordedOn = day, HabitId = creditedHabit,
                Area = "exercise", Activity = "test", MetricsJson = "private scores", DurationMinutes = 12 };
        db.PractiseSessions.AddRange(Session("one", "guitar", Friday, chords.Id),
            Session("two", "voice", Friday), Session("three", "voice", Friday), Session("four", "voice", Friday.AddDays(-1)),
            Session("future", "voice", Friday.AddDays(1)), Session("old", "voice", Friday.AddDays(-20)));
        await db.SaveChangesAsync();

        var result = await Read(db);
        var rows = result.GetProperty("habits").EnumerateArray().ToDictionary(row => row.GetProperty("habit").GetString()!);
        Assert.Equal(0, rows[voice.Name].GetProperty("minutesToday").GetInt32());
        Assert.Equal(12, rows[chords.Name].GetProperty("minutesToday").GetInt32());
        var instruments = result.GetProperty("practiseHubInstrumentsLast14Days").EnumerateArray()
            .ToDictionary(r => r.GetProperty("instrument").GetString()!);
        Assert.Equal(2, instruments["voice"].GetProperty("sessionsToday").GetInt32());
        Assert.Equal(3, instruments["voice"].GetProperty("sessionsThisWeek").GetInt32());
        Assert.Equal(2, instruments["voice"].GetProperty("daysThisWeek").GetInt32());
        Assert.Equal("2026-12-11", instruments["voice"].GetProperty("lastSessionOn").GetString());
        Assert.Equal(0, instruments["voice"].GetProperty("sessionsCreditedToHabitsToday").GetInt32());
        Assert.Empty(instruments["voice"].GetProperty("creditedHabitsInWindow").EnumerateArray());
        Assert.Equal(chords.Name, Assert.Single(instruments["guitar"].GetProperty("creditedHabitsInWindow").EnumerateArray()).GetString());
        Assert.DoesNotContain("private scores", result.GetRawText());
    }

    [Fact]
    public async Task Respects_season_changes_new_habits_and_weekly_checkoffs_without_inventing_minutes()
    {
        await using var db = Database();
        var walk = new Habit { Name = "Walk", Cadence = "weekly", TargetPerPeriod = 2 };
        var write = new Habit { Name = "Writing", TracksTime = true };
        var newHabit = new Habit { Name = "Learn violin", TracksTime = true };
        db.Habits.AddRange(walk, write, newHabit);
        await db.SaveChangesAsync();
        db.Seasons.AddRange(new() { Name = "Quiet week", StartsOn = Friday.AddDays(-15), EndsOn = Friday.AddDays(-2), HabitIds = [write.Id] },
            new() { Name = "Outdoors", StartsOn = Friday.AddDays(-1), EndsOn = Friday, HabitIds = [walk.Id, newHabit.Id] });
        db.HabitLogs.AddRange(new() { Habit = walk, Date = Friday.AddDays(-20), Completed = true },
            new() { Habit = walk, Date = Friday.AddDays(-1), Completed = true }, new() { Habit = walk, Date = Friday, Completed = true });
        await db.SaveChangesAsync();

        var result = await Read(db);
        Assert.Equal("Outdoors", result.GetProperty("season").GetProperty("name").GetString());
        Assert.Equal("2026-12-07", result.GetProperty("weekStartsOn").GetString());
        var rows = result.GetProperty("habits").EnumerateArray().ToDictionary(row => row.GetProperty("habit").GetString()!);
        var walking = rows["Walk"];
        Assert.True(walking.GetProperty("completedToday").GetBoolean());
        Assert.True(walking.GetProperty("periodTargetMet").GetBoolean());
        Assert.Equal(2, walking.GetProperty("completedDaysThisWeek").GetInt32());
        Assert.Equal(1, walking.GetProperty("past7DaysInFocusSinceFirstLog").GetInt32());
        Assert.Equal(1, walking.GetProperty("completedOnThoseDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, walking.GetProperty("minutesLast7").ValueKind);
        Assert.False(rows["Writing"].GetProperty("inSeasonToday").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows["Learn violin"].GetProperty("lastLoggedOn").ValueKind);
        Assert.Equal(0, rows["Learn violin"].GetProperty("past7DaysInFocusSinceFirstLog").GetInt32());
    }
}
