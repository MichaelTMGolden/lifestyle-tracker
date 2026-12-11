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
