using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Writing;

namespace PersonalDashboard.Api.Endpoints;

public record SongCreateInput(
    string Title,
    string? Stage = null,
    bool InAnvil = false,
    bool InCampaign = false,
    string? CentralLine = null,
    string? CurrentLyricsText = null,
    string? Notes = null);

public record SongUpdateInput(
    string? Title = null,
    string? Stage = null,
    bool? InAnvil = null,
    bool? InCampaign = null,
    bool? BandLocked = null,
    string? CentralLine = null,
    string? CurrentLyricsText = null,
    string? Notes = null);

/// <summary>
/// One song from the Practise Hub desktop app. Id = the server's id once known; ClientId = the
/// app's own id (echoed back, and used to match a resent create). Null fields keep the stored value.
/// </summary>
public record SongSyncInput(
    int? Id = null,
    string? ClientId = null,
    string? Title = null,
    string? Stage = null,
    bool? InAnvil = null,
    bool? InCampaign = null,
    bool? BandLocked = null,
    string? CentralLine = null,
    string? CurrentLyricsText = null,
    string? InitialDraftText = null,
    string? Notes = null,
    DateTimeOffset? UpdatedAt = null);

public record SongSyncBatch(List<SongSyncInput>? Songs);

public record SongSyncRow(
    int Id, string? ClientId, string Title, string Stage, bool InAnvil, bool InCampaign, bool BandLocked,
    string? CentralLine, string CurrentLyricsText, string InitialDraftText, string? Notes,
    double? DeterministicScore, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? ShippedAt);

/// <param name="Index">Position of the row in the request's songs array.</param>
/// <param name="Status">created | updated | stale (the server copy is as new or newer; take it from songs) | rejected.</param>
public record SongSyncOutcome(int Index, string? ClientId, int? Id, string Status, string? Reason = null);

public record SongSyncResult(
    DateTimeOffset ServerTime, int AnvilMax, int VaultMax, int CampaignMax,
    List<SongSyncOutcome> Results, List<SongSyncRow> Songs);

/// <summary>
/// 30-Song Vault + Strict 2-Slot Active Anvil + 6-Song Band Campaign endpoints
/// powered by deterministic LyricAnalyzer and optional ANTHROPIC_API_KEY critique.
/// </summary>
public static class SongAnvilEndpoints
{
    public const int AnvilCap = 2;
    public const int VaultCap = 30;
    public const int CampaignCap = 6;
    public const int MaxSyncSongs = 200;
    public const long MaxSyncBytes = 4 * 1024 * 1024;
    /// <summary>How far ahead of the server clock an updatedAt may be (a fast desktop clock), so one row can't win forever.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromHours(1);
    static readonly System.Text.RegularExpressions.Regex ClientIdPattern = new("^[A-Za-z0-9._:-]{1,80}$");
    static readonly string[] Stages = ["vault", "anvil", "campaign", "shipped", "archived"];

