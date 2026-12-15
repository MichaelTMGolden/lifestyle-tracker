using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.Endpoints;

public record PractiseSessionInput(
    string? ExternalId,
    string? Instrument,
    string? Area,
    string? Activity,
    string? Kind,
    string? Name,
    string? Label,
    double? Value,
    string? Unit,
    bool? HigherIsBetter,
    string? Display,
    JsonElement? Metrics,
    int? DurationMinutes,
    DateOnly? RecordedOn,
    DateTimeOffset? RecordedAt);
public record PractiseIngestInput(List<PractiseSessionInput>? Sessions, JsonElement? Ghost = null);
internal record GhostSharing(bool Enabled);
public record PractiseHabits(int? Voice, int? Guitar, int? Writing = null);
public record PractiseRejected(string? ExternalId, string Reason);
/// <param name="AlreadyCounted">Writing sessions whose minutes an overlapping watch workout had already added to the habit.</param>
public record PractiseIngestResult(int Created, int Updated, int MinutesAdded, int NotAddedToHabit, List<PractiseRejected> Rejected, int AlreadyCounted = 0);

/// <summary>
/// Practice sessions pushed from the Practise Hub desktop app (voice, guitar and writing).
/// Each one is stored with its own score; its minutes go to the Singing, Guitar or
/// Writing habit. The scores aren't used by any other dashboard number yet.
/// </summary>
public static class PractiseHubEndpoints
{
    public const string IngestPath = "/api/ingest/practise-hub";
    /// <summary>Two-way SongAnvil sync for the desktop app, behind the same ingest key.</summary>
    public const string SongsPath = IngestPath + "/songs";
    internal const string IngestKeySecret = "practisehub.ingest";
    const string HabitsKey = "practisehub.habits";
    const string SourceName = "Practise Hub";
    public const int MaxSessions = 500;
    const long MaxIngestBytes = 2 * 1024 * 1024;
    const int MaxMetricsChars = 4000;

