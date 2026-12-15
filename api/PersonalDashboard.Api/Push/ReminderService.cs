using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;

namespace PersonalDashboard.Api.Push;

/// <summary>
/// Once a minute: for each habit with a reminder time that has passed today
/// (in the device's local time) and isn't done yet, send one notification.
/// </summary>
public class ReminderService(IServiceScopeFactory scopes, ILogger<ReminderService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch { return; }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await RunOnceAsync(DateTime.UtcNow, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Reminder check failed."); }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    public async Task RunOnceAsync(DateTime utcNow, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // The devices' time zone: the most recently seen one (a single-user dashboard).
        var device = await db.PushSubscriptions.AsNoTracking().OrderByDescending(s => s.LastSeenAt).FirstOrDefaultAsync(ct);
        if (device is null) return;
        var localNow = ReminderPolicy.LocalNow(utcNow, device.TimeZoneId, device.TzOffsetMinutes);
        var today = DateOnly.FromDateTime(localNow);

        // Skip daily reminders on sick / travel light days.
        if (await db.LightDays.AsNoTracking().AnyAsync(d => d.Date == today, ct)) return;

        var habits = await db.Habits.Where(h => !h.Archived && h.ReminderMinutes != null).ToListAsync(ct);
        if (habits.Count == 0) return;

        // If a focused Season is active, only remind habits inside that season.
        var season = await Seasons.CurrentAsync(db, today);
        if (season is { HabitIds.Count: > 0 })
        {
            var focusIds = season.HabitIds.ToHashSet();
            if (habits.Any(h => focusIds.Contains(h.Id)))
                habits = habits.Where(h => focusIds.Contains(h.Id)).ToList();
        }
        if (habits.Count == 0) return;

        var ids = habits.Select(h => h.Id).ToList();
        // Don't nag while a timer for that habit is actively running.
        var running = (await db.HabitTimers.AsNoTracking().Where(t => ids.Contains(t.HabitId))
            .Select(t => t.HabitId).ToListAsync(ct)).ToHashSet();
        var monday = HabitCadencePolicy.WeekStart(today);
        var weekLogs = await db.HabitLogs.AsNoTracking()
            .Where(l => ids.Contains(l.HabitId) && l.Date >= monday && l.Date <= today && l.Completed)
            .Select(l => new { l.HabitId, l.Date })
            .ToListAsync(ct);
        var done = weekLogs.Where(l => l.Date == today).Select(l => l.HabitId).ToHashSet();
        var weekCounts = weekLogs.GroupBy(l => l.HabitId).ToDictionary(g => g.Key, g => g.Select(x => x.Date).Distinct().Count());
        foreach (var h in habits)
        {
            if (running.Contains(h.Id)) done.Add(h.Id);
            if (h.Cadence == "weekly" && weekCounts.GetValueOrDefault(h.Id) >= Math.Max(1, h.TargetPerPeriod))
                done.Add(h.Id);
        }

        var sender = scope.ServiceProvider.GetRequiredService<PushSender>();
        foreach (var h in habits.Where(h => ReminderPolicy.IsDue(h.ReminderMinutes, h.ReminderLastSentOn, done.Contains(h.Id), localNow)))
        {
            var sent = await sender.SendAsync(db, new PushSender.Note(h.Name, $"Not logged yet today. Tap to log {h.Name}.", "/habits", $"habit-{h.Id}"), ct);
            if (sent == 0 && !await db.PushSubscriptions.AnyAsync(ct)) return; // every device unsubscribed
            h.ReminderLastSentOn = today; // at most once a day, even if a device was briefly unreachable
            await db.SaveChangesAsync(ct);
            log.LogInformation("Reminder for {Habit} sent to {Devices} device(s).", h.Name, sent);
        }
    }
}
