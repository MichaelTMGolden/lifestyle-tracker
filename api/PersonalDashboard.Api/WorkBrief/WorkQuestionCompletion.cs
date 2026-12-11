using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.WorkBrief;

internal static class WorkQuestionCompletion
{
    // The key contains a one-way digest of the source message. The value identifies only the
    // provider, so its completion markers can be removed when that work account disconnects.
    private const string Prefix = "work-question.done.v1.";

    internal static async Task<HashSet<string>> DoneAsync(AppDbContext db, CancellationToken ct) =>
        (await db.AppSecrets.AsNoTracking().Where(s => s.Key.StartsWith(Prefix))
            .Select(s => s.Key.Substring(Prefix.Length)).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    private static Task LockAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.IsNpgsql() ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520914)", ct)
            : Task.CompletedTask;

    internal static async Task<IResult> MarkDoneAsync(string key, AppDbContext db, CancellationToken ct)
    {
        if (key.Length != 27 || !key.StartsWith("wb_", StringComparison.Ordinal) ||
            !key.Skip(3).All(char.IsAsciiHexDigitLower))
            return Results.BadRequest(new { error = "Choose a question from the brief." });

        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        // A short lock serializes repeat clicks and disconnect cleanup without waiting
        // for the background inbox scan. A refreshing snapshot cannot overwrite this marker.
        await LockAsync(db, ct);
        if (await db.AppSecrets.AnyAsync(s => s.Key == Prefix + key, ct))
            return Results.NoContent();
        var saved = await DailyBriefRefresh.ReadSnapshotAsync(db, ct);
        var item = saved?.Brief.First?.Key == key ? saved.Brief.First : saved?.Brief.Owe.FirstOrDefault(i => i.Key == key);
        if (item?.IsTrackedQuestion != true ||
            !Uri.TryCreate(item.Sources.FirstOrDefault()?.Url, UriKind.Absolute, out var source))
            return Results.NotFound(new { error = "That question is no longer in the saved brief." });
        var provider = source.Host == "mail.google.com" ? "gmail" :
            source.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase) ? "slack" : null;
        if (provider == null) return Results.BadRequest(new { error = "Choose a Slack or Gmail question." });
        db.AppSecrets.Add(new AppSecret { Key = Prefix + key, Value = provider });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static async Task ClearAsync(AppDbContext db, string source, CancellationToken ct)
    {
        if (source is not ("gmail" or "slack")) return;
        await LockAsync(db, ct);
        var markers = await db.AppSecrets.Where(s => s.Key.StartsWith(Prefix) && s.Value == source).ToListAsync(ct);
        db.RemoveRange(markers);
    }

    internal static async Task<WorkBriefResult?> FilterAsync(WorkBriefResult? brief, AppDbContext db, CancellationToken ct)
    {
        if (brief == null) return null;
        var actions = brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First).ToList();
        if (actions.Count == 0) return brief;
        var keys = actions.Select(i => Prefix + i.Key).ToArray();
        var done = (await db.AppSecrets.AsNoTracking().Where(s => keys.Contains(s.Key))
            .Select(s => s.Key.Substring(Prefix.Length)).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        if (done.Count == 0) return brief;
        var open = actions.Where(i => !done.Contains(i.Key)).ToList();
        return brief with { First = open.FirstOrDefault(), Owe = open.Skip(1).ToList() };
    }

}
