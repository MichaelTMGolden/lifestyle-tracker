using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Scoped change feed. A read starts with a consistent snapshot (the latest row per entity
/// at a fixed high-water mark), then returns every later change in order, removals included.
/// Cursors are signed and bound to owner, destination, scope and grant version; a cursor for
/// any other binding is expired and the client refreshes that scope.
/// </summary>
public static class PracticeChangeFeed
{
    public const int MaxLimit = 100;

    public sealed record ReadResult(ChangesPage? Page, int Status, ProtocolError? Error);

    internal sealed record Cursor(Guid O, Guid D, string S, int G, long H, string P, long A);

    internal static void Emit(AppDbContext db, Guid owner, string scope, string kind, Guid entityId, int revision, object? data,
        DateTimeOffset now, bool removed = false) =>
        db.PracticeChanges.Add(new PracticeChange
        {
            OwnerId = owner, Scope = scope, EntityKind = kind, EntityId = entityId, Revision = revision, Removed = removed,
            PayloadJson = removed || data is null ? null : JsonSerializer.Serialize(data, JsonSerializerOptions.Web), At = now,
        });

    /// <summary>A cursor positioned at the start of a fresh snapshot for this scope.</summary>
    public static async Task<string> StartCursorAsync(AppDbContext db, PracticeAccess access, string scope, CancellationToken ct = default)
    {
        var head = await db.PracticeChanges.Where(c => c.OwnerId == access.OwnerId).MaxAsync(c => (long?)c.Seq, ct) ?? 0;
        return await SignAsync(db, new Cursor(access.OwnerId, access.DestinationId, scope, access.GrantVersion, head, "snapshot", 0), ct);
    }

    public static async Task<ReadResult> ReadAsync(AppDbContext db, PracticeAccess access, string? scope, string? cursorText, int? limit,
        CancellationToken ct = default)
    {
        if (scope is null || !V2Protocol.Scopes.Contains(scope))
            return new(null, 422, new("unknown_scope", "Name one scope: " + string.Join(", ", V2Protocol.Scopes) + "."));
        if (!access.Allows(scope)) return new(null, 403, new("scope_not_granted", "This connection is not allowed to read that scope."));
        var take = Math.Clamp(limit ?? MaxLimit, 1, MaxLimit);

        Cursor cursor;
        if (string.IsNullOrEmpty(cursorText))
        {
            var head = await db.PracticeChanges.Where(c => c.OwnerId == access.OwnerId).MaxAsync(c => (long?)c.Seq, ct) ?? 0;
            cursor = new Cursor(access.OwnerId, access.DestinationId, scope, access.GrantVersion, head, "snapshot", 0);
        }
        else if (await VerifyAsync(db, cursorText, ct) is not { } parsed
            || parsed.O != access.OwnerId || parsed.D != access.DestinationId || parsed.S != scope || parsed.G != access.GrantVersion)
            return new(null, 410, new("cursor_expired", "Refresh this scope from a new snapshot; keep local drafts."));
        else cursor = parsed;

        var owner = access.OwnerId;
        var rows = db.PracticeChanges.AsNoTracking().Where(c => c.OwnerId == owner && c.Scope == scope);
        if (scope == "songs" && access.SongIds is { } songs)
        {
            var granted = songs.ToList();
            rows = rows.Where(c => granted.Contains(c.EntityId));
        }

        List<PracticeChange> page;
        if (cursor.P == "snapshot")
        {
            var h = cursor.H;
            page = await rows
                .Where(c => c.Seq <= h && c.Seq > cursor.A && !c.Removed)
                .Where(c => !db.PracticeChanges.Any(n => n.OwnerId == owner && n.Scope == scope && n.EntityKind == c.EntityKind
                    && n.EntityId == c.EntityId && n.Seq > c.Seq && n.Seq <= h))
                .OrderBy(c => c.Seq).Take(take + 1).ToListAsync(ct);
        }
        else
        {
            page = await rows.Where(c => c.Seq > cursor.A).OrderBy(c => c.Seq).Take(take + 1).ToListAsync(ct);
        }

        var hasMore = page.Count > take;
        if (hasMore) page.RemoveAt(page.Count - 1);
        var phase = cursor.P == "snapshot" ? "snapshot" : "change";
        var items = page.Select(c => new ChangeItem(phase, c.EntityKind, c.EntityId, c.Revision, c.Removed ? "remove" : "upsert",
            c.PayloadJson is null ? null : JsonDocument.Parse(c.PayloadJson).RootElement.Clone())).ToList();

        Cursor next;
        if (cursor.P == "snapshot")
        {
            // The snapshot ends at the high-water mark; then the ordered changes begin after it.
            next = hasMore ? cursor with { A = page[^1].Seq } : cursor with { P = "changes", A = cursor.H };
            // Tell the client to keep reading so it also receives changes made after the snapshot.
            if (!hasMore) hasMore = await rows.AnyAsync(c => c.Seq > cursor.H, ct);
        }
        else next = cursor with { A = page.Count > 0 ? page[^1].Seq : cursor.A };

        return new(new ChangesPage(scope, items, await SignAsync(db, next, ct), hasMore), 200, null);
    }

    static async Task<string> SignAsync(AppDbContext db, Cursor cursor, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(cursor);
        var mac = HMACSHA256.HashData(await PracticeOwner.CursorSecretAsync(db, ct), body);
        return Base64Url(body) + "." + Base64Url(mac);
    }

    static async Task<Cursor?> VerifyAsync(AppDbContext db, string text, CancellationToken ct)
    {
        var parts = text.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var body = FromBase64Url(parts[0]);
            var expected = HMACSHA256.HashData(await PracticeOwner.CursorSecretAsync(db, ct), body);
            if (!CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(parts[1]))) return null;
            return JsonSerializer.Deserialize<Cursor>(body);
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
    }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
