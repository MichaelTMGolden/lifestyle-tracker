using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.WorkBrief;

internal static class WorkQuestionCompletion
{
    // Keep the existing key namespace so previous manual question completions are honored.
    private const string Prefix = "work-question.done.v1.";

    // A refresh may run for up to ten minutes. Keep freshly dismissed questions in the
    // underlying snapshot during that window so Undo can expose the current, rechecked state.
    internal static async Task<HashSet<string>> DoneAsync(AppDbContext db, CancellationToken ct, DateTimeOffset? pruneAt = null)
    {
        var records = await db.AppSecrets.AsNoTracking().Where(s => s.Key.StartsWith(Prefix)).ToListAsync(ct);
        return records.Where(r => !pruneAt.HasValue || ReadTime(r.Value, 1) <= pruneAt.Value.AddMinutes(-10))
            .Select(r => r.Key[Prefix.Length..]).ToHashSet(StringComparer.Ordinal);
    }

    // Legacy values contain just the provider. New values also contain a dismissal time
    // and, only for a pre-upgrade Waiting row, the source cutoff of the displayed snapshot.
    private static DateTimeOffset ReadTime(string value, int position)
    {
        var part = value.Split('|').ElementAtOrDefault(position);
        return long.TryParse(part, out var millis) && millis is >= 0 and < 253402300800000
            ? DateTimeOffset.FromUnixTimeMilliseconds(millis) : DateTimeOffset.MinValue;
    }

    internal static Task LockAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.IsNpgsql() ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520914)", ct)
            : Task.CompletedTask;

    internal static bool ValidKey(string key) => key.Length == 27 && key.StartsWith("wb_", StringComparison.Ordinal) &&
        key.Skip(3).All(char.IsAsciiHexDigitLower);

    internal static Task<IResult> MarkDoneAsync(string key, AppDbContext db, CancellationToken ct) =>
        SaveAsync(key, db, questionsOnly: true, ct);

    internal static Task<IResult> MarkItemDoneAsync(string key, AppDbContext db, CancellationToken ct) =>
        SaveAsync(key, db, questionsOnly: false, ct);

    internal static Task<bool> IsDoneAsync(string key, AppDbContext db, CancellationToken ct) =>
        db.AppSecrets.AnyAsync(s => s.Key == Prefix + key, ct);

    internal static Task<IResult> HandleOweAsync(string key, AppDbContext db, CancellationToken ct) =>
        SaveAsync(key, db, questionsOnly: false, ct, fromOwe: true);

    private static async Task<IResult> SaveAsync(string key, AppDbContext db, bool questionsOnly, CancellationToken ct,
        bool fromOwe = false)
    {
        if (!ValidKey(key)) return Results.BadRequest(new { error = "Choose an item from the brief." });

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        // A short lock serializes repeat clicks and disconnect cleanup without waiting
        // for the background inbox scan. A refreshing snapshot cannot overwrite this marker.
        await LockAsync(db, ct);
        if (await db.AppSecrets.AnyAsync(s => s.Key == Prefix + key, ct))
            return Results.NoContent();
        var saved = await DailyBriefRefresh.ReadSnapshotAsync(db, ct);
        if (saved == null) return Missing();
        var visible = await AgentBriefOverlay.ReadAsync(saved.Brief, db, ct);
        if (visible == null) return Missing();
        var item = visible.First?.Key == key ? visible.First : visible.Owe.FirstOrDefault(i => i.Key == key);
        var waiting = item == null && !questionsOnly && !fromOwe ? visible.Waiting.FirstOrDefault(i => i.Key == key) : null;
        item ??= waiting;
        if (item == null || item.AgentLog != null || questionsOnly && !item.IsTrackedQuestion) return Missing();
        var markers = item.Sources.Select(s => SourceProvider(s.Url)).OfType<string>().Distinct().Order().ToArray();
        if (markers.Length == 0) return Missing();
        var now = DateTimeOffset.UtcNow;
        var value = string.Join(',', markers) + "|" + now.ToUnixTimeMilliseconds();
        if (waiting is { WaitingMessage: null })
            value += "|" + (saved.Brief.WorkRefreshedAt ?? saved.Brief.RefreshedAt ?? now).ToUnixTimeMilliseconds();
        db.AppSecrets.Add(new AppSecret { Key = Prefix + key, Value = value });
        if (waiting == null)
            await WorkOweItems.RememberHandledAsync(item, saved.Brief, db, ct);
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static IResult Missing() => Results.NotFound(new { error = "That item is no longer open in the saved brief." });

    internal static string? SourceProvider(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) return null;
        if (uri.Host == "mail.google.com") return "gmail";
        if (uri.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase)) return "slack";
        if (uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase)) return "jira";
        return uri.Host == "github.com" ? "github" : null;
    }

    internal static async Task<IResult> UndoAsync(string key, AppDbContext db, CancellationToken ct)
    {
        if (!ValidKey(key)) return Results.BadRequest(new { error = "Choose an item from the brief." });
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(db, ct);
        var marker = await db.AppSecrets.FindAsync([Prefix + key], ct);
        if (marker != null)
        {
            db.AppSecrets.Remove(marker);
            await db.SaveChangesAsync(ct);
        }
        if (tx != null) await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static async Task ClearAsync(AppDbContext db, string source, CancellationToken ct)
    {
        if (source is not ("gmail" or "slack")) return;
        await LockAsync(db, ct);
        var markers = await db.AppSecrets.Where(s => s.Key.StartsWith(Prefix)).ToListAsync(ct);
        db.RemoveRange(markers.Where(s => s.Value.Split('|')[0].Split(',').Contains(source)));
    }

    internal static async Task<WorkBriefResult?> FilterAsync(WorkBriefResult? brief, AppDbContext db, CancellationToken ct)
    {
        if (brief == null) return null;
        var actions = brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First).ToList();
        if (actions.Count == 0 && brief.Waiting.Count == 0) return brief;
        var keys = actions.Concat(brief.Waiting).Select(i => i.Key)
            .Concat(brief.Waiting.Select(i => i.WaitingMessage?.PreviousKey).OfType<string>())
            .Distinct().Select(k => Prefix + k).ToArray();
        var done = (await db.AppSecrets.AsNoTracking().Where(s => keys.Contains(s.Key)).ToListAsync(ct))
            .ToDictionary(s => s.Key[Prefix.Length..], s => s.Value, StringComparer.Ordinal);
        if (done.Count == 0) return brief;
        var open = actions.Where(i => !done.ContainsKey(i.Key)).ToList();
        var waiting = brief.Waiting.Where(i => !done.ContainsKey(i.Key) &&
            !(i.WaitingMessage is { } message && done.TryGetValue(message.PreviousKey, out var legacy) &&
              message.At <= ReadTime(legacy, 2))).ToList();
        return brief with { First = open.FirstOrDefault(), Owe = open.Skip(1).ToList(), Waiting = waiting };
    }

}
