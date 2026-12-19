using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.PractiseHubV2;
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
    int? Revision = null,
    bool? ResolveLegacy = null,
    JsonElement? Dossier = null,
    int? DossierBaseRevision = null);

public record SongCritiqueInput(int? ExpectedRevision = null, bool Approved = false);

public readonly record struct SongUpdateOutcome(
    SongProject? Song,
    string? Error,
    bool Conflict,
    string? Reason = null,
    SongProject? Current = null)
{
    public void Deconstruct(out SongProject? song, out string? error, out bool conflict)
    {
        song = Song;
        error = Error;
        conflict = Conflict;
    }
}

/// <summary>
/// Separates human song notes from legacy Practise Hub embedded JSON blocks
/// (e.g. &lt;!-- practise-hub-song: {...} --&gt; or ---practise-hub--- {...}).
/// Preserves both versions when an embedded lyric disagrees with the shared lyric field.
/// </summary>
public static class LegacySongSnapshot
{
    static readonly Regex HtmlCommentTag = new(@"<!--\s*practise-hub(?:-song)?\s*:\s*(?<json>\{.*?\})\s*-->",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex FenceTag = new(@"---practise-hub---\s*(?<json>\{.*\})\s*\z",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed record Parsed(
        bool HasEmbeddedTag,
        string? HumanNotes,
        string? EmbeddedLyrics,
        string? EmbeddedCentralLine,
        string? EmbeddedDossierJson);

    public static Parsed Parse(string? rawNotes)
    {
        if (string.IsNullOrWhiteSpace(rawNotes)) return new(false, null, null, null, null);
        var m = HtmlCommentTag.Match(rawNotes);
        if (!m.Success) m = FenceTag.Match(rawNotes);
        if (!m.Success) return new(false, rawNotes.Trim(), null, null, null);

        var human = (rawNotes[..m.Index] + rawNotes[(m.Index + m.Length)..]).Trim();
        var humanOrNull = human.Length == 0 ? null : human;
        try
        {
            using var doc = JsonDocument.Parse(m.Groups["json"].Value);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new(false, rawNotes.Trim(), null, null, null);

            var root = doc.RootElement;
            string? lyrics = TryString(root, "lyrics") ?? TryString(root, "currentLyricsText");
            string? central = TryString(root, "centralLine");
            string? dossierJson = null;
            if (root.TryGetProperty("dossier", out var d) && d.ValueKind == JsonValueKind.Object)
                dossierJson = d.GetRawText();
            else
            {
                var extra = new Dictionary<string, JsonElement>();
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Name is "lyrics" or "currentLyricsText" or "centralLine" or "notes" or "title") continue;
                    extra[prop.Name] = prop.Value.Clone();
                }
                if (extra.Count > 0) dossierJson = JsonSerializer.Serialize(extra, JsonSerializerOptions.Web);
            }
            return new(true, humanOrNull, lyrics, central, dossierJson);
        }
        catch (JsonException)
        {
            return new(false, rawNotes.Trim(), null, null, null);
        }
    }

    public static bool Disagrees(string? embeddedLyrics, string currentLyrics)
    {
        if (string.IsNullOrWhiteSpace(embeddedLyrics)) return false;
        return !string.Equals(NormalizeLines(embeddedLyrics), NormalizeLines(currentLyrics), StringComparison.Ordinal);
    }

    static string NormalizeLines(string s) => s.Replace("\r\n", "\n").Trim();

    static string? TryString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// 30-Song Vault + Strict 2-Slot Active Anvil + 6-Song Band Campaign endpoints
/// powered by deterministic LyricAnalyzer and optional ANTHROPIC_API_KEY critique.
/// </summary>
public static class SongAnvilEndpoints
{
    public const int AnvilCap = 2;
    public const int VaultCap = 30;
    public const int CampaignCap = 6;
    public const string RefreshRequired = "This song changed in Practise Hub. Reload it before editing.";

