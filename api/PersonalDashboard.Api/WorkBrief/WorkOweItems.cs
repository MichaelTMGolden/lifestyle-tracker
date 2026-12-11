using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.WorkBrief;

public sealed record TrackWorkPromise(string? Title, Guid? RequestId = null);
public sealed record WorkPromise(string Id, string ItemKey, string Title, string SourceTitle,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);
internal sealed record WorkOweReply(DateTimeOffset At, string Url);
internal sealed record WorkOweDetail(string Key, string Title, string Reason, string? RequestedBy, DateTimeOffset? AskedAt,
    DateTimeOffset? BriefCheckedAt, List<BriefSource> Sources, string Status, WorkOweReply? Reply,
    List<WorkPromise> Promises, string? CheckNote);

internal static class WorkOweItems
{
    private const string ItemPrefix = "work-owe.item.v1.";
    private const string RequestPrefix = "work-owe.request.v1.";
    private sealed record Saved(BriefItem Item, DateTimeOffset? CheckedAt, List<WorkPromise> Promises, DateTimeOffset UpdatedAt);

    internal static IResult Missing() => Results.NotFound(new { error = "This item is no longer available in the daily brief." });

    private static Saved Decode(string value) => JsonSerializer.Deserialize<Saved>(SecretCrypto.Decrypt(value)
        ?? throw new InvalidOperationException("The saved work item could not be read."))
        ?? throw new InvalidOperationException("The saved work item is incomplete.");

    private static Task<AppSecret?> RowAsync(string key, AppDbContext db, CancellationToken ct) =>
        db.AppSecrets.FindAsync([ItemPrefix + key], ct).AsTask();

