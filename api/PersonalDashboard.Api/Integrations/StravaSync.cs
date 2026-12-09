using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Integrations;

public record StravaSyncResult(bool Ok, string? Error, int Created, int Updated, bool Configured);

/// <summary>
/// Strava API v3 OAuth (Client ID + Secret + Refresh Token) sync for runs and rides.
/// Workouts go through WorkoutStore.UpsertAsync with +-5 minute cross-source deduplication against Garmin.
/// </summary>
public static class StravaSync
{
    public const string ClientIdSecret = "strava.client_id";
    public const string ClientSecretSecret = "strava.client_secret";
    public const string RefreshTokenSecret = "strava.refresh_token";
    public const string AccessTokenSecret = "strava.access_token";
    public const string ExpiresAtSecret = "strava.expires_at";
    public const string SourceName = "Strava";

    public static async Task<bool> IsConfiguredAsync(AppDbContext db) =>
        await db.AppSecrets.AnyAsync(s => s.Key == ClientIdSecret)
        && await db.AppSecrets.AnyAsync(s => s.Key == ClientSecretSecret)
        && await db.AppSecrets.AnyAsync(s => s.Key == RefreshTokenSecret);

    public static async Task<StravaSyncResult> ConnectAsync(
        AppDbContext db, HttpClient http, string clientId, string clientSecret, string refreshToken,
        DateOnly today, Func<DateTimeOffset, DateOnly> dayOf)
    {
        await SetSecretAsync(db, ClientIdSecret, SecretCrypto.Encrypt(clientId.Trim()));
        await SetSecretAsync(db, ClientSecretSecret, SecretCrypto.Encrypt(clientSecret.Trim()));
        await SetSecretAsync(db, RefreshTokenSecret, SecretCrypto.Encrypt(refreshToken.Trim()));
        await DeleteSecretAsync(db, AccessTokenSecret);
        await DeleteSecretAsync(db, ExpiresAtSecret);

        var (ok, err, _) = await RefreshAccessTokenAsync(db, http);
        if (!ok)
        {
            await DisconnectAsync(db);
            return new StravaSyncResult(false, err, 0, 0, false);
        }

        return await SyncStoredAsync(db, http, today, dayOf, days: 90);
    }

    public static async Task DisconnectAsync(AppDbContext db)
    {
        foreach (var k in new[] { ClientIdSecret, ClientSecretSecret, RefreshTokenSecret, AccessTokenSecret, ExpiresAtSecret })
            await DeleteSecretAsync(db, k);
    }

    public static async Task<(bool Ok, string? Error, string? AccessToken)> RefreshAccessTokenAsync(AppDbContext db, HttpClient http)
    {
        var cidEnc = await GetSecretValueAsync(db, ClientIdSecret);
        var csEnc = await GetSecretValueAsync(db, ClientSecretSecret);
        var rtEnc = await GetSecretValueAsync(db, RefreshTokenSecret);
        if (cidEnc is null || csEnc is null || rtEnc is null)
            return (false, "Strava credentials not configured.", null);

        var clientId = SecretCrypto.Decrypt(cidEnc);
        var clientSecret = SecretCrypto.Decrypt(csEnc);
        var refreshToken = SecretCrypto.Decrypt(rtEnc);
        if (clientId is null || clientSecret is null || refreshToken is null)
            return (false, "Stored Strava credentials cannot be decrypted — reconnect Strava.", null);

        var cachedEnc = await GetSecretValueAsync(db, AccessTokenSecret);
        var expRaw = await GetSecretValueAsync(db, ExpiresAtSecret);
        if (cachedEnc is not null && long.TryParse(expRaw, out var expUnix)
            && DateTimeOffset.FromUnixTimeSeconds(expUnix) > DateTimeOffset.UtcNow.AddMinutes(5)
            && SecretCrypto.Decrypt(cachedEnc) is { Length: > 0 } validCached)
        {
            return (true, null, validCached);
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token",
            });
            using var resp = await http.PostAsync("https://www.strava.com/oauth/token", content);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                return (false, $"Strava OAuth error ({(int)resp.StatusCode}): {Truncate(body, 220)}", null);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var access = root.GetProperty("access_token").GetString();
            var nextRefresh = root.TryGetProperty("refresh_token", out var rProp) ? rProp.GetString() : refreshToken;
            var expiresAt = root.TryGetProperty("expires_at", out var eProp) ? eProp.GetInt64() : DateTimeOffset.UtcNow.AddHours(5).ToUnixTimeSeconds();
            if (string.IsNullOrWhiteSpace(access))
                return (false, "Strava OAuth response missing access_token.", null);

