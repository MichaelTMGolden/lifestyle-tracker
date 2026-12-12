using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.WorkBrief;

public sealed class WorkConnectionException(int statusCode, string message) : Exception(message)
{
    public int StatusCode => statusCode;
}

public sealed record WorkConnectionStatus(bool Configured, bool Connected, bool ViaPersonalAccount = false);
public sealed record WorkAuthorizationStart(string Url, string BrowserNonce);

/// <summary>OAuth grants for the dashboard's single owner. Only server-side consumers can read an access token.</summary>
public sealed class WorkConnections(IServiceScopeFactory scopes, IConfiguration config, IHttpClientFactory clients) : IWorkTokenSource
{
    internal const string GmailScope = "https://www.googleapis.com/auth/gmail.readonly";
    internal const string PersonalGmail = "personal-gmail";
    private const string PersonalGmailScope = "https://www.googleapis.com/auth/gmail.modify";
    internal const string CalendarScope = "https://www.googleapis.com/auth/calendar.events.owned.readonly";
    private const string GoogleEmailScope = "https://www.googleapis.com/auth/userinfo.email";
    private const string SharedCalendarScope = "https://www.googleapis.com/auth/calendar.events.readonly";
    private const string CalendarIdentity = " openid " + GoogleEmailScope;
    private const string CalendarStatePrefix = "calendar.";
    private const string PersonalGmailStatePrefix = "personal-gmail.";
    internal const string SlackScopes = "search:read.public,search:read.private,search:read.im,search:read.mpim";
    private static readonly TimeSpan FlowLifetime = TimeSpan.FromMinutes(10);
    internal static readonly string[] Sources = ["gmail", "slack", "calendar", PersonalGmail];
    private sealed record Provider(string Id, string Secret, string Account, string? User, string Callback, string? SharedCalendar);
    private sealed record Flow(string Binding, string Verifier, DateTimeOffset ExpiresAt, string? SharedCalendar = null);
    private sealed record Grant(string Access, string? Refresh, DateTimeOffset? ExpiresAt, string Account, string? User, string ClientId, string? SharedCalendar = null);