    static readonly Regex IdPattern = new("^[A-Za-z0-9._:-]{1,80}$", RegexOptions.Compiled);
    static readonly Regex AreaPattern = new("^[a-z_]{1,40}$", RegexOptions.Compiled);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/connections/practise-hub", async (AppDbContext db, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var ghost = await GhostPractice.StatusAsync(db, ct);
            var src = await db.DataSources.AsNoTracking().FirstOrDefaultAsync(s => s.Kind == SourceKind.PractiseHub);
            return new
            {
                ghostEnabled = ghost.Enabled,
                ghostReceivedAt = ghost.ReceivedAt,
                hasKey = await db.AppSecrets.AnyAsync(s => s.Key == IngestKeySecret),
                lastReceivedAt = src?.LastSyncedAt,
                sessions = await db.PractiseSessions.CountAsync(),
                path = IngestPath,
                habits = await ResolvedHabitsAsync(db),
            };
        });

        api.MapPut("/connections/practise-hub/ghost", async (GhostSharing change, AppDbContext db,
            HttpRequest req, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APP_PASSWORD")) ||
                req.Headers["X-Dashboard-Action"] != "1") return Results.StatusCode(403);
            try
            {
                await GhostPractice.SetEnabledAsync(db, change.Enabled, ct);
                return Results.NoContent();
            }
            catch (GhostPracticeException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        // A new key, shown this once; only its hash is kept. Replaces any old key.
        api.MapPost("/connections/practise-hub/key", async (AppDbContext db) =>
        {
            var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            await ReplaceKeyAsync(db, Hash(key));
            return Results.Ok(new { key, path = IngestPath });
        });

        api.MapDelete("/connections/practise-hub/key", async (AppDbContext db) =>
        {
            await ReplaceKeyAsync(db, null);
            return Results.NoContent();
        });

        // Which habit voice / guitar / writing minutes go to (null = pick by name: "Sing…"/"Voice…", "Guitar…", "Writing…"/"Lyrics…").
        api.MapPut("/connections/practise-hub/habits", async (PractiseHabits body, AppDbContext db) =>
        {
            var ids = new[] { body.Voice, body.Guitar, body.Writing }.OfType<int>().Distinct().ToList();
            var known = await db.Habits.Where(h => ids.Contains(h.Id) && !h.Archived).Select(h => h.Id).ToListAsync();
            if (known.Count != ids.Count) return Results.BadRequest(new { message = "unknown habit" });
            await SetSecretAsync(db, HabitsKey, JsonSerializer.Serialize(body));
            return Results.Ok(await ResolvedHabitsAsync(db));
        });

        // How one instrument is going: time per week and skill area, score trends, recent bests.
        api.MapGet("/practise-hub/progress", async (AppDbContext db, HttpRequest req, string instrument = "voice") =>
        {
            if (!PractiseProgress.AreasFor.ContainsKey(instrument)) return Results.BadRequest(new { message = "instrument must be voice, guitar or writing" });
            var rows = await db.PractiseSessions.AsNoTracking()
                .Where(s => s.Instrument == instrument)
                .Select(s => new PractiseSession
                {
                    Id = s.Id, ExternalId = s.ExternalId, Instrument = s.Instrument, Area = s.Area, Activity = s.Activity,
                    Kind = s.Kind, Name = s.Name, Label = s.Label, Value = s.Value, Unit = s.Unit,
                    HigherIsBetter = s.HigherIsBetter, Display = s.Display, DurationMinutes = s.DurationMinutes,
                    RecordedOn = s.RecordedOn, RecordedAt = s.RecordedAt, ReceivedAt = s.ReceivedAt, HabitId = s.HabitId,
                })
                .ToListAsync();
            return Results.Ok(PractiseProgress.Build(instrument, rows, ClientClock.From(req).Today));
        });

        // Recent sessions, newest first (for the screens that will use them).
        api.MapGet("/practise-hub/sessions", async (AppDbContext db, HttpRequest req, int days = 30) =>
        {
            var since = ClientClock.From(req).Today.AddDays(-Math.Clamp(days, 1, 400) + 1);
            return await db.PractiseSessions.AsNoTracking().Where(s => s.RecordedOn >= since)
                .OrderByDescending(s => s.RecordedAt)
                .Select(s => new
                {
                    s.ExternalId, s.Instrument, s.Area, s.Activity, s.Kind, s.Name, s.Label, s.Value, s.Unit,
                    s.HigherIsBetter, s.Display, s.DurationMinutes, s.RecordedOn, s.RecordedAt, s.HabitId,
                })
                .ToListAsync();
        });
    }

    /// <summary>Uploads from the desktop app. Mapped on the app (outside the password gate) and checks its own key.</summary>
    internal static void MapIngest(WebApplication app)
    {
        app.MapGet(SongsPath, SongsGetAsync);
        app.MapPost(SongsPath, SongsPostAsync);
        app.MapPost(IngestPath, async (HttpRequest req, AppDbContext db) =>
        {
            req.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (await AuthorizedKeyHashAsync(req, db) is not string stored) return Unauthorized();
            if (req.ContentLength is > MaxIngestBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

            PractiseIngestInput? body;
            try { body = await req.ReadFromJsonAsync<PractiseIngestInput>(); }
            catch (JsonException) { return Results.BadRequest(new { message = "Send JSON: {\"sessions\": [...]}." }); }
            if (body?.Sessions is not { } sessions) return Results.BadRequest(new { message = "Send JSON: {\"sessions\": [...]}." });
            if (sessions.Count > MaxSessions)
                return Results.Json(new { message = $"Too many sessions in one upload (over {MaxSessions})." }, statusCode: StatusCodes.Status413PayloadTooLarge);

            // A context exchange never records a session or updates the session sync timestamp.
            if (body.Ghost is JsonElement raw)
            {
                if (sessions.Count != 0 || raw.GetRawText().Length > 48_000)
                    return Results.BadRequest(new { error = "Send Ghost context separately from sessions." });
                try
                {
                    if (raw.Deserialize<GhostExchange>(JsonSerializerOptions.Web) is not { } exchange)
                        return Results.BadRequest(new { error = "Missing Ghost context." });
                    var ghost = await GhostPractice.ExchangeAsync(db, ClientClock.From(req).Today, exchange,
                        stored, req.HttpContext.RequestAborted);
                    return Results.Ok(new { ghost });
                }
                catch (JsonException) { return Results.BadRequest(new { error = "Check your practice context." }); }
                catch (GhostPracticeException ex) { return Results.BadRequest(new { error = ex.Message }); }
            }

            // The uploader's own "today" when it says its time zone; otherwise each session's own clock.
            DateOnly? clientToday = int.TryParse(req.Headers["X-Tz-Offset"].FirstOrDefault(), out _) ? ClientClock.From(req).Today : null;
            var result = await IngestAsync(db, sessions, clientToday, DateTimeOffset.UtcNow);
            return Results.Ok(result);
        });
    }

    /// <summary>
    /// The stored key hash when the request carries the Practise Hub ingest key
    /// (Bearer or X-Ingest-Key), compared in fixed time; null otherwise. Every
    /// route under <see cref="IngestPath"/> authenticates through this one check.
    /// </summary>
    internal static async Task<string?> AuthorizedKeyHashAsync(HttpRequest req, AppDbContext db)
    {
        var stored = await db.AppSecrets.AsNoTracking().Where(s => s.Key == IngestKeySecret).Select(s => s.Value).FirstOrDefaultAsync();
        var auth = req.Headers.Authorization.ToString();
        var given = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : req.Headers["X-Ingest-Key"].ToString();
        if (stored is null || given.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(given)), Encoding.ASCII.GetBytes(stored)))
            return null;
        return stored;
    }

    static IResult Unauthorized() => Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

    /// <summary>GET the server's songs for the desktop app to pull.</summary>
    internal static async Task<IResult> SongsGetAsync(HttpRequest req, AppDbContext db)
    {
        req.HttpContext.Response.Headers.CacheControl = "private, no-store";
        if (await AuthorizedKeyHashAsync(req, db) is null) return Unauthorized();
        return Results.Ok(await SongAnvilEndpoints.SyncSnapshotAsync(db, DateTimeOffset.UtcNow));
    }

    /// <summary>POST a batch of songs (last write wins on updatedAt); answers per row plus the server's songs.</summary>
    internal static async Task<IResult> SongsPostAsync(HttpRequest req, AppDbContext db)
    {
        req.HttpContext.Response.Headers.CacheControl = "private, no-store";
        if (await AuthorizedKeyHashAsync(req, db) is null) return Unauthorized();
        if (req.ContentLength is > SongAnvilEndpoints.MaxSyncBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        SongSyncBatch? body;
        try { body = await req.ReadFromJsonAsync<SongSyncBatch>(); }
        catch (JsonException) { return Results.BadRequest(new { message = "Send JSON: {\"songs\": [...]}." }); }
        if (body?.Songs is not { } songs) return Results.BadRequest(new { message = "Send JSON: {\"songs\": [...]}." });
        if (songs.Count > SongAnvilEndpoints.MaxSyncSongs)
            return Results.Json(new { message = $"Too many songs in one upload (over {SongAnvilEndpoints.MaxSyncSongs})." }, statusCode: StatusCodes.Status413PayloadTooLarge);
        return Results.Ok(await SongAnvilEndpoints.SyncAsync(db, songs, DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Store sessions (insert or refresh by external id) and add each one's minutes to its
    /// habit exactly once. A session whose minutes didn't land yet (its day looked like
    /// tomorrow, or the save failed after the minutes went in) is tried again on resend;
    /// the per-session request id makes that safe.
    /// </summary>
    /// <param name="clientToday">The uploader's local today, when it sent its time zone; else each session's own offset decides.</param>
    public static async Task<PractiseIngestResult> IngestAsync(AppDbContext db, IReadOnlyList<PractiseSessionInput> sessions, DateOnly? clientToday, DateTimeOffset now)
    {
        var rejected = new List<PractiseRejected>();
        int created = 0, updated = 0, minutes = 0, notAdded = 0, alreadyCounted = 0;
        var habits = await ResolvedHabitsAsync(db);
        var source = await WorkoutStore.SourceAsync(db, SourceKind.PractiseHub, SourceName);

        foreach (var s in sessions)
        {
            if (Validate(s) is string problem) { rejected.Add(new(s.ExternalId, problem)); continue; }
            var instrument = s.Instrument!.Trim().ToLowerInvariant();
            var recordedAt = s.RecordedAt!.Value;
            var row = await db.PractiseSessions.FirstOrDefaultAsync(x => x.ExternalId == s.ExternalId);
            var isNew = row is null;
            row ??= new PractiseSession { ExternalId = s.ExternalId!, Instrument = instrument, Area = s.Area!, Activity = s.Activity! };
            row.Instrument = instrument;
            row.Area = s.Area!;
            row.Activity = s.Activity!.Trim();
            row.Kind = s.Kind is "bench" ? "bench" : "session";
            row.Name = Clip(s.Name, 120);
            row.Label = Clip(s.Label, 160);
            row.Value = s.Value is double v && double.IsFinite(v) ? v : null;
            row.Unit = Clip(s.Unit, 40);
            row.HigherIsBetter = s.HigherIsBetter;
            row.Display = Clip(s.Display, 40);
            row.MetricsJson = s.Metrics is { ValueKind: JsonValueKind.Object } m ? m.GetRawText() : null;
            row.DurationMinutes = s.DurationMinutes ?? 0;
            // The local day comes from the timestamp as sent; Postgres stores the moment in UTC.
            row.RecordedOn = s.RecordedOn ?? WorkoutStore.OwnDay(recordedAt);
            row.RecordedAt = recordedAt.ToUniversalTime();
            row.ReceivedAt = now;

            if (isNew) { db.PractiseSessions.Add(row); created++; }
            else updated++;

            var habitId = instrument switch { "voice" => habits.Voice, "writing" => habits.Writing, _ => habits.Guitar };
            // A watch workout (Garmin "Writing") over the same window already added these minutes:
            // keep the session, add nothing. Checked again on every resend while the session is unlinked.
            if (row.HabitId is null && row.DurationMinutes > 0 && instrument == "writing"
                && await WorkoutStore.CreditedWritingWorkoutOverlapsAsync(db, row.RecordedAt.AddMinutes(-row.DurationMinutes), row.RecordedAt))
            {
                alreadyCounted++;
            }
            else if (row.HabitId is null && row.DurationMinutes > 0)
            {
                var today = clientToday ?? SessionToday(recordedAt, row.RecordedOn, now);
                var outcome = habitId is int id
                    ? await HabitWrites.AddMinutesAsync(db, id, row.RecordedOn, row.DurationMinutes, WorkoutStore.RequestId(SourceKind.PractiseHub, row.ExternalId), today)
                    : HabitWrites.Outcome.NotFound;
                if (outcome == HabitWrites.Outcome.Applied && habitId is int appliedHabitId)
                {
                    row.HabitId = appliedHabitId;
                    minutes += row.DurationMinutes;
                    var focusedGoal = await db.SkillGoals.FirstOrDefaultAsync(
                        g => g.HabitId == appliedHabitId && g.Placement == "focus" && g.DoneOn == null);
                    if (focusedGoal is not null) focusedGoal.InvestedMinutes += row.DurationMinutes;
                    db.FocusSessions.Add(new FocusSession
                    {
                        HabitId = appliedHabitId,
                        SkillGoalId = focusedGoal?.Id,
                        GoalTitle = focusedGoal?.Title,
                        StartedAt = row.RecordedAt.AddMinutes(-row.DurationMinutes),
                        EndedAt = row.RecordedAt,
                        Minutes = row.DurationMinutes,
                    });
                }
                // Added by an earlier upload whose session save didn't finish: just link it.
                else if (outcome == HabitWrites.Outcome.Duplicate) row.HabitId = habitId;
                else notAdded++;
            }
            await db.SaveChangesAsync();
        }

        source.LastSyncedAt = now;
        await db.SaveChangesAsync();
        return new PractiseIngestResult(created, updated, minutes, notAdded, rejected, alreadyCounted);
    }

    /// <summary>
    /// "Today" for a session when the uploader didn't say its time zone: by the timestamp's
    /// own offset, and never earlier than the session's stated day when that's at most one day
    /// ahead (a UTC timestamp from a zone east of UTC can already be on the next local day).
    /// </summary>
    internal static DateOnly SessionToday(DateTimeOffset recordedAt, DateOnly recordedOn, DateTimeOffset now)
    {
        var byOffset = WorkoutStore.OwnDay(now.ToOffset(recordedAt.Offset));
        return recordedOn > byOffset && recordedOn <= byOffset.AddDays(1) ? recordedOn : byOffset;
    }

    static string? Validate(PractiseSessionInput s)
    {
        if (s.ExternalId is null || !IdPattern.IsMatch(s.ExternalId)) return "externalId: 1-80 letters, digits or . _ : -";
        if (s.Instrument?.Trim().ToLowerInvariant() is not ("voice" or "guitar" or "writing")) return "instrument: voice, guitar or writing";
        if (s.Area is null || !AreaPattern.IsMatch(s.Area)) return "area: 1-40 lowercase letters or _";
        if (string.IsNullOrWhiteSpace(s.Activity) || s.Activity.Trim().Length > 80) return "activity: 1-80 characters";
        if (s.RecordedAt is null) return "recordedAt is required";
        if (s.DurationMinutes is < 0 or > 600) return "durationMinutes: 0-600";
        if (s.Metrics is { ValueKind: JsonValueKind.Object } m && m.GetRawText().Length > MaxMetricsChars) return $"metrics: at most {MaxMetricsChars} characters";
        return null;
    }

    static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    /// <summary>The chosen habits, or ones picked by name when not chosen (or archived since).</summary>
    public static async Task<PractiseHabits> ResolvedHabitsAsync(AppDbContext db)
    {
        PractiseHabits chosen = new(null, null, null);
        var raw = await db.AppSecrets.AsNoTracking().Where(s => s.Key == HabitsKey).Select(s => s.Value).FirstOrDefaultAsync();
        if (raw is not null) try { chosen = JsonSerializer.Deserialize<PractiseHabits>(raw) ?? chosen; } catch (JsonException) { }
        var active = await db.Habits.AsNoTracking().Where(h => !h.Archived).OrderBy(h => h.Id).Select(h => new { h.Id, h.Name }).ToListAsync();
        int? Pick(int? id, params string[] names) =>
            id is int i && active.Any(h => h.Id == i) ? i
            : active.FirstOrDefault(h => names.Any(n => Regex.IsMatch(h.Name, $@"\b{n}\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))?.Id;
        return new PractiseHabits(Pick(chosen.Voice, "sing", "singing", "voice", "vocals?"), Pick(chosen.Guitar, "guitars?"),
            Pick(chosen.Writing, "writ(e|ing)", "lyrics?", "songwriting"));
    }

    internal static async Task ReplaceKeyAsync(AppDbContext db, string? hash)
    {
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        if (await db.AppSecrets.FindAsync(GhostPractice.StateKey) is { } state) db.AppSecrets.Remove(state);
        if (hash != null) await SetSecretAsync(db, IngestKeySecret, hash);
        else
        {
            if (await db.AppSecrets.FindAsync(IngestKeySecret) is { } key) db.AppSecrets.Remove(key);
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
    }

    internal static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pd-practise-hub::" + key)));

    static async Task SetSecretAsync(AppDbContext db, string key, string value)
    {
        var row = await db.AppSecrets.FirstOrDefaultAsync(s => s.Key == key);
        if (row is null) db.AppSecrets.Add(new AppSecret { Key = key, Value = value }); else row.Value = value;
        await db.SaveChangesAsync();
    }
}
