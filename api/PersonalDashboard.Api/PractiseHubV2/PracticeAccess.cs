using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Who is asking and what they may touch. Built by the server from the signed-in owner
/// session or a verified pairing; a client-supplied owner id is never trusted.
/// </summary>
public sealed record PracticeAccess(
    Guid OwnerId,
    Guid DestinationId,
    Guid? PairingId,
    int GrantVersion,
    IReadOnlySet<string> Scopes,
    GrantChoices Choices,
    IReadOnlySet<Guid>? SongIds)
{
    /// <summary>The signed-in owner on the phone or desktop web: every scope, every song.</summary>
    public const int OwnerGrantVersion = 0;

    public bool Allows(string scope) => Scopes.Contains(scope);

    /// <summary>A pairing sees only the individual songs it was granted.</summary>
    public bool AllowsSong(Guid songUid) => SongIds is null || SongIds.Contains(songUid);
}

/// <summary>The single owner's opaque ids and server-side keys, created on first use.</summary>
public static class PracticeOwner
{
    internal const string OwnerKey = "practisehub.v2.owner";
    internal const string DestinationKey = "practisehub.v2.destination";
    internal const string CursorKey = "practisehub.v2.cursor";

    public static async Task<(Guid OwnerId, Guid DestinationId)> ResolveAsync(AppDbContext db, CancellationToken ct = default)
    {
        var owner = Guid.Parse(await GetOrCreateAsync(db, OwnerKey, () => Guid.NewGuid().ToString(), ct));
        var destination = Guid.Parse(await GetOrCreateAsync(db, DestinationKey, () => Guid.NewGuid().ToString(), ct));
        return (owner, destination);
    }

    public static async Task<PracticeAccess> OwnerAccessAsync(AppDbContext db, CancellationToken ct = default)
    {
        var (owner, destination) = await ResolveAsync(db, ct);
        return new PracticeAccess(owner, destination, null, PracticeAccess.OwnerGrantVersion,
            V2Protocol.Scopes.ToHashSet(), new GrantChoices(), null);
    }

    internal static async Task<byte[]> CursorSecretAsync(AppDbContext db, CancellationToken ct = default) =>
        Convert.FromBase64String(await GetOrCreateAsync(db, CursorKey, () => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), ct));

    static async Task<string> GetOrCreateAsync(AppDbContext db, string key, Func<string> create, CancellationToken ct)
    {
        var value = await db.AppSecrets.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (value is not null) return value;
        var row = new AppSecret { Key = key, Value = create() };
        db.AppSecrets.Add(row);
        try { await db.SaveChangesAsync(ct); return row.Value; }
        catch (DbUpdateException)
        {
            // Another request created it first: use the winner.
            db.Entry(row).State = EntityState.Detached;
            return await db.AppSecrets.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstAsync(ct);
        }
    }
}