    public static void MapSongAnvilEndpoints(this IEndpointRouteBuilder app, IConfiguration cfg)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/songs", async (AppDbContext db) =>
        {
            var songs = await db.SongProjects.AsNoTracking()
                .OrderByDescending(s => s.InAnvil)
                .ThenByDescending(s => s.InCampaign)
                .ThenBy(s => s.Stage == "shipped" ? 1 : 0)
                .ThenByDescending(s => s.UpdatedAt)
                .ToListAsync();

            var rows = songs.Select(ToRow).ToList();
            return Results.Ok(new
            {
                songs = rows,
                anvilCount = songs.Count(s => s.InAnvil && s.Stage != "shipped" && s.Stage != "archived"),
                anvilMax = AnvilCap,
                vaultCount = songs.Count(s => s.Stage != "shipped" && s.Stage != "archived"),
                vaultMax = VaultCap,
                campaignCount = songs.Count(s => s.InCampaign && s.Stage != "archived"),
                campaignMax = CampaignCap,
                shippedCount = songs.Count(s => s.Stage == "shipped"),
                criticEnabled = WritingCriticService.IsEnabled(cfg),
            });
        });

        api.MapPost("/songs", async (SongCreateInput body, AppDbContext db) =>
        {
            var (song, error, conflict) = await CreateAsync(db, body);
            if (conflict) return Results.Conflict(new { message = error });
            if (error is not null) return Results.BadRequest(new { message = error });
            return Results.Created($"/api/songs/{song!.Id}", ToRow(song));
        });

        api.MapPut("/songs/{id:int}", async (int id, SongUpdateInput body, AppDbContext db) =>
        {
            var (song, error, conflict) = await UpdateAsync(db, id, body);
            if (conflict) return Results.Conflict(new { message = error });
            if (error is not null) return Results.BadRequest(new { message = error });
            if (song is null) return Results.NotFound();
            return Results.Ok(ToRow(song));
        });

        api.MapPost("/songs/{id:int}/critique", async (int id, AppDbContext db, IHttpClientFactory http) =>
        {
            var song = await db.SongProjects.FindAsync(id);
            if (song is null) return Results.NotFound();
            var analysis = LyricAnalyzer.Analyze(song.CurrentLyricsText, song.InitialDraftText, song.CentralLine);
            song.DeterministicScore = analysis.OverallBaseScore;
            song.MetricsJson = JsonSerializer.Serialize(analysis);

            var (ok, err, score, fb) = await WritingCriticService.CritiqueAsync(http, cfg, song, analysis);
            if (!ok) return Results.BadRequest(new { message = err });

            song.CriticScore = score;
            song.CriticFeedback = fb;
            song.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(ToRow(song));
        });

        api.MapDelete("/songs/{id:int}", async (int id, AppDbContext db) =>
        {
            var song = await db.SongProjects.FindAsync(id);
            if (song is null) return Results.NotFound();
            db.SongProjects.Remove(song);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    public static async Task<(SongProject? Song, string? Error, bool Conflict)> CreateAsync(AppDbContext db, SongCreateInput body)
    {
        var title = body.Title?.Trim();
        if (string.IsNullOrEmpty(title)) return (null, "Song title is required.", false);

        var stage = NormalizeStage(body.Stage, body.InAnvil, body.InCampaign);
        var inAnvil = body.InAnvil || stage == "anvil";
        if (inAnvil && stage != "shipped" && stage != "archived")
        {
            var activeAnvil = await db.SongProjects.CountAsync(s => s.InAnvil && s.Stage != "shipped" && s.Stage != "archived");
            if (activeAnvil >= AnvilCap)
                return (null, $"The Anvil holds at most {AnvilCap} active songs. Ship or bench one before moving another in.", true);
        }

        if (body.InCampaign)
        {
            var activeCamp = await db.SongProjects.CountAsync(s => s.InCampaign && s.Stage != "archived");
            if (activeCamp >= CampaignCap)
                return (null, $"Campaign cap reached ({CampaignCap} songs). Archive or drop one first.", true);
        }

        if (stage != "shipped" && stage != "archived")
        {
            var vaultTotal = await db.SongProjects.CountAsync(s => s.Stage != "shipped" && s.Stage != "archived");
            if (vaultTotal >= VaultCap)
                return (null, $"Vault cap of {VaultCap} active ideas reached. Ship or archive a song first.", true);
        }

        var lyrics = body.CurrentLyricsText ?? "";
        var now = DateTimeOffset.UtcNow;
        var song = new SongProject
        {
            Title = title,
            Stage = stage,
            InAnvil = inAnvil && stage != "shipped" && stage != "archived",
            InCampaign = body.InCampaign,
            InitialDraftText = lyrics,
            CurrentLyricsText = lyrics,
            CentralLine = string.IsNullOrWhiteSpace(body.CentralLine) ? null : body.CentralLine.Trim(),
            Notes = string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
            ShippedAt = stage == "shipped" ? now : null,
        };

        var analysis = LyricAnalyzer.Analyze(song.CurrentLyricsText, song.InitialDraftText, song.CentralLine);
        song.DeterministicScore = analysis.OverallBaseScore;
        song.MetricsJson = JsonSerializer.Serialize(analysis);

        db.SongProjects.Add(song);
        await db.SaveChangesAsync();
        return (song, null, false);
    }

    public static async Task<(SongProject? Song, string? Error, bool Conflict)> UpdateAsync(AppDbContext db, int id, SongUpdateInput body)
    {
        var song = await db.SongProjects.FindAsync(id);
        if (song is null) return (null, null, false);

        var nextStage = body.Stage is not null
            ? NormalizeStage(body.Stage, body.InAnvil ?? song.InAnvil, body.InCampaign ?? song.InCampaign)
            : song.Stage;
        var nextInAnvil = body.InAnvil ?? (body.Stage == "anvil" ? true : body.Stage is "vault" or "shipped" or "archived" ? false : song.InAnvil);
        if (nextStage is "shipped" or "archived") nextInAnvil = false;

        if (nextInAnvil && !song.InAnvil)
        {
            var activeAnvil = await db.SongProjects.CountAsync(s => s.Id != id && s.InAnvil && s.Stage != "shipped" && s.Stage != "archived");
            if (activeAnvil >= AnvilCap)
                return (null, $"Strict {AnvilCap}-slot Anvil limit reached. Finish or park an active Anvil song first.", true);
        }

        var nextInCampaign = body.InCampaign ?? song.InCampaign;
        if (nextInCampaign && !song.InCampaign && nextStage != "archived")
        {
            var campCount = await db.SongProjects.CountAsync(s => s.Id != id && s.InCampaign && s.Stage != "archived");
            if (campCount >= CampaignCap)
                return (null, $"6-Song Campaign already has {CampaignCap} slots filled.", true);
        }

        if (body.Title is not null)
        {
            var t = body.Title.Trim();
            if (t.Length == 0) return (null, "Song title cannot be blank.", false);
            song.Title = t;
        }
        if (body.CurrentLyricsText is not null)
        {
            if (string.IsNullOrWhiteSpace(song.InitialDraftText) && !string.IsNullOrWhiteSpace(body.CurrentLyricsText))
                song.InitialDraftText = body.CurrentLyricsText;
            song.CurrentLyricsText = body.CurrentLyricsText;
        }
        if (body.CentralLine is not null) song.CentralLine = string.IsNullOrWhiteSpace(body.CentralLine) ? null : body.CentralLine.Trim();
        if (body.Notes is not null) song.Notes = string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim();
        if (body.BandLocked is bool bl) song.BandLocked = bl;

        song.Stage = nextStage;
        song.InAnvil = nextInAnvil;
        song.InCampaign = nextInCampaign;
        if (nextStage == "shipped") song.ShippedAt ??= DateTimeOffset.UtcNow;
        song.UpdatedAt = DateTimeOffset.UtcNow;

        var analysis = LyricAnalyzer.Analyze(song.CurrentLyricsText, song.InitialDraftText, song.CentralLine);
        song.DeterministicScore = analysis.OverallBaseScore;
        song.MetricsJson = JsonSerializer.Serialize(analysis);

        await db.SaveChangesAsync();
        return (song, null, false);
    }

    /// <summary>Every song, for the desktop app to pull.</summary>
    public static async Task<SongSyncResult> SyncSnapshotAsync(AppDbContext db, DateTimeOffset now) =>
        new(now, AnvilCap, VaultCap, CampaignCap, [], await SyncRowsAsync(db));

    /// <summary>
    /// Two-way sync, last write wins on UpdatedAt: a row lands only when its updatedAt is newer
    /// than the stored one, and the reply carries every server song so the app can take newer
    /// copies. Cap breaks and bad rows are rejected one by one, never the whole batch. A row
    /// rejected for a cap is tried once more after the rest, so a batch that moves one song out
    /// of the Anvil and another in works in either order.
    /// </summary>
    public static async Task<SongSyncResult> SyncAsync(AppDbContext db, IReadOnlyList<SongSyncInput> songs, DateTimeOffset now)
    {
        var outcomes = new SongSyncOutcome[songs.Count];
        var retry = new List<int>();
        for (var i = 0; i < songs.Count; i++)
        {
            var (outcome, capHit) = await SyncOneAsync(db, i, songs[i], now);
            outcomes[i] = outcome;
            if (capHit) retry.Add(i);
        }
        foreach (var i in retry) outcomes[i] = (await SyncOneAsync(db, i, songs[i], now)).Outcome;
        return new(now, AnvilCap, VaultCap, CampaignCap, [.. outcomes], await SyncRowsAsync(db));
    }

    static async Task<(SongSyncOutcome Outcome, bool CapHit)> SyncOneAsync(AppDbContext db, int index, SongSyncInput s, DateTimeOffset now)
    {
        SongSyncOutcome Reject(string reason, int? id = null) => new(index, s.ClientId, id, "rejected", reason);

        if (s.UpdatedAt is not DateTimeOffset updatedAt) return (Reject("updatedAt is required"), false);
        if (updatedAt > now + MaxClockSkew) return (Reject("updatedAt is in the future; check the computer's clock"), false);
        if (s.ClientId is not null && !ClientIdPattern.IsMatch(s.ClientId)) return (Reject("clientId: 1-80 letters, digits or . _ : -"), false);
        if (s.Id is null && s.ClientId is null) return (Reject("send id (known songs) or clientId (new songs)"), false);
        var stageIn = s.Stage?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(stageIn) && !Stages.Contains(stageIn)) return (Reject("stage: vault, anvil, campaign, shipped or archived"), false);
        var title = s.Title?.Trim();
        if (title is { Length: > 200 }) return (Reject("title: at most 200 characters"), false);

        SongProject? song;
        if (s.Id is int id)
        {
            song = await db.SongProjects.FindAsync(id);
            if (song is null) return (Reject("not on the server (deleted?); send it without id to create it again", id), false);
        }
        else song = await db.SongProjects.FirstOrDefaultAsync(x => x.ClientId == s.ClientId);

        if (song is null && string.IsNullOrEmpty(title)) return (Reject("title is required for a new song"), false);
        if (song is not null && title is { Length: 0 }) return (Reject("title cannot be blank", song.Id), false);
        var stamp = updatedAt.ToUniversalTime();
        if (song is not null && stamp <= song.UpdatedAt.ToUniversalTime())
            return (new(index, s.ClientId ?? song.ClientId, song.Id, "stale"), false);

        // The row as it will be, then the caps for whatever it newly joins.
        var inAnvil = s.InAnvil ?? song?.InAnvil ?? false;
        var inCampaign = s.InCampaign ?? song?.InCampaign ?? stageIn == "campaign";
        var stage = string.IsNullOrEmpty(stageIn) ? song?.Stage ?? NormalizeStage(null, inAnvil, inCampaign) : stageIn;
        if (stage == "anvil") inAnvil = true;
        if (stage is "shipped" or "archived") inAnvil = false;

        static bool Active(string st) => st is not ("shipped" or "archived");
        var selfId = song?.Id ?? 0;
        var others = db.SongProjects.Where(x => x.Id != selfId);
        if (Active(stage) && !(song is not null && Active(song.Stage))
            && await others.CountAsync(x => x.Stage != "shipped" && x.Stage != "archived") >= VaultCap)
            return (Reject($"Vault cap of {VaultCap} active ideas reached. Ship or archive a song first.", song?.Id), true);
        if (inAnvil && Active(stage) && !(song is { InAnvil: true } && Active(song.Stage))
            && await others.CountAsync(x => x.InAnvil && x.Stage != "shipped" && x.Stage != "archived") >= AnvilCap)
            return (Reject($"The Anvil holds at most {AnvilCap} active songs. Ship or bench one before moving another in.", song?.Id), true);
        if (inCampaign && stage != "archived" && !(song is { InCampaign: true } && song.Stage != "archived")
            && await others.CountAsync(x => x.InCampaign && x.Stage != "archived") >= CampaignCap)
            return (Reject($"Campaign cap reached ({CampaignCap} songs). Archive or drop one first.", song?.Id), true);

        var created = song is null;
        if (song is null)
        {
            song = new SongProject { Title = title!, ClientId = s.ClientId, CreatedAt = now };
            db.SongProjects.Add(song);
        }
        if (!string.IsNullOrEmpty(title)) song.Title = title;
        song.Stage = stage;
        song.InAnvil = inAnvil;
        song.InCampaign = inCampaign;
        if (s.BandLocked is bool locked) song.BandLocked = locked;
        if (s.CurrentLyricsText is not null) song.CurrentLyricsText = s.CurrentLyricsText;
        if (s.InitialDraftText is not null) song.InitialDraftText = s.InitialDraftText;
        if (string.IsNullOrWhiteSpace(song.InitialDraftText) && !string.IsNullOrWhiteSpace(song.CurrentLyricsText))
            song.InitialDraftText = song.CurrentLyricsText;
        if (s.CentralLine is not null) song.CentralLine = string.IsNullOrWhiteSpace(s.CentralLine) ? null : s.CentralLine.Trim();
        // Notes may hold the app's serialized dossier JSON: stored exactly as sent (text column, no length limit).
        if (s.Notes is not null) song.Notes = string.IsNullOrWhiteSpace(s.Notes) ? null : s.Notes;
        if (stage == "shipped") song.ShippedAt ??= stamp;
        song.UpdatedAt = stamp;

        var analysis = LyricAnalyzer.Analyze(song.CurrentLyricsText, song.InitialDraftText, song.CentralLine);
        song.DeterministicScore = analysis.OverallBaseScore;
        song.MetricsJson = JsonSerializer.Serialize(analysis);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            // Most likely the same clientId created from another request at the same moment.
            db.ChangeTracker.Clear();
            return (Reject("could not save; send it again"), false);
        }
        return (new(index, song.ClientId ?? s.ClientId, song.Id, created ? "created" : "updated"), false);
    }

    static async Task<List<SongSyncRow>> SyncRowsAsync(AppDbContext db) =>
        await db.SongProjects.AsNoTracking().OrderBy(s => s.Id)
            .Select(s => new SongSyncRow(s.Id, s.ClientId, s.Title, s.Stage, s.InAnvil, s.InCampaign, s.BandLocked,
                s.CentralLine, s.CurrentLyricsText, s.InitialDraftText, s.Notes, s.DeterministicScore,
                s.CreatedAt, s.UpdatedAt, s.ShippedAt))
            .ToListAsync();

    private static string NormalizeStage(string? raw, bool inAnvil, bool inCampaign)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s is "vault" or "anvil" or "campaign" or "shipped" or "archived") return s;
        if (inAnvil) return "anvil";
        if (inCampaign) return "campaign";
        return "vault";
    }

    public static object ToRow(SongProject s)
    {
        var analysis = LyricAnalyzer.Analyze(s.CurrentLyricsText, s.InitialDraftText, s.CentralLine);
        return new
        {
            s.Id,
            s.Title,
            s.Stage,
            s.InAnvil,
            s.InCampaign,
            s.BandLocked,
            s.InitialDraftText,
            s.CurrentLyricsText,
            s.CentralLine,
            s.Notes,
            deterministicScore = analysis.OverallBaseScore,
            s.CriticScore,
            s.CriticFeedback,
            analysis,
            s.CreatedAt,
            s.UpdatedAt,
            s.ShippedAt,
        };
    }
}
