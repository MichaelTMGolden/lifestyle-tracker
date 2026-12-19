using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Request rules for the v2 routes, kept pure so they are unit-tested. Decided by exact
/// method and path; no prefix exemptions.
/// </summary>
public static class PractiseHubV2Gate
{
    public const string OwnerPrefix = "/api/practise-hub/v2";
    public const string ExchangePath = "/api/ingest/practise-hub/v2/exchange";
    public const string PairingsPath = "/api/connections/practise-hub/v2/pairings";

    public enum Decision { NotV2, Allow, NeedsDashboardAction, NeedsSignIn }

    /// <summary>The paired exchange checks its own credential: skip the cookie gate for exactly this route.</summary>
    public static bool IsExchange(string method, string path) =>
        HttpMethods.IsPost(method) && string.Equals(path, ExchangePath, StringComparison.Ordinal);

    public static Decision Decide(string method, string path, bool passwordConfigured, string? dashboardAction)
    {
        var owner = path.Equals(OwnerPrefix, StringComparison.OrdinalIgnoreCase) || path.StartsWith(OwnerPrefix + "/", StringComparison.OrdinalIgnoreCase);
        var pairings = path.Equals(PairingsPath, StringComparison.OrdinalIgnoreCase) || path.StartsWith(PairingsPath + "/", StringComparison.OrdinalIgnoreCase);
        if (!owner && !pairings) return Decision.NotV2;
        // Managing a credential needs real owner sign-in, even on a passwordless dev machine.
        if (pairings && !passwordConfigured) return Decision.NeedsSignIn;
        var write = !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method);
        if (write && dashboardAction != "1") return Decision.NeedsDashboardAction;
        return Decision.Allow;
    }
}

public static class PractiseHubV2Endpoints
{
    const long MaxBodyBytes = 512 * 1024;

    static IResult Error(int status, ProtocolError error) => Results.Json(error, statusCode: status);

    static IResult FromCommand(CommandResult r) => r.Receipt is { } receipt ? Results.Json(receipt, statusCode: r.HttpStatus) : Error(r.HttpStatus, r.Error!);

