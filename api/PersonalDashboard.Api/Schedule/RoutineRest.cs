using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Schedule;

public static class RoutineRest
{
    public const string Label = "Recovery time";
    public static DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    public static bool IsFlexible(ScheduleBlock block) => !block.Protected &&
        block.Category is ScheduleCategory.Training or ScheduleCategory.Music;

    public static async Task<List<ScheduleBlock>> BlocksForDayAsync(AppDbContext db, DateOnly day)
    {
        var blocks = await db.ScheduleBlocks.AsNoTracking().Where(b => b.Day == day.DayOfWeek)
            .OrderBy(b => b.StartMinutes).ToListAsync();
        var week = WeekOf(day);
        var resting = (await db.ScheduleOverrides.AsNoTracking()
            .Where(o => o.WeekStart == week && o.RestInstead).Select(o => o.ScheduleBlockId).ToListAsync()).ToHashSet();
        foreach (var block in blocks.Where(b => resting.Contains(b.Id) && IsFlexible(b)))
        {
            block.Notes = $"Usually {block.Activity}";
            block.Details = null;
            block.Activity = Label;
            block.Category = ScheduleCategory.Personal;
        }
        return blocks;
    }
}

// Schedule imports recreate the database IDs. Match an owner's choice to a recurring
// occurrence without keeping raw activity names or changing the light-day rules.
internal static class GhostProtection
{
    internal static string Key(ScheduleBlock block)
    {
        var identity = FormattableString.Invariant($"{(int)block.Day}/{block.StartMinutes}/{block.Activity.Trim().ToUpperInvariant()}");
        return "schedule.ghost." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    internal static async Task<HashSet<ScheduleBlock>> ResolveAsync(AppDbContext db, List<ScheduleBlock> blocks,
        CancellationToken ct = default)
    {
        if (blocks.Count == 0) return [];
        var keys = blocks.Select(Key).Distinct().ToArray();
        var preferences = await db.AppSecrets.AsNoTracking().Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return blocks.Where(b => b.Activity == RoutineRest.Label ||
            (preferences.TryGetValue(Key(b), out var value) ? value == "1"
                : b.Protected && !ScheduleParser.IsProtected(b.Activity, b.Notes))).ToHashSet();
    }
}