            await SetSecretAsync(db, AccessTokenSecret, SecretCrypto.Encrypt(access));
            await SetSecretAsync(db, ExpiresAtSecret, expiresAt.ToString());
            if (!string.IsNullOrWhiteSpace(nextRefresh))
                await SetSecretAsync(db, RefreshTokenSecret, SecretCrypto.Encrypt(nextRefresh));

            return (true, null, access);
        }
        catch (Exception ex)
        {
            return (false, $"Strava OAuth failed: {ex.Message}", null);
        }
    }

    public static async Task<StravaSyncResult> SyncStoredAsync(
        AppDbContext db, HttpClient http, DateOnly today, Func<DateTimeOffset, DateOnly> dayOf, int days = 90)
    {
        if (!await IsConfiguredAsync(db))
            return new StravaSyncResult(true, null, 0, 0, false);

        var (ok, err, accessToken) = await RefreshAccessTokenAsync(db, http);
        if (!ok || accessToken is null)
            return new StravaSyncResult(false, err ?? "Strava auth failed", 0, 0, true);

        var afterUnix = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days, 1, 365)).ToUnixTimeSeconds();
        var src = await WorkoutStore.SourceAsync(db, SourceKind.Strava, SourceName);
        var habits = await WorkoutStore.HabitsAsync(db);

        int created = 0, updated = 0;
        try
        {
            for (var page = 1; page <= 3; page++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://www.strava.com/api/v3/athlete/activities?after={afterUnix}&per_page=100&page={page}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using var resp = await http.SendAsync(req);
                var body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                    return new StravaSyncResult(false, $"Strava activities ({(int)resp.StatusCode}): {Truncate(body, 220)}", created, updated, true);

                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                    break;

                foreach (var act in doc.RootElement.EnumerateArray())
                {
                    if (!act.TryGetProperty("id", out var idEl)) continue;
                    var extId = idEl.GetInt64().ToString();
                    var sportRaw = act.TryGetProperty("sport_type", out var st) && st.ValueKind == JsonValueKind.String
                        ? st.GetString()
                        : act.TryGetProperty("type", out var tp) ? tp.GetString() : "Workout";
                    var title = act.TryGetProperty("name", out var nm) ? nm.GetString() : sportRaw;
                    if (!act.TryGetProperty("start_date", out var sdEl) || !DateTimeOffset.TryParse(sdEl.GetString(), out var startedAt))
                        continue;

                    var movingSec = act.TryGetProperty("moving_time", out var mt) && mt.ValueKind == JsonValueKind.Number ? mt.GetDouble() : 0;
                    var distM = act.TryGetProperty("distance", out var dEl) && dEl.ValueKind == JsonValueKind.Number ? dEl.GetDouble() : (double?)null;
                    var avgHr = act.TryGetProperty("average_heartrate", out var hrEl) && hrEl.ValueKind == JsonValueKind.Number ? (int)Math.Round(hrEl.GetDouble()) : (int?)null;
                    var cal = act.TryGetProperty("calories", out var calEl) && calEl.ValueKind == JsonValueKind.Number ? (int)Math.Round(calEl.GetDouble()) : (int?)null;

                    var incoming = new IncomingWorkout(
                        extId,
                        WorkoutStore.NormalizeType(sportRaw),
                        title,
                        startedAt,
                        movingSec > 0 ? startedAt.AddSeconds(movingSec) : null,
                        Math.Max(1, (int)Math.Round(movingSec / 60.0)),
                        distM is > 0 ? Math.Round(distM.Value, 1) : null,
                        cal,
                        avgHr);

                    if (await WorkoutStore.UpsertAsync(db, src, incoming, today, habits, dayOf)) created++;
                    else updated++;
                }

                if (doc.RootElement.GetArrayLength() < 100) break;
            }

            src.LastSyncedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return new StravaSyncResult(true, null, created, updated, true);
        }
        catch (Exception ex)
        {
            return new StravaSyncResult(false, $"Strava sync error: {ex.Message}", created, updated, true);
        }
    }

    static async Task<string?> GetSecretValueAsync(AppDbContext db, string key) =>
        (await db.AppSecrets.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key))?.Value;

    static async Task SetSecretAsync(AppDbContext db, string key, string value)
    {
        var row = await db.AppSecrets.FirstOrDefaultAsync(s => s.Key == key);
        if (row is null) db.AppSecrets.Add(new AppSecret { Key = key, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync();
    }

    static async Task DeleteSecretAsync(AppDbContext db, string key)
    {
        var row = await db.AppSecrets.FirstOrDefaultAsync(s => s.Key == key);
        if (row is null) return;
        db.AppSecrets.Remove(row);
        await db.SaveChangesAsync();
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
