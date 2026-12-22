using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Schedule;

namespace PersonalDashboard.Api.Endpoints;

internal record RoutineSlot(string Day, int StartMinutes, int? DurationMinutes, string Activity, bool GhostProtected);
internal record RoutineChange(RoutineSlot? Slot, RoutineSlot? Expected, string? RevertOn);

public static partial class ApiEndpoints
{
    // A one-row edit must never perform a timetable import. That would replace IDs and cascade into overrides.
    internal static async Task<IResult> SaveRoutineBlockAsync(AppDbContext db, DateOnly today, int? id, RoutineChange input)
    {
        var slot = input.Slot;
        var name = slot?.Activity?.Trim();
        if (slot is null || string.IsNullOrEmpty(name) || name.Length > 300 || name.IndexOfAny(['|', '*', '\n', '\r']) >= 0 ||
            !Enum.TryParse<DayOfWeek>(slot.Day, out var day) || day.ToString() != slot.Day || !Enum.IsDefined(day) ||
            slot.StartMinutes is < 0 or >= 1440 || slot.DurationMinutes is <= 0 or > 1440)
            return Results.BadRequest(new { error = "Choose a weekday, valid time and plain text name." });

        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        var revert = await GetSecretAsync(db, "schedule.revertOn");
        if (input.RevertOn != revert || await DueDefaultScheduleAsync(db, today) != null)
            return Results.Conflict(new { error = "The active routine has changed. Reopen the week." });

        ScheduleBlock? previous = null;
        if (id.HasValue)
        {
            previous = await db.ScheduleBlocks.SingleOrDefaultAsync(b => b.Id == id);
            if (previous is null) return Results.NotFound();
            var week = WeekStartOf(today);
            if (previous.Activity == RoutineRest.Label || RoutineRest.IsFlexible(previous)
                && await db.ScheduleOverrides.AnyAsync(o => o.ScheduleBlockId == id && o.WeekStart == week && o.RestInstead))
                return Results.Conflict(new { error = "Restore the original block before editing recovery time." });
            var ghost = (await GhostProtection.ResolveAsync(db, [previous])).Contains(previous);
            if (input.Expected != new RoutineSlot(previous.Day.ToString(), previous.StartMinutes, previous.DurationMinutes, previous.Activity, ghost))
                return Results.Conflict(new { error = "This block changed. Reopen it before saving." });
        }
        if (name == RoutineRest.Label)
            return Results.BadRequest(new { error = "Choose another name. Recovery time is reserved for rest days." });

        var slotKey = GhostProtection.Key(new ScheduleBlock { Day = day, StartMinutes = slot.StartMinutes, Activity = name });
        var others = await db.ScheduleBlocks.AsNoTracking().Where(b => b.Day == day && b.StartMinutes == slot.StartMinutes && b.Id != id).ToListAsync();
        if (others.Any(b => GhostProtection.Key(b) == slotKey))
            return Results.Conflict(new { error = "That block already exists at this time." });

        // Use the importer's own classification. Keep original notes, guidance and the natural end of open blocks.
        var time = FormattableString.Invariant($"{slot.StartMinutes / 60:D2}:{slot.StartMinutes % 60:D2}");
        var duration = slot.DurationMinutes is int minutes ? $"{minutes} min" : "—";
        var line = $"| {time} | {duration} | {name} | {previous?.Notes} | {previous?.Details} |";
        var markdown = $"## {day}\n{line}";
        var parsed = ScheduleParser.Parse(markdown).SingleOrDefault();
        if (parsed is null || parsed.Activity != name || parsed.Notes != previous?.Notes || parsed.Details != previous?.Details)
            return Results.Conflict(new { error = "This block has custom formatting. Keep the existing timetable or update it via Upload." });

        // Temporary edits must expire with the temporary schedule. Update only the affected line in an uploaded default.
        if (revert is null && await GetSecretAsync(db, "schedule.default") is { } original)
        {
            var next = ReplaceRoutineLine(original, previous, markdown);
            if (next is null) return Results.Conflict(new { error = "The saved template changed. Refresh the week before editing." });
            await SetSecretAsync(db, "schedule.default", next);
        }
        var block = previous ?? parsed;
        if (previous is null) db.ScheduleBlocks.Add(block);
        if (block.Activity != name)
        {
            block.Activity = name;
            block.Category = parsed.Category;
            block.Protected = parsed.Protected;
        }
        block.Day = day;
        block.StartMinutes = slot.StartMinutes;
        block.DurationMinutes = slot.DurationMinutes;
        await SetSecretAsync(db, slotKey, slot.GhostProtected ? "1" : "0");
        if (tx != null) await tx.CommitAsync();
        return Results.Ok(new { block.Id });
    }

    private static string? ReplaceRoutineLine(string original, ScheduleBlock? old, string markdown)
    {
        if (old is null) return original + "\n" + markdown + "\n";
        var lines = original.Split('\n');
        var inDay = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith("## ")) inDay = string.Equals(line[3..].Trim(), old.Day.ToString(), StringComparison.OrdinalIgnoreCase);
            if (!inDay || !line.StartsWith('|')) continue;
            var candidate = ScheduleParser.Parse($"## {old.Day}\n{line}").SingleOrDefault();
            if (candidate == null || candidate.StartMinutes != old.StartMinutes || candidate.Activity != old.Activity ||
                candidate.DurationMinutes != old.DurationMinutes || candidate.Notes != old.Notes || candidate.Details != old.Details) continue;
            lines[i] = "";
            return string.Join('\n', lines) + "\n" + markdown + "\n";
        }
        return null;
    }
}