    public static void MapSongAnvilEndpoints(this IEndpointRouteBuilder app, IConfiguration cfg)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/songs", async (AppDbContext db) =>
        {
            var songs = await db.SongProjects.AsNoTracking()
                .OrderByDescending(s => s.InAnvil)
                .ThenByDescending(s => s.InCampaign)
                .ThenBy(s => s.Stage == "archived" ? 2 : s.Stage == "shipped" ? 1 : 0)
                .ThenByDescending(s => s.UpdatedAt)
                .ToListAsync();

            var songUids = songs.Where(s => s.Uid != null).Select(s => s.Uid!.Value).ToList();
            var pendingBySong = (await db.PracticeCandidates.AsNoTracking()
                .Where(c => c.TargetSongId != null && songUids.Contains(c.TargetSongId.Value)
                    && (c.State == "awaiting_audition" || c.State == "needs_review"))
                .ToListAsync())
                .GroupBy(c => c.TargetSongId!.Value)
                .ToDictionary(g => g.Key, g => g.Count());

            var rows = songs.Select(s => ToRow(s, s.Uid is Guid u && pendingBySong.TryGetValue(u, out var cnt) ? cnt : 0)).ToList();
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
                archivedCount = songs.Count(s => s.Stage == "archived"),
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
            var outcome = await UpdateAsync(db, id, body);
            if (outcome.Conflict)
            {
                return Results.Conflict(new
                {
                    error = outcome.Reason ?? "conflict",
                    message = outcome.Error,
                    refreshRequired = outcome.Reason == "refresh_required",
                    archived = outcome.Reason == "archived",
                    currentRevision = outcome.Current?.Revision,
                    current = outcome.Current is not null ? ToRow(outcome.Current) : null,
                    submitted = body,
                });
            }
            if (outcome.Error is not null) return Results.BadRequest(new { message = outcome.Error });
            if (outcome.Song is null) return Results.NotFound();
            return Results.Ok(ToRow(outcome.Song));
        });