    private static void Save(Saved saved, AppSecret? row, AppDbContext db)
    {
        var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(saved));
        if (row == null) db.AppSecrets.Add(new AppSecret { Key = ItemPrefix + saved.Item.Key, Value = value });
        else row.Value = value;
    }

    // Keep source links from the saved server record. A message reference or cited title
    // provided by a client or model cannot substitute for selecting an actual brief item.
    private static List<BriefSource> Sources(BriefItem item) => item.Sources
        .Where(s => WorkQuestionCompletion.SourceProvider(s.Url) != null).DistinctBy(s => s.Url).ToList();

    internal static async Task<WorkOweDetail?> ReadAsync(string key, AppDbContext db, CancellationToken ct,
        IHttpClientFactory? clients = null, IConfiguration? config = null)
    {
        if (!WorkQuestionCompletion.ValidKey(key)) return null;
        var storedValue = await db.AppSecrets.AsNoTracking().Where(s => s.Key == ItemPrefix + key)
            .Select(s => s.Value).SingleOrDefaultAsync(ct);
        var stored = storedValue == null ? null : Decode(storedValue);
        var brief = (await DailyBriefRefresh.ReadSnapshotAsync(db, ct))?.Brief;
        // The Today page rechecks tracker state before displaying a saved recommendation.
        // Only this item's ticket needs checking here. Its source evidence stays server-owned.
        var savedItem = brief?.First?.Key == key ? brief.First : brief?.Owe.FirstOrDefault(i => i.Key == key);
        var selected = brief == null || savedItem == null ? null : brief with { First = savedItem, Owe = [] };
        if (selected != null && clients != null && config != null)
            selected = await BriefActionStatus.RecheckAsync(selected, clients, config, ct, TimeSpan.FromSeconds(8));
        var visible = selected == null ? null : await AgentBriefOverlay.ReadAsync(selected, db, ct);
        var current = visible?.First?.Key == key ? visible.First : visible?.Owe.FirstOrDefault(i => i.Key == key);
        var handled = await WorkQuestionCompletion.IsDoneAsync(key, db, ct);
        var proof = current == null ? await WorkQuestionInbox.FindReplyAsync(key, db, ct) : null;
        var item = current ?? stored?.Item;
        if (item == null && proof != null)
            item = new(key, proof.Question, "A later Slack reply was matched to this question.",
                [new("Slack question", proof.QuestionUrl)]) { RequestedBy = proof.RequestedBy, AskedAt = proof.AskedAt };
        if (item == null || Sources(item) is not { Count: > 0 } links) return null;
        var status = proof != null ? "answered" : handled ? "handled" : current != null ? "open" : "off_brief";
        var checkedAt = current != null || proof != null ? brief?.WorkRefreshedAt : stored?.CheckedAt;
        var incomplete = status == "open" && brief?.Warnings.Any(w =>
            w.Contains("retry", StringComparison.OrdinalIgnoreCase) || w.Contains("could not", StringComparison.OrdinalIgnoreCase)
            || w.Contains("next refresh", StringComparison.OrdinalIgnoreCase) || w.Contains("unavailable", StringComparison.OrdinalIgnoreCase)) == true;
        return new(key, item.Title, item.Reason, item.RequestedBy, item.AskedAt, checkedAt, links, status,
            proof == null ? null : new(proof.RepliedAt, proof.ReplyUrl), stored?.Promises ?? [],
            incomplete ? "Some checks were incomplete at the last brief refresh." : null);
    }

    internal static async Task<IResult> HandleAsync(string key, AppDbContext db, CancellationToken ct,
        IHttpClientFactory? clients = null, IConfiguration? config = null)
    {
        var detail = await ReadAsync(key, db, ct, clients, config);
        if (detail?.Status == "handled") return Results.NoContent();
        if (detail?.Status != "open") return Missing();
        return await WorkQuestionCompletion.HandleOweAsync(key, db, ct);
    }

    // Called while the existing completion marker and its lock are in the same transaction.
    internal static async Task RememberHandledAsync(BriefItem item, WorkBriefResult brief, AppDbContext db, CancellationToken ct)
    {
        var row = await RowAsync(item.Key, db, ct);
        Save(new(item with { Sources = Sources(item) }, brief.WorkRefreshedAt,
            row == null ? [] : Decode(row.Value).Promises, DateTimeOffset.UtcNow), row, db);
    }

    internal static async Task<IResult> TrackAsync(string key, TrackWorkPromise input, AppDbContext db, CancellationToken ct,
        IHttpClientFactory? clients = null, IConfiguration? config = null)
    {
        var title = input.Title?.Trim();
        if (!WorkQuestionCompletion.ValidKey(key) || string.IsNullOrEmpty(title) || title.Length > 300 || title.Any(char.IsControl) ||
            input.RequestId == Guid.Empty)
            return Results.BadRequest(new { error = "Choose a brief item and enter a promise of 1 to 300 characters." });
        static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").ToUpperInvariant();
        var normalized = Normalize(title);
        var fingerprint = key + "." + BriefEvidence.KeyFor("work promise", normalized)[3..];
        // External status checks precede the write lock. Inside it, reread the actual saved
        // records in case disconnect, another promise, or a brief refresh raced this request.
        if (clients != null && config != null && await ReadAsync(key, db, ct, clients, config) == null)
            return Missing();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await WorkQuestionCompletion.LockAsync(db, ct);
        var receiptKey = input.RequestId is { } rid ? RequestPrefix + rid.ToString("N") : null;
        var receipt = receiptKey == null ? null : await db.AppSecrets.FindAsync([receiptKey], ct);
        if (receipt != null && !receipt.Value.StartsWith(fingerprint + "|", StringComparison.Ordinal))
            return Results.Conflict(new { error = "This request was already used for a different promise." });
        var detail = await ReadAsync(key, db, ct);
        if (detail == null) return Missing();
        var row = await RowAsync(key, db, ct);
        var existing = receipt == null ? detail.Promises.LastOrDefault(p => Normalize(p.Title) == normalized &&
            (p.CompletedAt == null || !input.RequestId.HasValue))
            : detail.Promises.Single(p => p.Id == receipt.Value[(fingerprint.Length + 1)..]);
        if (existing == null)
        {
            var now = DateTimeOffset.UtcNow;
            var id = key + "." + BriefEvidence.KeyFor("work promise instance", Guid.NewGuid().ToString("N"))[3..];
            existing = new(id, key, title, detail.Title, now, null);
            var item = new BriefItem(key, detail.Title, detail.Reason, detail.Sources)
                { RequestedBy = detail.RequestedBy, AskedAt = detail.AskedAt };
            Save(new(item, detail.BriefCheckedAt, [.. detail.Promises, existing], now), row, db);
        }
        if (receiptKey != null && receipt == null)
            db.AppSecrets.Add(new AppSecret { Key = receiptKey, Value = fingerprint + "|" + existing.Id });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return Results.Ok(existing);
    }

    internal static async Task<IResult> CompletePromiseAsync(string id, AppDbContext db, CancellationToken ct)
    {
        var parts = id.Split('.');
        if (parts.Length != 2 || !WorkQuestionCompletion.ValidKey(parts[0]) ||
            parts[1].Length != 24 || !parts[1].All(char.IsAsciiHexDigitLower)) return Missing();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await WorkQuestionCompletion.LockAsync(db, ct);
        var row = await RowAsync(parts[0], db, ct);
        if (row == null) return Missing();
        var saved = Decode(row.Value);
        int index = saved.Promises.FindIndex(p => p.Id == id);
        if (index < 0) return Missing();
        if (!saved.Promises[index].CompletedAt.HasValue)
        {
            var now = DateTimeOffset.UtcNow;
            saved.Promises[index] = saved.Promises[index] with { CompletedAt = now };
            Save(saved with { UpdatedAt = now }, row, db);
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        return Results.NoContent();
    }

    internal static async Task<List<WorkPromise>> OpenPromisesAsync(AppDbContext db, CancellationToken ct)
    {
        var values = await db.AppSecrets.AsNoTracking().Where(s => s.Key.StartsWith(ItemPrefix)).Select(s => s.Value).ToListAsync(ct);
        return values.SelectMany(value => Decode(value).Promises).Where(p => p.CompletedAt == null)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
    }

    internal static async Task ClearAsync(string source, AppDbContext db, CancellationToken ct)
    {
        var rows = await db.AppSecrets.Where(s => s.Key.StartsWith(ItemPrefix)).ToListAsync(ct);
        var removed = rows.Where(row => Sources(Decode(row.Value).Item).Any(s => WorkQuestionCompletion.SourceProvider(s.Url) == source)).ToList();
        await RemoveAsync(removed, db, ct);
    }

    // Keep open promises until completed. Expire the original item and replay receipts
    // together once there has been no outstanding promise or change for 91 days.
    internal static async Task PruneAsync(DateTimeOffset now, AppDbContext db, CancellationToken ct)
    {
        await WorkQuestionCompletion.LockAsync(db, ct);
        var rows = await db.AppSecrets.Where(s => s.Key.StartsWith(ItemPrefix)).ToListAsync(ct);
        var expired = rows.Where(row => {
            var item = Decode(row.Value);
            return item.UpdatedAt < now.AddDays(-91) && item.Promises.All(p => p.CompletedAt.HasValue);
        }).ToList();
        await RemoveAsync(expired, db, ct);
    }

    private static async Task RemoveAsync(List<AppSecret> rows, AppDbContext db, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var keys = rows.Select(row => row.Key[ItemPrefix.Length..]).ToHashSet(StringComparer.Ordinal);
        var receipts = await db.AppSecrets.Where(s => s.Key.StartsWith(RequestPrefix)).ToListAsync(ct);
        db.RemoveRange(receipts.Where(r => keys.Contains(r.Value.Split('.')[0])));
        db.RemoveRange(rows);
    }
}
