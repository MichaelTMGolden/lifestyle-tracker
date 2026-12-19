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
    string? Notes = null,
    int? Revision = null);

/// <summary>
/// 30-Song Vault + Strict 2-Slot Active Anvil + 6-Song Band Campaign endpoints
/// powered by deterministic LyricAnalyzer and optional ANTHROPIC_API_KEY critique.
/// </summary>
public static class SongAnvilEndpoints
{
    public const int AnvilCap = 2;
    public const int VaultCap = 30;
    public const int CampaignCap = 6;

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
            if (conflict) return Results.Conflict(new { message = error, refreshRequired = error == RefreshRequired });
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
            if (song.Uid is Guid uid)
            {
                // Shared copies learn the song is gone.
                var (owner, _) = await PersonalDashboard.Api.PractiseHubV2.PracticeOwner.ResolveAsync(db);
                PersonalDashboard.Api.PractiseHubV2.PracticeChangeFeed.Emit(db, owner, "songs", "song", uid, song.Revision + 1, null, DateTimeOffset.UtcNow, removed: true);
            }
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

        song.Uid = Guid.NewGuid();
        song.Revision = 1;
        db.SongProjects.Add(song);
        await db.SaveChangesAsync();
        await RecordRevisionAsync(db, song, now);
        return (song, null, false);
    }

    public static async Task<(SongProject? Song, string? Error, bool Conflict)> UpdateAsync(AppDbContext db, int id, SongUpdateInput body)
    {
        var song = await db.SongProjects.FindAsync(id);
        if (song is null) return (null, null, false);
        // Shared songs use expected-revision edits: a stale editor, or an older one that sends no
        // revision for a song Practise Hub has edited, reloads instead of overwriting.
        if (body.Revision is int expected && expected != song.Revision) return (null, RefreshRequired, true);
        if (body.Revision is null && song.Uid is Guid shared
            && await db.PracticeSongRevisions.AnyAsync(r => r.SongUid == shared && r.Origin == "v2"))
            return (null, RefreshRequired, true);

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

        song.Uid ??= Guid.NewGuid();
        song.Revision = Math.Max(1, song.Revision) + 1;
        await db.SaveChangesAsync();
        await RecordRevisionAsync(db, song, song.UpdatedAt);
        return (song, null, false);
    }

    public const string RefreshRequired = "This song changed in Practise Hub. Reload it before editing.";

    static async Task RecordRevisionAsync(AppDbContext db, SongProject song, DateTimeOffset now)
    {
        var (owner, _) = await PersonalDashboard.Api.PractiseHubV2.PracticeOwner.ResolveAsync(db);
        PersonalDashboard.Api.PractiseHubV2.PracticeCommands.RecordSong(db, owner, song, "anvil", null, now);
        await db.SaveChangesAsync();
    }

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
            uid = s.Uid,
            s.Revision,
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
