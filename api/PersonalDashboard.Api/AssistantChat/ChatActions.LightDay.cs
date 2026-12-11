using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Schedule;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatActions
{
    const int MaxLightDays = 31, MaxLightChoices = 40;
    sealed record ModeStamp(DateOnly Date, string Mode);
    sealed record LightWindow(string Mode, DateOnly Start, DateOnly End, DateOnly ResumeOn, ModeStamp[] Prior);

    IQueryable<TodoItem> FlexibleTasks(DateOnly start, DateOnly end) => db.TodoItems.Where(t =>
        t.PlannedFor >= start && t.PlannedFor <= end && t.CompletedAt == null && !t.IsPriority &&
        t.Priority >= 2 && t.DueAt == null);

    // Bind titles to the confirmed preview while keeping signed tokens small even for a long trip.
    static string TitleDigest(string title) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title)));
    static BlockChoice BlockStamp(BlockChoice b) => b with { Activity = TitleDigest(b.Activity) };
    static string LightModeLabel(string mode) => mode switch { "sick" => "Sick", "travel" => "Travel", _ => "Light" };

    async Task<DateOnly> NextOrdinaryDayAsync(DateOnly end, CancellationToken ct)
    {
        var next = end.AddDays(1);
        var laterDays = db.LightDays.AsNoTracking().Where(d => d.Date > end).OrderBy(d => d.Date).Select(d => d.Date);
        await foreach (var date in laterDays.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (date != next) break;
            if (next == DateOnly.MaxValue) throw new ChatException("Choose an earlier date to defer tasks to.", 422);
            next = next.AddDays(1);
        }
        return next;
    }

    public async Task<ChatActionPreview> ProposeLightDayAsync(string mode, DateOnly start, DateOnly end,
        ClientClock clock, CancellationToken ct, Guid? requestId = null)
    {
        if (mode is not ("sick" or "travel" or "light") || start < clock.Today || end < start ||
            end.DayNumber - start.DayNumber >= MaxLightDays || end >= DateOnly.MaxValue.AddDays(-1))
            throw new ChatException("Choose a light day or a range of up to 31 days, starting today or later.", 422);
        var dateText = start == end ? $"{start:ddd d MMM}" : $"{start:ddd d MMM} – {end:ddd d MMM}";
        var tasks = await FlexibleTasks(start, end).AsNoTracking().OrderBy(t => t.PlannedFor).ThenByDescending(t => t.Priority)
            .ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new TaskChoice(t.Id, t.Title, t.PlannedFor)).Take(MaxLightChoices + 1).ToListAsync(ct);
        var blocks = await FlexibleBlocksAsync(start, end, clock, ct);
        bool limited = tasks.Count > MaxLightChoices || blocks.Count > MaxLightChoices;
        var shownTasks = tasks.Take(MaxLightChoices).ToList();
        var shownBlocks = blocks.Take(MaxLightChoices).ToList();
        var after = shownTasks.Count == 0 ? end.AddDays(1) : await NextOrdinaryDayAsync(end, ct);
        var details = shownTasks.Select(t => $"Move {t.Title} · {t.Day:ddd d MMM} → {after:ddd d MMM}")
            .Concat(shownBlocks.Select(b => $"{b.Day:ddd d MMM}, {b.Start / 60:00}:{b.Start % 60:00} · Replace {b.Activity} with recovery time")).ToList();
        if (limited) details.Add("Only the items listed here will move. Ask again for the remaining items.");
        if (details.Count == 0) details.Add("There are no flexible tasks or practice blocks to move. Save lighter recommendations for these dates.");
        var prior = await db.LightDays.AsNoTracking().Where(d => d.Date >= start && d.Date <= end).OrderBy(d => d.Date)
            .Select(d => new ModeStamp(d.Date, d.Mode)).ToArrayAsync(ct);
        var proposal = new Proposal(requestId ?? Guid.NewGuid(), Lighten, clock.Today, clock.UtcNow,
            Tasks: shownTasks.Select(t => t with { Title = TitleDigest(t.Title) }).ToArray(),
            Blocks: shownBlocks.Select(BlockStamp).ToArray(), LightWindow: new(mode, start, end, after, prior));
        return Preview(proposal, $"{LightModeLabel(mode)} {(start == end ? "day" : "days")} · {dateText}", details.ToArray(), "Apply lighter plan");
    }

    async Task<List<BlockChoice>> FlexibleBlocksAsync(DateOnly start, DateOnly end, ClientClock clock, CancellationToken ct)
    {
        // Temporary imports can revert mid-trip. Future occurrences of the not-yet-restored template
        // have no stable block IDs. Leave those days' blocks alone (tasks and day mode still apply).
        var revertText = await db.AppSecrets.AsNoTracking().Where(s => s.Key == "schedule.revertOn").Select(s => s.Value).SingleOrDefaultAsync(ct);
        if (DateOnly.TryParse(revertText, out var revert) && revert <= end)
        {
            if (revert <= start) return [];
            end = revert.AddDays(-1);
        }
        var blocks = await db.ScheduleBlocks.AsNoTracking().OrderBy(b => b.StartMinutes).ThenBy(b => b.Id).ToListAsync(ct);
        var weekStart = RoutineRest.WeekOf(start);
        var weekEnd = RoutineRest.WeekOf(end);
        var excluded = (await db.ScheduleOverrides.AsNoTracking().Where(o => o.WeekStart >= weekStart && o.WeekStart <= weekEnd && (o.RestInstead || o.Details != null))
            .Select(o => new { o.ScheduleBlockId, o.WeekStart }).ToListAsync(ct)).Select(o => (o.ScheduleBlockId, o.WeekStart)).ToHashSet();
        var from = clock.ScheduleInstant(start, 0);
        var to = clock.ScheduleInstant(end, 1440, end: true);
        var events = await db.CalendarEvents.AsNoTracking().Where(e => !e.AllDay && e.StartsAt < to && e.EndsAt > from)
            .Select(e => new { e.StartsAt, e.EndsAt }).ToListAsync(ct);
        var choices = new List<BlockChoice>();
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            var week = RoutineRest.WeekOf(day);
            var dayBlocks = blocks.Where(b => b.Day == day.DayOfWeek).ToList();
            foreach (var b in dayBlocks.Where(b => RoutineRest.IsFlexible(b) && !excluded.Contains((b.Id, week)) &&
                (day != clock.Today || b.StartMinutes > clock.NowMinutes)))
            {
                var finish = b.DurationMinutes is int duration ? b.StartMinutes + duration
                    : dayBlocks.FirstOrDefault(next => next.StartMinutes > b.StartMinutes)?.StartMinutes ?? 1440;
                var blockStart = clock.ScheduleInstant(day, b.StartMinutes);
                var blockEnd = clock.ScheduleInstant(day, finish, end: true);
                if (!events.Any(e => e.StartsAt < blockEnd && e.EndsAt > blockStart))
                    choices.Add(new(b.Id, b.Activity, b.StartMinutes, b.DurationMinutes, day));
            }
        }
        return choices;
    }

    async Task ApplyLighterDayAsync(Proposal p, ClientClock clock, CancellationToken ct)
    {
        var window = p.LightWindow;
        var start = window?.Start ?? p.Day;
        var end = window?.End ?? p.Day;
        var taskIds = p.Tasks!.Select(t => t.Id).ToArray();
        var blockIds = p.Blocks!.Select(b => b.Id).Distinct().ToArray();
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM "TodoItems" WHERE "Id" = ANY({taskIds}) FOR UPDATE""", ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM "ScheduleBlocks" WHERE "Id" = ANY({blockIds}) FOR UPDATE""", ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM "ScheduleOverrides" WHERE "ScheduleBlockId" = ANY({blockIds}) FOR UPDATE""", ct);
        }
        var eligible = await FlexibleTasks(start, end).Where(t => taskIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var blocks = await FlexibleBlocksAsync(start, end, clock, ct);
        // Pre-deployment previews have plain titles, one date and no persisted mode.
        var blockSet = blocks.Select(b => window == null ? b with { Day = null } : BlockStamp(b)).ToHashSet();
        var modes = await db.LightDays.Where(d => d.Date >= start && d.Date <= end).OrderBy(d => d.Date).ToListAsync(ct);
        var after = window != null && taskIds.Length > 0 ? await NextOrdinaryDayAsync(end, ct) : end.AddDays(1);
        if (!p.Tasks!.All(t => eligible.TryGetValue(t.Id, out var live) && live.PlannedFor == (t.Day ?? p.Day) &&
                (window == null ? live.Title : TitleDigest(live.Title)) == t.Title) || !p.Blocks!.All(blockSet.Contains) ||
            window != null && (after != window.ResumeOn || !modes.Select(d => new ModeStamp(d.Date, d.Mode)).SequenceEqual(window.Prior)))
            throw new ChatException("Your plan changed since this preview. Ask for an updated lighter plan.", 409);
        foreach (var task in eligible.Values) task.PlannedFor = after;
        var firstWeek = RoutineRest.WeekOf(start);
        var lastWeek = RoutineRest.WeekOf(end);
        var overrides = (await db.ScheduleOverrides.Where(o => o.WeekStart >= firstWeek && o.WeekStart <= lastWeek &&
            blockIds.Contains(o.ScheduleBlockId)).ToListAsync(ct)).ToDictionary(o => (o.ScheduleBlockId, o.WeekStart));
        foreach (var block in p.Blocks!)
        {
            var week = RoutineRest.WeekOf(block.Day ?? p.Day);
            if (overrides.TryGetValue((block.Id, week), out var existing)) existing.RestInstead = true;
            else db.ScheduleOverrides.Add(new ScheduleOverride { ScheduleBlockId = block.Id, WeekStart = week, RestInstead = true });
        }
        if (window == null) return;
        var byDate = modes.ToDictionary(d => d.Date);
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            if (byDate.TryGetValue(day, out var current)) current.Mode = window.Mode;
            else db.LightDays.Add(new LightDay { Date = day, Mode = window.Mode });
        }
    }
}