    internal static async Task<CapabilitiesResponse> CapabilitiesAsync(AppDbContext db, PracticeAccess access, IConfiguration? config, DateTimeOffset now, CancellationToken ct = default)
    {
        var head = await db.PracticeChanges.Where(c => c.OwnerId == access.OwnerId).MaxAsync(c => (long?)c.Seq, ct) ?? 0;
        return new CapabilitiesResponse(V2Protocol.Version, access.OwnerId, access.DestinationId, access.GrantVersion, now,
            WritingCatalogue.Version, V2Protocol.CommandKinds, V2Protocol.Scopes.Where(access.Allows).ToList(), access.Choices,
            access.SongIds?.ToList(), head.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    static async Task<IResult> ChangesAsync(AppDbContext db, PracticeAccess access, string? scope, string? cursor, int? limit, DateTimeOffset now, CancellationToken ct)
    {
        if (scope == "songs" && access.Allows("songs")) await PracticeCommands.SeedSongsAsync(db, access.OwnerId, now, ct);
        var read = await PracticeChangeFeed.ReadAsync(db, access, scope, cursor, limit, ct);
        return read.Page is { } page ? Results.Ok(page) : Error(read.Status, read.Error!);
    }

    public static void Map(WebApplication app)
    {
        var owner = app.MapGroup(PractiseHubV2Gate.OwnerPrefix);
        owner.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(ctx);
        });

        owner.MapGet("/capabilities", async (AppDbContext db, IConfiguration config, CancellationToken ct) =>
            Results.Ok(await CapabilitiesAsync(db, await PracticeOwner.OwnerAccessAsync(db, ct), config, DateTimeOffset.UtcNow, ct)));

        // Seven local dates including today: recorded vs credited, with reasons.
        owner.MapGet("/week", async (HttpRequest req, AppDbContext db, CancellationToken ct) =>
            Results.Ok(await PracticeWeek.BuildAsync(db, (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId, ClientClock.From(req).Today, ct)));

        // Unified owner-scoped Writing timeline, summary counts and purpose-grouped review (progress-safe: zero response text or private lyrics).
        owner.MapGet("/writing/history", async (HttpRequest req, AppDbContext db, CancellationToken ct) =>
            Results.Ok(await PracticeWritingHistory.BuildAsync(db, (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId, ClientClock.From(req).Today, ct)));

        // Commitment reminder settings: all unset until the owner chooses them in the app.
        owner.MapGet("/reminders", async (AppDbContext db, CancellationToken ct) => Results.Ok(await CommitmentReminders.SettingsAsync(db, ct)));
        owner.MapPut("/reminders", async (CommitmentReminderSettings? body, AppDbContext db, CancellationToken ct) =>
        {
            if (body is null) return Results.BadRequest(new { error = "Send the reminder settings." });
            if (CommitmentReminders.Validate(body) is { } bad) return Results.BadRequest(new { error = bad });
            await CommitmentReminders.SaveSettingsAsync(db, body, ct);
            return Results.Ok(body);
        });
        owner.MapPost("/reviews/{reviewId:guid}/acknowledge", async (Guid reviewId, AppDbContext db, CancellationToken ct) =>
            await CommitmentReminders.AcknowledgeAsync(db, reviewId, DateTimeOffset.UtcNow, ct) ? Results.NoContent() : Results.NotFound());

        owner.MapGet("/changes", async (AppDbContext db, string? scope, string? cursor, int? limit, CancellationToken ct) =>
            await ChangesAsync(db, await PracticeOwner.OwnerAccessAsync(db, ct), scope, cursor, limit, DateTimeOffset.UtcNow, ct));

        owner.MapPost("/commands", async (HttpRequest req, AppDbContext db, CancellationToken ct) =>
        {
            if (req.ContentLength is > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            CommandEnvelope? env;
            try { env = await req.ReadFromJsonAsync<CommandEnvelope>(JsonSerializerOptions.Web, ct); }
            catch (JsonException) { return Error(400, new("bad_request", "Send one JSON command.")); }
            return FromCommand(await PracticeCommands.ExecuteAsync(db, await PracticeOwner.OwnerAccessAsync(db, ct), env, DateTimeOffset.UtcNow, ct));
        });

        // The paired desktop: one route, its own scoped credential, mapped by exact method and path.
        app.MapPost(PractiseHubV2Gate.ExchangePath, async (HttpRequest req, AppDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            req.HttpContext.Response.Headers.CacheControl = "private, no-store";
            var header = req.Headers.Authorization.ToString();
            var bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
            var now = DateTimeOffset.UtcNow;
            var auth = await PracticePairings.AuthenticateAsync(db, bearer, now, ct);
            if (auth.Value is not { } access) return Error(auth.Status, auth.Error!);
            if (req.ContentLength is > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            ExchangeRequest? body;
            try { body = await req.ReadFromJsonAsync<ExchangeRequest>(JsonSerializerOptions.Web, ct); }
            catch (JsonException) { return Error(400, new("bad_request", "Send one JSON exchange action.")); }
            return body?.Action switch
            {
                "capabilities" => Results.Ok(await CapabilitiesAsync(db, access, config, now, ct)),
                "changes" => await ChangesAsync(db, access, body.Scope, body.Cursor, body.Limit, now, ct),
                "command" => FromCommand(await PracticeCommands.ExecuteAsync(db, access, body.Command, now, ct)),
                _ => Error(400, new("unknown_action", "Action is capabilities, changes or command.")),
            };
        });

        var pairings = app.MapGroup(PractiseHubV2Gate.PairingsPath);
        pairings.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(ctx);
        });
        pairings.MapGet("", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok((await db.PracticePairings.AsNoTracking().Where(p => p.RevokedAt == null).OrderBy(p => p.CreatedAt).ToListAsync(ct))
                .Select(PracticePairings.Summary)));
        pairings.MapPost("", async (PairingCreateRequest? body, AppDbContext db, CancellationToken ct) =>
        {
            var r = await PracticePairings.CreateAsync(db, body, DateTimeOffset.UtcNow, ct);
            return r.Value is { } created ? Results.Ok(created) : Error(r.Status, r.Error!);
        });
        pairings.MapPut("/{pairingId:guid}/grants", async (Guid pairingId, PairingGrantsRequest? body, AppDbContext db, CancellationToken ct) =>
        {
            var r = await PracticePairings.UpdateGrantsAsync(db, pairingId, body, ct);
            return r.Status == 200 ? Results.Ok(r.Value) : Error(r.Status, r.Error!);
        });
        pairings.MapDelete("/{pairingId:guid}", async (Guid pairingId, AppDbContext db, CancellationToken ct) =>
            await PracticePairings.RevokeAsync(db, pairingId, DateTimeOffset.UtcNow, ct) ? Results.NoContent() : Results.NotFound());
    }
}
