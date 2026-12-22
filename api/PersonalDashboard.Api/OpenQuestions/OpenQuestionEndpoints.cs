using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.OpenQuestions;

public static class OpenQuestionEndpoints
{
    public const string WhatsAppIngestPath = "/api/ingest/whatsapp";
    private const string WhatsAppIngestKeySecret = "whatsapp.ingest";

    public static void MapOpenQuestions(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/open-questions");

        group.MapGet("", async (OpenQuestionSyncService svc, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await svc.ReadBundleAsync(null, ct));
        });

        group.MapPost("/sync", async (SyncOpenQuestionsRequest? body, OpenQuestionSyncService svc, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var result = await svc.SyncAsync(body?.FullSweep ?? false, body?.Providers, ct);
            return Results.Ok(result);
        });

        group.MapPost("/{id:int}/promote-today", async (int id, PromoteTodayRequest body, HttpRequest req, AppDbContext db, CancellationToken ct) =>
        {
            try
            {
                var receipt = await OpenQuestionPromotionService.PromoteAsync(db, id, body, ClientClock.From(req).Today, ct);
                return receipt == null ? Results.NotFound(new { error = "Question not found." }) : Results.Ok(receipt);
            }
            catch (PromotionConflictException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (DbUpdateException)
            {
                var again = await OpenQuestionPromotionService.PromoteAsync(db, id, body, ClientClock.From(req).Today, ct);
                return again == null ? Results.NotFound(new { error = "Question not found." }) : Results.Ok(again);
            }
        });

        group.MapPost("/{id:int}/promote-today/undo", async (int id, AppDbContext db, CancellationToken ct) =>
        {
            try
            {
                var receipt = await OpenQuestionPromotionService.UndoAsync(db, id, ct);
                return receipt == null ? Results.NotFound(new { error = "Nothing to undo." }) : Results.Ok(receipt);
            }
            catch (PromotionConflictException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });

        group.MapPost("/{id:int}/triage", async (int id, TriageOpenQuestionRequest body, HttpRequest req, OpenQuestionSyncService svc, CancellationToken ct) =>
        {
            var clock = ClientClock.From(req);
            try
            {
                var updated = await svc.TriageAsync(id, body, clock.Today, ct);
                return updated == null
                    ? Results.NotFound(new { error = "Question not found." })
                    : Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPost("/{id:int}/flag", async (int id, FlagOpenQuestionRequest body, OpenQuestionSyncService svc, CancellationToken ct) =>
        {
            try
            {
                var updated = await svc.FlagAsync(id, body, ct);
                return updated == null
                    ? Results.NotFound(new { error = "Question not found." })
                    : Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapDelete("/feedback/{id:int}", async (int id, OpenQuestionSyncService svc, CancellationToken ct) =>
            await svc.DeleteFeedbackAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // WhatsApp Linked-Device sidecar management under /api/connections/whatsapp
        var wa = api.MapGroup("/connections/whatsapp");

        wa.MapGet("", async (WhatsAppSidecarClient client, AppDbContext db, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var status = await client.GetStatusAsync(db, ct);
            bool hasIngestKey = await db.AppSecrets.AsNoTracking().AnyAsync(s => s.Key == WhatsAppIngestKeySecret, ct);
            return Results.Ok(new
            {
                status.Configured,
                status.Reachable,
                status.Connected,
                status.LoggedIn,
                status.Account,
                status.PushName,
                status.PairingState,
                status.QrDataUrl,
                status.PairCode,
                status.BufferedCount,
                status.LastMessageAt,
                status.LastError,
                hasIngestKey,
                ingestPath = WhatsAppIngestPath,
            });
        });

        wa.MapPost("/pair", async (WhatsAppSidecarClient client, AppDbContext db, CancellationToken ct) =>
            Results.Ok(await client.StartQrPairingAsync(db, ct)));

        wa.MapPost("/pair-phone", async (PhonePairInput body, WhatsAppSidecarClient client, AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Phone))
                return Results.BadRequest(new { error = "Enter your phone number including country code." });
            return Results.Ok(await client.PairByPhoneAsync(body.Phone.Trim(), db, ct));
        });

        wa.MapDelete("", async (WhatsAppSidecarClient client, AppDbContext db, CancellationToken ct) =>
            Results.Ok(await client.DisconnectAsync(db, ct)));

        wa.MapPost("/ingest-key", async (AppDbContext db, CancellationToken ct) =>
        {
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var hash = HashKey(key);
            var existing = await db.AppSecrets.FindAsync([WhatsAppIngestKeySecret], ct);
            if (existing == null) db.AppSecrets.Add(new AppSecret { Key = WhatsAppIngestKeySecret, Value = hash });
            else existing.Value = hash;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { key, path = WhatsAppIngestPath });
        });
    }

    public static void MapWhatsAppIngest(this IEndpointRouteBuilder app)
    {
        app.MapPost(WhatsAppIngestPath, async (
            WhatsAppIngestBatchInput? body,
            HttpRequest req,
            AppDbContext db,
            IConfiguration config,
            CancellationToken ct) =>
        {
            var provided = req.Headers.Authorization.FirstOrDefault() is { } bearer && bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? bearer["Bearer ".Length..].Trim()
                : req.Headers["X-Ingest-Key"].FirstOrDefault()?.Trim() ?? req.Headers["X-Sidecar-Token"].FirstOrDefault()?.Trim();

            if (string.IsNullOrEmpty(provided) || !await AuthorizeIngestAsync(provided, db, config, ct))
                return Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            var added = await WhatsAppSidecarClient.StoreBatchAsync(db, body?.Messages ?? [], ct);
            return Results.Ok(new { added });
        });
    }

    private static async Task<bool> AuthorizeIngestAsync(string provided, AppDbContext db, IConfiguration config, CancellationToken ct)
    {
        var sidecarToken = config["SIDECAR_TOKEN"]?.Trim();
        if (!string.IsNullOrEmpty(sidecarToken))
        {
            var a = Encoding.UTF8.GetBytes(provided);
            var b = Encoding.UTF8.GetBytes(sidecarToken);
            if (a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b))
                return true;
        }
        var storedHash = await db.AppSecrets.AsNoTracking()
            .Where(s => s.Key == WhatsAppIngestKeySecret)
            .Select(s => s.Value)
            .SingleOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(storedHash)) return false;
        var providedHash = Encoding.UTF8.GetBytes(HashKey(provided));
        var expectedHash = Encoding.UTF8.GetBytes(storedHash);
        return providedHash.Length == expectedHash.Length &&
               CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }

    private static string HashKey(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pd-whatsapp-ingest::" + key)));

    public sealed record PhonePairInput(string? Phone);
}