    public string? PublicOrigin
    {
        get
        {
            var value = config["WORK_BRIEF_ORIGIN"] ?? config["RENDER_EXTERNAL_URL"];
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" ||
                uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
                !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback))) return null;
            return uri.GetLeftPart(UriPartial.Authority);
        }
    }

    private byte[]? EncryptionKey()
    {
        if (config["WORK_BRIEF_ENCRYPTION_KEY"] is string key)
        {
            var bytes = new byte[32];
            return Convert.TryFromBase64String(key, bytes, out var length) && length == bytes.Length ? bytes : null;
        }
        if (config["GARMIN_ENC_KEY"] is not { Length: >= 32 } deploymentSecret) return null;
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(deploymentSecret), 32,
            info: "personal-dashboard/work-brief/oauth/v1"u8.ToArray());
    }

    private Provider? Settings(string source)
    {
        var google = IsGoogle(source);
        if (!google && source != "slack") return null;
        var sharedCalendar = source == "calendar" && WorkCalendar.UsesPersonalAccount(config);
        var personal = sharedCalendar || source == PersonalGmail;
        var prefix = personal ? "PERSONAL_GOOGLE" : google ? "WORK_GOOGLE" : "WORK_SLACK";
        var id = config[prefix + "_CLIENT_ID"];
        var secret = config[prefix + "_CLIENT_SECRET"];
        var account = config[personal ? "PERSONAL_GOOGLE_ACCOUNT" : google ? "WORK_GMAIL_ACCOUNT" : "WORK_SLACK_TEAM_ID"]?.Trim();
        var calendar = sharedCalendar ? WorkCalendar.SharedId(config) : null;
        if (sharedCalendar && calendar == null) return null;
        if (source == PersonalGmail && (!MailAddress.TryCreate(account, out var mailbox) || mailbox.Address != account ||
            string.Equals(account, config["WORK_GMAIL_ACCOUNT"]?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(account, config["SHARED_WORK_CALENDAR_ID"]?.Trim(), StringComparison.OrdinalIgnoreCase))) return null;
        if (PublicOrigin is not string origin || EncryptionKey() is null || string.IsNullOrWhiteSpace(id) ||
            string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(account)) return null;
        return new(id, secret, account, google ? null : config["WORK_SLACK_USER_ID"]?.Trim(),
            $"{origin}/api/work-brief/connections/{(google ? "gmail" : "slack")}/callback", calendar);
    }

    private Provider RequiredSettings(string source) => Settings(source) ??
        throw new WorkConnectionException(503, $"Set up {Label(source)} in the server environment first.");

    private static bool IsGoogle(string source) => source is "gmail" or "calendar" or PersonalGmail;
    private static string Label(string source) => source switch {
        "gmail" => "Gmail", "calendar" => "Work calendar", PersonalGmail => "Personal Gmail", _ => "Slack"
    };
    private static string StatePrefix(string source) => source switch {
        "calendar" => CalendarStatePrefix, PersonalGmail => PersonalGmailStatePrefix, _ => ""
    };
    // Google grants use the same registered redirect URI. The prefix only routes the
    // callback; completion still verifies the full state and the source-specific browser cookie.
    internal static string? CallbackSource(string route, string state) => route switch {
        "gmail" when state.StartsWith(CalendarStatePrefix, StringComparison.Ordinal) => "calendar",
        "gmail" when state.StartsWith(PersonalGmailStatePrefix, StringComparison.Ordinal) => PersonalGmail,
        "gmail" or "slack" => route,
        _ => null
    };
    private static WorkConnectionException Reconnect(string source) =>
        new(409, $"Reconnect {Label(source)} in Connect to continue.");
    private static WorkConnectionException Unavailable(string source) =>
        new(502, $"{Label(source)} could not complete sign-in. Try again.");

    public async Task<Dictionary<string, WorkConnectionStatus>> StatusAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.WorkBriefConnections.AsNoTracking().Where(r => Sources.Contains(r.Source)).ToListAsync(ct);
        return Sources.ToDictionary(source => source, source => {
            var provider = Settings(source);
            var row = rows.Find(r => r.Source == source);
            var grant = provider != null && row != null ? Unseal<Grant>(row) : null;
            return new WorkConnectionStatus(provider != null, grant != null && Matches(provider!, grant),
                source == PersonalGmail || source == "calendar" && WorkCalendar.UsesPersonalAccount(config));
        });
    }

    public async Task<WorkAuthorizationStart> BeginAsync(string source, CancellationToken ct)
    {
        var provider = RequiredSettings(source);
        var state = StatePrefix(source) + Nonce();
        var browser = Nonce();
        var verifier = Nonce();
        var flow = new Flow(Binding(state, browser), verifier, DateTimeOffset.UtcNow + FlowLifetime, provider.SharedCalendar);
        await Locked(source, async db => {
            await Store(db, Pending(source), flow, ct);
            return true;
        }, ct);

        var args = new Dictionary<string, string?> {
            ["client_id"] = provider.Id, ["redirect_uri"] = provider.Callback, ["state"] = state
        };
        string authorize;
        if (IsGoogle(source))
        {
            authorize = "https://accounts.google.com/o/oauth2/v2/auth";
            args["response_type"] = "code";
            args["scope"] = RequiredScopes(source, provider);
            // A personal account can use this client for calendar consent as well.
            // Keep each token scoped to the feature that requested it.
            args["include_granted_scopes"] = "false";
            args["access_type"] = "offline";
            args["prompt"] = "consent";
            args["login_hint"] = provider.Account;
            args["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            args["code_challenge_method"] = "S256";
        }
        else
        {
            authorize = "https://slack.com/oauth/v2/authorize";
            args["user_scope"] = SlackScopes;
            args["team"] = provider.Account;
        }
        return new(QueryHelpers.AddQueryString(authorize, args), browser);
    }

    public Task<string> CompleteAsync(string source, string? state, string? browser, string? code, bool denied, CancellationToken ct)
    {
        var prefix = StatePrefix(source);
        if (state?.Length != prefix.Length + 43 || !state.StartsWith(prefix, StringComparison.Ordinal) ||
            browser?.Length != 43) return Task.FromResult("retry");
        var provider = RequiredSettings(source);
        return Locked(source, async db => {
            var row = await db.WorkBriefConnections.FindAsync([Pending(source)], ct);
            var flow = row != null ? Unseal<Flow>(row) : null;
            if (flow == null || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(flow.Binding), Encoding.ASCII.GetBytes(Binding(state, browser)))) return "retry";
            db.Remove(row!);
            if (flow.ExpiresAt <= DateTimeOffset.UtcNow || flow.SharedCalendar != provider.SharedCalendar) return "retry";
            if (denied) return "denied";
            if (string.IsNullOrWhiteSpace(code) || code.Length > 4096) return "retry";
            try
            {
                var args = new Dictionary<string,string> { ["code"] = code, ["redirect_uri"] = provider.Callback };
                if (IsGoogle(source)) { args["grant_type"] = "authorization_code"; args["code_verifier"] = flow.Verifier; }
                var response = await Exchange(source, provider, args);
                var grant = await ReadNewGrant(source, response, provider);
                if (!Matches(provider, grant)) return "wrong-account";
                await Store(db, source, grant, CancellationToken.None);
                return "connected";
            }
            catch (WorkConnectionException) { return "retry"; }
        }, ct);
    }

    public Task RemoveAsync(string source, CancellationToken ct) => Locked(source, async db => {
        var pending = Pending(source);
        var rows = await db.WorkBriefConnections.Where(r => r.Source == source || r.Source == pending).ToListAsync(ct);
        db.RemoveRange(rows);
        if (source == PersonalGmail) return true;
        var saved = await db.AppSecrets.FindAsync([DailyBriefRefresh.StorageKey], ct);
        if (saved != null) db.Remove(saved);
        await WorkQuestionInbox.ClearAsync(db, source, ct);
        return true;
    }, ct, disconnecting: source != PersonalGmail);

    public async Task<string> GetAccessTokenAsync(string source, CancellationToken ct)
    {
        var provider = RequiredSettings(source);
        var token = await Locked(source, async db => {
            var row = await db.WorkBriefConnections.FindAsync([source], ct);
            var grant = row == null ? null : Unseal<Grant>(row);
            if (grant == null || !Matches(provider, grant)) return null;
            if (!grant.ExpiresAt.HasValue || grant.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return grant.Access;
            if (string.IsNullOrEmpty(grant.Refresh)) return null;
            try
            {
                var response = await Exchange(source, provider, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = grant.Refresh });
                var access = Text(response, "access_token") ?? throw Unavailable(source);
                if (source == "slack" && Text(response, "token_type") != "user") throw Unavailable(source);
                if (IsGoogle(source) && response.TryGetProperty("scope", out var returnedScope) &&
                    (returnedScope.ValueKind != JsonValueKind.String || !ScopesMatch(source, returnedScope.GetString()!, provider)))
                    throw Reconnect(source);
                if (source == PersonalGmail && !string.Equals(await ReadGoogleAccount(source, access),
                    provider.Account, StringComparison.OrdinalIgnoreCase)) throw Reconnect(source);
                var refresh = Text(response, "refresh_token") ?? (IsGoogle(source) ? grant.Refresh : null);
                if (refresh == null) throw Unavailable(source);
                var updated = grant with { Access = access, Refresh = refresh, ExpiresAt = Expiry(response, source, required:true) };
                await Store(db, source, updated, CancellationToken.None);
                return access;
            }
            catch (WorkConnectionException e) when (e.StatusCode == 409)
            {
                db.Remove(row!);
                return null;
            }
        }, ct);
        return token ?? throw Reconnect(source);
    }

    private static bool Matches(Provider provider, Grant grant) =>
        string.Equals(grant.Account, provider.Account, StringComparison.OrdinalIgnoreCase) && grant.ClientId == provider.Id &&
        (string.IsNullOrEmpty(provider.User) || grant.User == provider.User) && provider.SharedCalendar == grant.SharedCalendar;

    private async Task<Grant> ReadNewGrant(string source, JsonElement response, Provider provider)
    {
        string account;
        string? user = null;
        var token = response;
        if (source == "slack")
        {
            if (!response.TryGetProperty("team", out var team) || !response.TryGetProperty("authed_user", out token) ||
                Text(token, "token_type") != "user") throw Unavailable(source);
            account = Text(team, "id") ?? throw Unavailable(source);
            user = Text(token, "id") ?? throw Unavailable(source);
        }
        else account = "";
        var access = Text(token, "access_token") ?? throw Unavailable(source);
        if (!ScopesMatch(source, Text(token, "scope") ?? "", provider)) throw Unavailable(source);
        var refresh = Text(token, "refresh_token");
        var expires = Expiry(token, source, required:IsGoogle(source));
        if (expires.HasValue && refresh == null) throw Unavailable(source);
        if (IsGoogle(source)) account = await ReadGoogleAccount(source, access);
        return new(access, refresh, expires, account, user, provider.Id, provider.SharedCalendar);
    }

    private async Task<string> ReadGoogleAccount(string source, string access)
    {
        var profileUrl = source == "calendar" ? "https://openidconnect.googleapis.com/v1/userinfo"
            : "https://gmail.googleapis.com/gmail/v1/users/me/profile";
        using var request = new HttpRequestMessage(HttpMethod.Get, profileUrl);
        request.Headers.Authorization = new("Bearer", access);
        var me = await RequestJson(source, request);
        if (source == "calendar" && (!me.TryGetProperty("email_verified", out var verified)
            || verified.ValueKind != JsonValueKind.True)) throw Unavailable(source);
        return Text(me, source == "calendar" ? "email" : "emailAddress") ?? throw Unavailable(source);
    }

    private static string RequiredScopes(string source, Provider provider) => source switch {
        PersonalGmail => PersonalGmailScope,
        "gmail" => GmailScope, "calendar" => (provider.SharedCalendar == null ? CalendarScope : SharedCalendarScope) + CalendarIdentity,
        _ => SlackScopes
    };

    private static bool ScopesMatch(string source, string scopes, Provider provider)
    {
        var required = RequiredScopes(source, provider);
        var granted = scopes.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(scope => source == "calendar" && scope == "email" ? GoogleEmailScope : scope);
        return required.Split([' ', ',']).ToHashSet(StringComparer.Ordinal).SetEquals(granted);
    }

    private async Task<JsonElement> Exchange(string source, Provider provider, Dictionary<string,string> args)
    {
        args["client_id"] = provider.Id;
        args["client_secret"] = provider.Secret;
        var url = IsGoogle(source) ? "https://oauth2.googleapis.com/token" : "https://slack.com/api/oauth.v2.access";
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(args) };
        return await RequestJson(source, request);
    }

    private async Task<JsonElement> RequestJson(string source, HttpRequestMessage request)
    {
        try
        {
            using var client = clients.CreateClient("work-oauth");
            client.Timeout = TimeSpan.FromSeconds(12);
            using var response = await client.SendAsync(request);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (json.ValueKind != JsonValueKind.Object) throw Unavailable(source);
            var error = Text(json, "error");
            if (error is "invalid_grant" or "invalid_refresh_token" or "token_revoked" or "refresh_token_expired" or "token_expired")
                throw Reconnect(source);
            if (!response.IsSuccessStatusCode || error != null ||
                (source == "slack" && (!json.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)))
                throw Unavailable(source);
            return json;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
        {
            throw Unavailable(source);
        }
    }

    private static DateTimeOffset? Expiry(JsonElement token, string source, bool required)
    {
        if (!token.TryGetProperty("expires_in", out var value) && !required) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var seconds) || seconds < 1)
            throw Unavailable(source);
        return DateTimeOffset.UtcNow.AddSeconds(seconds);
    }

    private static string? Text(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var f) &&
        f.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(f.GetString()) ? f.GetString() : null;
    private static string Nonce() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    // WorkBriefConnections.Source has a 16-character limit.
    private static string Pending(string source) => source == PersonalGmail ? "pending:personal" : "pending:" + source;
    private static string Binding(string state, string browser) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(state + "." + browser)));

    // Serialize exchanges across app instances, including the first grant where there is no row to lock.
    // Once a provider rotates a token, persist the replacement even when the requesting browser disconnects.
    private async Task<T> Locked<T>(string source, Func<AppDbContext,Task<T>> action, CancellationToken ct,
        bool disconnecting = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
        {
            // Generation can acquire a source lock while holding the brief lock. Take them in the same order
            // so a completed disconnect cannot be followed by a stale in-flight save containing that source.
            if (disconnecting)
            {
                db.Database.SetCommandTimeout(TimeSpan.FromMinutes(11));
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({DailyBriefRefresh.LockId})", ct);
            }
            var lockId = source switch {
                "gmail" => 71520910L, "calendar" => 71520912L, PersonalGmail => 71520916L, _ => 71520911L
            };
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockId})", ct);
        }
        var result = await action(db);
        await db.SaveChangesAsync(CancellationToken.None);
        if (tx != null) await tx.CommitAsync(CancellationToken.None);
        return result;
    }

    private async Task Store<T>(AppDbContext db, string name, T value, CancellationToken ct)
    {
        var row = await db.WorkBriefConnections.FindAsync([name], ct);
        if (row == null) { row = new WorkBriefConnection { Source = name }; db.WorkBriefConnections.Add(row); }
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var sealedValue = new byte[28 + plain.Length];
        nonce.CopyTo(sealedValue, 0);
        using var aes = new AesGcm(EncryptionKey()!, 16);
        aes.Encrypt(nonce, plain, sealedValue.AsSpan(28), sealedValue.AsSpan(12,16), Encoding.UTF8.GetBytes(name));
        row.Ciphertext = Convert.ToBase64String(sealedValue);
        row.Version++;
    }

    private T? Unseal<T>(WorkBriefConnection row) where T : class
    {
        try
        {
            var blob = Convert.FromBase64String(row.Ciphertext);
            if (blob.Length < 28) return null;
            var plain = new byte[blob.Length - 28];
            using var aes = new AesGcm(EncryptionKey()!, 16);
            aes.Decrypt(blob.AsSpan(0,12), blob.AsSpan(28), blob.AsSpan(12,16), plain, Encoding.UTF8.GetBytes(row.Source));
            return JsonSerializer.Deserialize<T>(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException) { return null; }
    }
}
