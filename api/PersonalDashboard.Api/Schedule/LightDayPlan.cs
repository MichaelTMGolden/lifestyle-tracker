using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.Schedule;

public sealed class LightDay
{
    [Key] public DateOnly Date { get; set; }
    [MaxLength(8)] public required string Mode { get; set; }
}

public static class LightDayPlan
{
    public static Task<string?> ReadModeAsync(AppDbContext db, DateOnly day, CancellationToken ct) =>
        db.LightDays.AsNoTracking().Where(d => d.Date == day).Select(d => d.Mode).SingleOrDefaultAsync(ct);
}
