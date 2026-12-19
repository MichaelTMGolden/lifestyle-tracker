using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Named desktop pairings with their own scoped credential. The secret is shown once; the
/// server keeps a salted verifier. Every request looks the pairing up again, so a revoke or a
/// grant change takes effect on the next request.
/// </summary>
public static class PracticePairings
{
    public const string SecretPrefix = "pd2";
    const int MaxPairings = 10;

    public sealed record Result<T>(T? Value, int Status, ProtocolError? Error);

    static string Verifier(string secret, string salt) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pd-practise-hub-v2::" + salt + "::" + secret)));

    static string Token(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static PairingSummary Summary(PracticePairing p) => new(p.Id, p.Name, p.DeviceId, p.DestinationId,
        PracticeCommands.FromJson<List<string>>(p.ScopesJson), PracticeCommands.FromJson<GrantChoices>(p.ChoicesJson),
        PracticeCommands.FromJson<List<Guid>>(p.SongIdsJson), p.GrantVersion, p.CreatedAt, p.RevokedAt, p.LastUsedAt);

    static ProtocolError? CheckGrants(IReadOnlyList<string>? scopes, IReadOnlyList<Guid>? songIds)
    {
        if (scopes is null || scopes.Any(s => !V2Protocol.Scopes.Contains(s)) || scopes.Distinct().Count() != scopes.Count)
            return new("invalid_scopes", "Scopes are distinct names from: " + string.Join(", ", V2Protocol.Scopes) + ".");
        if ((songIds?.Count ?? 0) > 500) return new("invalid_songs", "At most 500 songs.");
        return null;
    }

    public static async Task<Result<PairingCreated>> CreateAsync(AppDbContext db, PairingCreateRequest? req, DateTimeOffset now, CancellationToken ct = default)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length > 80)
            return new(null, 422, new("invalid_name", "Name the desktop (1-80 characters)."));
        if (req.DeviceId is { Length: > 80 }) return new(null, 422, new("invalid_device", "Device id: at most 80 characters."));
        if (CheckGrants(req.Scopes, req.SongIds) is { } problem) return new(null, 422, problem);
        if (await db.PracticePairings.CountAsync(p => p.RevokedAt == null, ct) >= MaxPairings)
            return new(null, 409, new("too_many_pairings", $"Remove a pairing first (at most {MaxPairings})."));
        var (owner, destination) = await PracticeOwner.ResolveAsync(db, ct);
        var secret = Token(32);
        var salt = Token(16);
        var pairing = new PracticePairing
        {
            Id = Guid.NewGuid(), OwnerId = owner, DestinationId = destination, Name = req.Name.Trim(), DeviceId = req.DeviceId,
            Salt = salt, Verifier = Verifier(secret, salt), ScopesJson = PracticeCommands.Json(req.Scopes),
            ChoicesJson = PracticeCommands.Json(req.Choices ?? new GrantChoices()), SongIdsJson = PracticeCommands.Json(req.SongIds ?? []),
            GrantVersion = 1, CreatedAt = now,
        };
        db.PracticePairings.Add(pairing);
        await db.SaveChangesAsync(ct);
        return new(new PairingCreated(Summary(pairing), $"{SecretPrefix}.{pairing.Id:N}.{secret}"), 200, null);
    }

    public static async Task<Result<PairingSummary>> UpdateGrantsAsync(AppDbContext db, Guid id, PairingGrantsRequest? req, CancellationToken ct = default)
    {
        if (req is null) return new(null, 400, new("bad_request", "Send the grants."));
        if (CheckGrants(req.Scopes, req.SongIds) is { } problem) return new(null, 422, problem);
        var pairing = await db.PracticePairings.FirstOrDefaultAsync(p => p.Id == id && p.RevokedAt == null, ct);
        if (pairing is null) return new(null, 404, new("not_found", "No such pairing."));
        if (pairing.GrantVersion != req.GrantVersion)
            return new(Summary(pairing), 409, new("grant_changed", "These permissions changed elsewhere; review them again."));
        pairing.ScopesJson = PracticeCommands.Json(req.Scopes);
        pairing.ChoicesJson = PracticeCommands.Json(req.Choices ?? new GrantChoices());
        pairing.SongIdsJson = PracticeCommands.Json(req.SongIds ?? []);
        pairing.GrantVersion++;
        await db.SaveChangesAsync(ct);
        return new(Summary(pairing), 200, null);
    }

    public static async Task<bool> RevokeAsync(AppDbContext db, Guid id, DateTimeOffset now, CancellationToken ct = default)
    {
        var pairing = await db.PracticePairings.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (pairing is null) return false;
        pairing.RevokedAt ??= now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Resolve a bearer credential to its pairing's access. A legacy ingest key, a revoked
    /// pairing or a wrong secret is refused; the legacy key alone never reads v2 data.
    /// </summary>
    public static async Task<Result<PracticeAccess>> AuthenticateAsync(AppDbContext db, string? bearer, DateTimeOffset now, CancellationToken ct = default)
    {
        var parts = (bearer ?? "").Split('.');
        if (parts.Length != 3 || parts[0] != SecretPrefix || !Guid.TryParseExact(parts[1], "N", out var id) || parts[2].Length is 0 or > 100)
            return new(null, 401, new("pairing_required", "Pair this desktop in Dashboard settings to use protocol v2."));
        var pairing = await db.PracticePairings.FirstOrDefaultAsync(p => p.Id == id, ct);
        var expected = pairing is null ? Verifier(parts[2], "absent") : pairing.Verifier;
        var given = Verifier(parts[2], pairing?.Salt ?? "absent");
        if (pairing is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(given)))
            return new(null, 401, new("unauthorized", "This pairing is not recognised."));
        if (pairing.RevokedAt is not null) return new(null, 401, new("pairing_revoked", "This pairing was removed. Pair again in Dashboard settings."));
        if (pairing.LastUsedAt is null || now - pairing.LastUsedAt > TimeSpan.FromMinutes(1))
        {
            pairing.LastUsedAt = now;
            await db.SaveChangesAsync(ct);
        }
        var s = Summary(pairing);
        return new(new PracticeAccess(pairing.OwnerId, pairing.DestinationId, pairing.Id, pairing.GrantVersion, s.Scopes.ToHashSet(), s.Choices,
            s.SongIds.ToHashSet()), 200, null);
    }
}