        api.MapPost("/songs/{id:int}/critique", async (int id, HttpRequest req, AppDbContext db, IHttpClientFactory http) =>
        {
            var song = await db.SongProjects.FindAsync(id);
            if (song is null) return Results.NotFound();

            SongCritiqueInput? input = null;
            if (req.ContentLength is > 0 || req.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
            {
                try { input = await req.ReadFromJsonAsync<SongCritiqueInput>(JsonSerializerOptions.Web, req.HttpContext.RequestAborted); }
                catch (JsonException) { return Results.BadRequest(new { message = "Invalid critique approval payload." }); }
            }
            if (input is not { Approved: true })
                return Results.UnprocessableEntity(new { error = "approval_required", message = "Explicitly approve sending this saved draft before running AI critique." });
            if (input.ExpectedRevision is null || input.ExpectedRevision != song.Revision)
                return Results.Conflict(new { error = "stale_revision", message = "Save your latest draft first so critique runs on the exact saved revision.", currentRevision = song.Revision, current = ToRow(song) });

            var snapshotRevision = song.Revision;
            var snapshotLyrics = song.CurrentLyricsText;
            var analysis = LyricAnalyzer.Analyze(snapshotLyrics, song.InitialDraftText, song.CentralLine);

            var (ok, err, score, fb) = await WritingCriticService.CritiqueAsync(http, cfg, song, analysis);
            if (!ok) return Results.BadRequest(new { message = err });

            // Re-verify the song did not advance while external critique ran: a critic score never supersedes a newer lyric.
            await db.Entry(song).ReloadAsync();
            if (song.Revision != snapshotRevision || song.CurrentLyricsText != snapshotLyrics)
                return Results.Conflict(new { error = "stale_revision", message = "The song changed while critique was running. Your newer lyric was kept.", currentRevision = song.Revision, current = ToRow(song) });

            song.DeterministicScore = analysis.OverallBaseScore;
            song.MetricsJson = JsonSerializer.Serialize(analysis);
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
                // Shared copies learn the song is gone; any open candidates move to needs_review rather than vanishing silently.
                var (owner, _) = await PracticeOwner.ResolveAsync(db);
                await PracticeCommands.HoldPendingCandidatesForArchivedSongAsync(db, owner, uid, DateTimeOffset.UtcNow);
                PracticeChangeFeed.Emit(db, owner, "songs", "song", uid, song.Revision + 1, null, DateTimeOffset.UtcNow, removed: true);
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
        var parsedNotes = LegacySongSnapshot.Parse(body.Notes);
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
            Notes = parsedNotes.HasEmbeddedTag && !LegacySongSnapshot.Disagrees(parsedNotes.EmbeddedLyrics, lyrics)
                ? parsedNotes.HumanNotes
                : (string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim()),
            DossierJson = parsedNotes.EmbeddedDossierJson,
            DossierRevision = parsedNotes.EmbeddedDossierJson is not null ? 1 : 0,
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

    public static async Task<SongUpdateOutcome> UpdateAsync(AppDbContext db, int id, SongUpdateInput body)
    {
        var song = await db.SongProjects.FindAsync(id);
        if (song is null) return new(null, null, false);

        // Shared songs use expected-revision edits: a stale editor, or an older one that sends no
        // revision for a song Practise Hub has edited, reloads instead of overwriting.
        if (body.Revision is int expected && expected != song.Revision)
            return new(null, RefreshRequired, true, "stale_revision", song);
        if (body.Revision is null && song.Uid is Guid shared
            && await db.PracticeSongRevisions.AnyAsync(r => r.SongUid == shared && r.Origin == "v2"))
            return new(null, RefreshRequired, true, "refresh_required", song);

        // An archived song cannot be silently revived or overwritten by an ordinary edit: preserve the edit in review.
        var explicitRestore = song.Stage == "archived" && body.Stage is not null && NormalizeStage(body.Stage, false, false) != "archived"
            && body.CurrentLyricsText is null && body.Notes is null && body.CentralLine is null && body.Dossier is null;
        if (song.Stage == "archived" && !explicitRestore)
        {
            if (song.Uid is Guid archivedUid)
            {
                var (owner, _) = await PracticeOwner.ResolveAsync(db);
                db.PracticeReviews.Add(new PracticeReview
                {
                    Id = Guid.NewGuid(),
                    OwnerId = owner,
                    Kind = "archived_song_edit",
                    SubjectId = archivedUid,
                    SubjectRevision = song.Revision,
                    CreatedAt = DateTimeOffset.UtcNow,
                    DetailJson = JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
                });
                await db.SaveChangesAsync();
            }
            return new(null, "This song is archived. Your edit was preserved for review instead of reviving the song.", true, "archived", song);
        }

        if (body.Dossier is not null && (body.DossierBaseRevision ?? 0) != song.DossierRevision)
            return new(null, "The song dossier changed elsewhere. Reload before updating the dossier.", true, "dossier_stale", song);

        var wasArchived = song.Stage == "archived";
        var nextStage = body.Stage is not null
            ? NormalizeStage(body.Stage, body.InAnvil ?? song.InAnvil, body.InCampaign ?? song.InCampaign)
            : song.Stage;
        var nextInAnvil = body.InAnvil ?? (body.Stage == "anvil" ? true : body.Stage is "vault" or "shipped" or "archived" ? false : song.InAnvil);
        if (nextStage is "shipped" or "archived") nextInAnvil = false;

        if (nextInAnvil && !song.InAnvil)
        {
            var activeAnvil = await db.SongProjects.CountAsync(s => s.Id != id && s.InAnvil && s.Stage != "shipped" && s.Stage != "archived");
            if (activeAnvil >= AnvilCap)
                return new(null, $"Strict {AnvilCap}-slot Anvil limit reached. Finish or park an active Anvil song first.", true, "anvil_cap", song);
        }

        var nextInCampaign = body.InCampaign ?? song.InCampaign;
        if (nextInCampaign && !song.InCampaign && nextStage != "archived")
        {
            var campCount = await db.SongProjects.CountAsync(s => s.Id != id && s.InCampaign && s.Stage != "archived");
            if (campCount >= CampaignCap)
                return new(null, $"6-Song Campaign already has {CampaignCap} slots filled.", true, "campaign_cap", song);
        }

        // Snapshot any legacy embedded dossier before modifying Notes or Lyrics.
        var existingLegacy = LegacySongSnapshot.Parse(song.Notes);
        if (existingLegacy.HasEmbeddedTag && song.DossierJson is null && existingLegacy.EmbeddedDossierJson is not null)
        {
            song.DossierJson = existingLegacy.EmbeddedDossierJson;
            song.DossierRevision = Math.Max(1, song.DossierRevision);
        }

        if (body.Title is not null)
        {
            var t = body.Title.Trim();
            if (t.Length == 0) return new(null, "Song title cannot be blank.", false);
            song.Title = t;
        }
        if (body.CurrentLyricsText is not null)
        {
            if (string.IsNullOrWhiteSpace(song.InitialDraftText) && !string.IsNullOrWhiteSpace(body.CurrentLyricsText))
                song.InitialDraftText = body.CurrentLyricsText;
            song.CurrentLyricsText = body.CurrentLyricsText;
        }
        if (body.CentralLine is not null) song.CentralLine = string.IsNullOrWhiteSpace(body.CentralLine) ? null : body.CentralLine.Trim();

        if (body.ResolveLegacy == true)
        {
            // Explicit reconciliation: keep clean human notes (plus any edit the owner just made), retiring the embedded tag.
            var nextNotes = body.Notes is not null ? LegacySongSnapshot.Parse(body.Notes).HumanNotes : existingLegacy.HumanNotes;
            song.Notes = string.IsNullOrWhiteSpace(nextNotes) ? null : nextNotes.Trim();
        }
        else if (body.Notes is not null)
        {
            var incomingParsed = LegacySongSnapshot.Parse(body.Notes);
            if (!incomingParsed.HasEmbeddedTag && existingLegacy.HasEmbeddedTag
                && LegacySongSnapshot.Disagrees(existingLegacy.EmbeddedLyrics, song.CurrentLyricsText))
            {
                // Preserve the unresolved legacy embedded snapshot alongside updated human notes until explicitly reconciled.
                var tagMatch = Regex.Match(song.Notes ?? "", @"<!--\s*practise-hub(?:-song)?\s*:.*?-->|---practise-hub---\s*\{.*\}\s*\z",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);
                var cleanHuman = string.IsNullOrWhiteSpace(body.Notes) ? "" : body.Notes.Trim();
                song.Notes = tagMatch.Success
                    ? (cleanHuman.Length > 0 ? $"{cleanHuman}\n\n{tagMatch.Value}" : tagMatch.Value)
                    : (cleanHuman.Length == 0 ? null : cleanHuman);
            }
            else
            {
                if (incomingParsed.HasEmbeddedTag && song.DossierJson is null && incomingParsed.EmbeddedDossierJson is not null)
                {
                    song.DossierJson = incomingParsed.EmbeddedDossierJson;
                    song.DossierRevision = Math.Max(1, song.DossierRevision);
                }
                song.Notes = incomingParsed.HasEmbeddedTag && !LegacySongSnapshot.Disagrees(incomingParsed.EmbeddedLyrics, song.CurrentLyricsText)
                    ? incomingParsed.HumanNotes
                    : (string.IsNullOrWhiteSpace(body.Notes) ? null : body.Notes.Trim());
            }
        }
        else if (existingLegacy.HasEmbeddedTag && !LegacySongSnapshot.Disagrees(existingLegacy.EmbeddedLyrics, song.CurrentLyricsText))
        {
            // Embedded snapshot already agrees with CurrentLyricsText: retire the tag cleanly while keeping human notes.
            song.Notes = existingLegacy.HumanNotes;
        }

        if (body.Dossier is { ValueKind: JsonValueKind.Object } dossier)
        {
            song.DossierJson = dossier.GetRawText();
            song.DossierRevision++;
        }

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

        if (!wasArchived && nextStage == "archived" && song.Uid is Guid newlyArchivedUid)
        {
            var (owner, _) = await PracticeOwner.ResolveAsync(db);
            await PracticeCommands.HoldPendingCandidatesForArchivedSongAsync(db, owner, newlyArchivedUid, song.UpdatedAt);
            await db.SaveChangesAsync();
        }
        return new(song, null, false);
    }

    static async Task RecordRevisionAsync(AppDbContext db, SongProject song, DateTimeOffset now)
    {
        var (owner, _) = await PracticeOwner.ResolveAsync(db);
        PracticeCommands.RecordSong(db, owner, song, "anvil", null, now);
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

    public static object ToRow(SongProject s, int pendingCandidates = 0)
    {
        var analysis = LyricAnalyzer.Analyze(s.CurrentLyricsText, s.InitialDraftText, s.CentralLine);
        var legacy = LegacySongSnapshot.Parse(s.Notes);
        var hasDisagreement = legacy.HasEmbeddedTag && LegacySongSnapshot.Disagrees(legacy.EmbeddedLyrics, s.CurrentLyricsText);
        var dossierRaw = s.DossierJson ?? legacy.EmbeddedDossierJson;
        JsonElement? dossier = null;
        if (!string.IsNullOrWhiteSpace(dossierRaw))
        {
            try { dossier = JsonDocument.Parse(dossierRaw).RootElement.Clone(); }
            catch (JsonException) { }
        }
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
            humanNotes = legacy.HasEmbeddedTag ? legacy.HumanNotes : s.Notes,
            dossierRevision = s.DossierRevision > 0 ? s.DossierRevision : (dossier is not null ? 1 : 0),
            dossier,
            legacyDisagreement = hasDisagreement ? new
            {
                embeddedLyrics = legacy.EmbeddedLyrics,
                sharedLyrics = s.CurrentLyricsText,
                embeddedCentralLine = legacy.EmbeddedCentralLine,
                humanNotes = legacy.HumanNotes,
            } : null,
            pendingCandidates,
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
