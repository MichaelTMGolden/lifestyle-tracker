using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Schedule;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class RoutineBlockTests
{
    static AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    static readonly DateOnly Today = new(2026, 12, 21);
    const string Weekly = "## Monday\n| 18:00 | 30 min | Guitar | Warm up | Song |\n## Tuesday\n| 08:00 | 45 min | Reading | | |";
    static readonly RoutineSlot Before = new("Monday", 1080, 30, "Guitar", false);

    [Fact]
    public async Task Edit_keeps_ids_notes_and_restores_the_changed_default()
    {
        await using var db = Db();
        var rows = ScheduleParser.Parse(Weekly);
        db.ScheduleBlocks.AddRange(rows);
        db.AppSecrets.Add(new AppSecret { Key = "schedule.default", Value = Weekly });
        await db.SaveChangesAsync();
        var originalId = rows[0].Id;
        db.ScheduleOverrides.Add(new ScheduleOverride { ScheduleBlockId = originalId, WeekStart = Today, Details = "This week" });
        await db.SaveChangesAsync();

        var after = Before with { Day = "Wednesday", GhostProtected = true, DurationMinutes = 45 };
        var result = await ApiEndpoints.SaveRoutineBlockAsync(db, Today, originalId, new(after, Before, null));
        Assert.Equal(200, ((IStatusCodeHttpResult)result).StatusCode);
        db.ChangeTracker.Clear();
        var changed = await db.ScheduleBlocks.SingleAsync(b => b.Id == originalId);
        Assert.Equal(DayOfWeek.Wednesday, changed.Day);
        Assert.Equal("Warm up", changed.Notes);
        Assert.Equal("Song", changed.Details);
        Assert.Contains(changed, await GhostProtection.ResolveAsync(db, [changed]));
        Assert.Equal(originalId, (await db.ScheduleOverrides.SingleAsync()).ScheduleBlockId);
        Assert.Equal(2, await db.ScheduleBlocks.CountAsync());
        var saved = ScheduleParser.Parse((await db.AppSecrets.SingleAsync(x => x.Key == "schedule.default")).Value);
        Assert.Equal(2, saved.Count);
        Assert.Equal(45, saved.Single(b => b.Day == DayOfWeek.Wednesday).DurationMinutes);
        Assert.Equal("Reading", saved.Single(b => b.Day == DayOfWeek.Tuesday).Activity);

        var stale = await ApiEndpoints.SaveRoutineBlockAsync(db, Today, originalId, new(Before, Before, null));
        Assert.Equal(409, ((IStatusCodeHttpResult)stale).StatusCode);
        Assert.Equal(DayOfWeek.Wednesday, (await db.ScheduleBlocks.SingleAsync(b => b.Id == originalId)).Day);
    }

    [Fact]
    public async Task Temporary_add_cannot_duplicate_or_change_saved_default()
    {
        await using var db = Db();
        const string until = "2026-12-29";
        db.AppSecrets.Add(new AppSecret { Key = "schedule.default", Value = Weekly });
        db.AppSecrets.Add(new AppSecret { Key = "schedule.revertOn", Value = until });
        await db.SaveChangesAsync();
        async Task<int?> Save(RoutineSlot slot, string? revert = until) =>
            ((IStatusCodeHttpResult)await ApiEndpoints.SaveRoutineBlockAsync(db, Today, null, new(slot, null, revert))).StatusCode;
        Assert.Equal(409, await Save(Before, null));
        Assert.Equal(400, await Save(Before with { StartMinutes = -1 }));
        Assert.Equal(200, await Save(Before));
        Assert.Equal(409, await Save(Before));
        Assert.Equal(1, await db.ScheduleBlocks.CountAsync());
        Assert.Equal(Weekly, (await db.AppSecrets.SingleAsync(x => x.Key == "schedule.default")).Value);
    }
}
