using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Pillars;

namespace PersonalDashboard.Api.Endpoints;

public record SpokePracticeInput(int Minutes, DateOnly? Date = null, int? HabitId = null, int? SkillGoalId = null, string? Note = null, bool AlsoLogHabit = false);
public record LadderPassInput(string TierCode, DateOnly? Date = null, string? Note = null);
public record ExerciseClassInput(string ExerciseName, string MovementBucket, string PplGroup, bool IsCompound);
public record SkillTelemetryIngestInput(
    string PillarKey,
    string SpokeKey,
    double Score,
    string? ExternalId = null,
    string? ExerciseName = null,
    int? DurationMinutes = null,
    DateOnly? RecordedOn = null,
    JsonElement? Metrics = null);

public static class PillarEndpoints
{
    public const string IngestPath = "/api/ingest/skill-telemetry";
    private const string StudioKeySecret = "studio.ingest";

    public static void MapPillarEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/pillars", async (AppDbContext db, HttpRequest req, CancellationToken ct) =>
            Results.Ok(await PillarScoringService.ComputeAllAsync(db, ClientClock.From(req).Today, ct)));

        api.MapPost("/pillars/{pillarKey}/spokes/{spokeKey}/practice", async (
            string pillarKey, string spokeKey, SpokePracticeInput body, AppDbContext db, HttpRequest req) =>
        {
            if (!PillarCatalog.IsValidSpoke(pillarKey, spokeKey))
                return Results.BadRequest(new { message = "Unknown pillar or spoke key." });
            if (body.Minutes is <= 0 or > 1440)
                return Results.BadRequest(new { message = "Minutes must be between 1 and 1440." });

            var today = ClientClock.From(req).Today;
            var date = body.Date ?? today;
            var pKey = pillarKey.Trim().ToLowerInvariant();
            var sKey = spokeKey.Trim().ToLowerInvariant();

            int? habitId = body.HabitId;
            if (habitId is null)
            {
                habitId = await db.Habits.AsNoTracking()
                    .Where(h => !h.Archived && h.PillarKey == pKey)
                    .Select(h => (int?)h.Id)
                    .FirstOrDefaultAsync();
            }

            if (body.SkillGoalId is int sgId)
            {
                var goal = await db.SkillGoals.FindAsync(sgId);
                if (goal is not null) goal.InvestedMinutes += body.Minutes;
            }

            if (body.AlsoLogHabit && habitId is int hid && HabitWrites.InRange(date, today))
            {
                await HabitWrites.AddMinutesAsync(db, hid, date, body.Minutes, null, today);
            }

            var entry = new SpokePracticeLog
            {
                PillarKey = pKey,
                SpokeKey = sKey,
                HabitId = habitId,
                SkillGoalId = body.SkillGoalId,
                Date = date,
                Minutes = body.Minutes,
                Note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim(),
                LoggedAt = DateTimeOffset.UtcNow,
            };
            db.SpokePracticeLogs.Add(entry);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                entry.Id, entry.PillarKey, entry.SpokeKey, entry.Minutes, entry.Date,
                overview = await PillarScoringService.ComputeAllAsync(db, today),
            });
        });

        api.MapPost("/pillars/ladders/pass", async (LadderPassInput body, AppDbContext db, HttpRequest req) =>
        {
            var code = body.TierCode?.Trim();
            var tier = PillarCatalog.Ladders.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.OrdinalIgnoreCase));
            if (tier is null)
                return Results.BadRequest(new { message = "Unknown ladder tierCode." });

            var today = ClientClock.From(req).Today;
            var date = body.Date ?? today;
            if (date > today)
                return Results.BadRequest(new { message = "Cannot log a ladder pass in the future." });

            var dup = await db.SkillLadderPasses.AnyAsync(p => p.TierCode == tier.Code && p.PassedOn == date);
            if (dup)
            {
                return Results.Conflict(new
                {
                    message = $"Already logged on {date:MMM d} — confirm again on a separate calendar day to lock this tier.",
                });
            }

            var pass = new SkillLadderPass
            {
                PillarKey = tier.PillarKey,
                SpokeKey = tier.SpokeKey,
                TierCode = tier.Code,
                PassedOn = date,
                Note = string.IsNullOrWhiteSpace(body.Note) ? null : body.Note.Trim(),
                RecordedAt = DateTimeOffset.UtcNow,
            };
            db.SkillLadderPasses.Add(pass);
            await db.SaveChangesAsync();

            var distinctDays = await db.SkillLadderPasses
                .Where(p => p.TierCode == tier.Code)
                .Select(p => p.PassedOn)
                .Distinct()
                .CountAsync();

            return Results.Ok(new
            {
                pass.Id, pass.TierCode, pass.PassedOn,
                status = distinctDays >= 2 ? "locked" : "provisional",
                distinctDays,
                overview = await PillarScoringService.ComputeAllAsync(db, today),
            });
        });

        api.MapDelete("/pillars/ladders/pass/{id:long}", async (long id, AppDbContext db, HttpRequest req) =>
        {
            var row = await db.SkillLadderPasses.FindAsync(id);
            if (row is null) return Results.NotFound();
            db.SkillLadderPasses.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(await PillarScoringService.ComputeAllAsync(db, ClientClock.From(req).Today));
        });

        api.MapGet("/pillars/exercise-classifications", async (AppDbContext db) =>
            await db.ExerciseClassifications.AsNoTracking().OrderBy(e => e.NormalizedName).ToListAsync());

        api.MapPut("/pillars/exercise-classifications", async (ExerciseClassInput body, AppDbContext db) =>
        {
            var norm = ExerciseClassifier.NormalizeName(body.ExerciseName);
            if (norm.Length == 0) return Results.BadRequest(new { message = "ExerciseName required." });
            var row = await db.ExerciseClassifications.FirstOrDefaultAsync(e => e.NormalizedName == norm);
            if (row is null)
            {
                row = new ExerciseClassification { NormalizedName = norm };
                db.ExerciseClassifications.Add(row);
            }
            row.MovementBucket = body.MovementBucket.Trim().ToLowerInvariant();
            row.PplGroup = body.PplGroup.Trim().ToLowerInvariant();
            row.IsCompound = body.IsCompound;
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(row);
        });

        // --- Studio Rig ingest key management ---
        api.MapGet("/connections/studio", async (AppDbContext db) =>
        {
            var hasKey = await db.AppSecrets.AnyAsync(s => s.Key == StudioKeySecret);
            var count = await db.SkillTelemetryRecords.CountAsync();
            var last = await db.SkillTelemetryRecords.OrderByDescending(r => r.RecordedAt)
                .Select(r => (DateTimeOffset?)r.RecordedAt).FirstOrDefaultAsync();
            return Results.Ok(new { hasKey, records = count, lastReceivedAt = last, path = IngestPath });
        });

        api.MapPost("/connections/studio/key", async (AppDbContext db) =>
        {
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var hash = HashKey(key);
            var existing = await db.AppSecrets.FirstOrDefaultAsync(s => s.Key == StudioKeySecret);
            if (existing is null) db.AppSecrets.Add(new AppSecret { Key = StudioKeySecret, Value = hash });
            else existing.Value = hash;
            await db.SaveChangesAsync();
            return Results.Ok(new { key, path = IngestPath });
        });

        api.MapDelete("/connections/studio/key", async (AppDbContext db) =>
        {
            var existing = await db.AppSecrets.FirstOrDefaultAsync(s => s.Key == StudioKeySecret);
            if (existing is not null) { db.AppSecrets.Remove(existing); await db.SaveChangesAsync(); }
            return Results.NoContent();
        });
    }

    /// <summary>Track B Studio Rig telemetry ingest endpoint (mapped directly on app, verified by its own key).</summary>
    public static void MapStudioIngest(WebApplication app)
    {
        app.MapPost(IngestPath, async (HttpRequest req, AppDbContext db) =>
        {
            var stored = await db.AppSecrets.AsNoTracking().Where(s => s.Key == StudioKeySecret).Select(s => s.Value).FirstOrDefaultAsync();
            var auth = req.Headers.Authorization.ToString();
            var given = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : req.Headers["X-Ingest-Key"].ToString();
            if (stored is null || given.Length == 0
                || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(HashKey(given)), Encoding.ASCII.GetBytes(stored)))
                return Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            SkillTelemetryIngestInput? body;
            try { body = await req.ReadFromJsonAsync<SkillTelemetryIngestInput>(); }
            catch { return Results.BadRequest(new { message = "Invalid JSON payload." }); }

            if (body is null || !PillarCatalog.IsValidSpoke(body.PillarKey, body.SpokeKey))
                return Results.BadRequest(new { message = "Valid pillarKey and spokeKey are required." });

            var today = ClientClock.From(req).Today;
            var date = body.RecordedOn ?? today;
            var pKey = body.PillarKey.Trim().ToLowerInvariant();
            var sKey = body.SpokeKey.Trim().ToLowerInvariant();
            var score = Math.Round(Math.Clamp(body.Score, 0, 8.5), 2);
            var extId = string.IsNullOrWhiteSpace(body.ExternalId) ? null : body.ExternalId.Trim();

            var result = await UpsertTelemetryAsync(db, pKey, sKey, score, extId, body.ExerciseName,
                body.DurationMinutes, body.Metrics?.GetRawText(), date, today);
            return Results.Ok(result);
        });
    }

    public static async Task<SkillTelemetryRecord> UpsertTelemetryAsync(
        AppDbContext db, string pillarKey, string spokeKey, double score,
        string? externalId, string? exerciseName, int? durationMinutes,
        string? metricsJson, DateOnly recordedOn, DateOnly today)
    {
        SkillTelemetryRecord? row = null;
        if (externalId is not null)
        {
            row = await db.SkillTelemetryRecords.FirstOrDefaultAsync(
                r => r.Source == SourceKind.StudioRig && r.ExternalId == externalId);
        }

        var isNew = row is null;
        if (row is null)
        {
            row = new SkillTelemetryRecord
            {
                Source = SourceKind.StudioRig,
                ExternalId = externalId,
                PillarKey = pillarKey,
                SpokeKey = spokeKey,
            };
            db.SkillTelemetryRecords.Add(row);
        }

        row.PillarKey = pillarKey;
        row.SpokeKey = spokeKey;
        row.Score = Math.Round(Math.Clamp(score, 0, 8.5), 2);
        row.ExerciseName = exerciseName?.Trim();
        row.DurationMinutes = durationMinutes;
        row.MetricsJson = metricsJson;
        row.RecordedOn = recordedOn;
        row.RecordedAt = DateTimeOffset.UtcNow;

        if (isNew && durationMinutes is > 0)
        {
            var habitId = await db.Habits.AsNoTracking()
                .Where(h => !h.Archived && h.PillarKey == pillarKey)
                .Select(h => (int?)h.Id)
                .FirstOrDefaultAsync();
            db.SpokePracticeLogs.Add(new SpokePracticeLog
            {
                PillarKey = pillarKey,
                SpokeKey = spokeKey,
                HabitId = habitId,
                Date = recordedOn,
                Minutes = durationMinutes.Value,
                Note = exerciseName,
                LoggedAt = DateTimeOffset.UtcNow,
            });
            if (habitId is int hid && HabitWrites.InRange(recordedOn, today))
            {
                var reqId = externalId is not null ? WorkoutStore.RequestId(SourceKind.StudioRig, externalId) : (Guid?)null;
                await HabitWrites.AddMinutesAsync(db, hid, recordedOn, durationMinutes.Value, reqId, today);
            }
        }

        await db.SaveChangesAsync();
        return row;
    }

    private static string HashKey(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pd-studio-ingest::" + key)));
}
