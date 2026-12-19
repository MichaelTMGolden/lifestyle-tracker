using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.PractiseHubV2;

// song.save / song.archive / song.restore. Edits are field-level with an expected revision;
// the server never takes "newest timestamp wins". Song Anvil edits share the same revision.
public static partial class PracticeCommands
{
    static readonly string[] SongStages = ["vault", "anvil", "campaign", "shipped"];
    const int MaxDossierChars = 65_536;

    internal static object SongView(SongProject s) => new
    {
        id = s.Uid, s.Revision, s.Title, s.Stage, archived = s.Stage == "archived", s.CentralLine, s.CurrentLyricsText, s.Notes, s.DossierRevision,
        dossier = s.DossierJson is null ? (JsonElement?)null : JsonDocument.Parse(s.DossierJson).RootElement.Clone(), s.UpdatedAt,
    };

    /// <summary>Record an accepted song revision and publish it to the songs scope.</summary>
    internal static void RecordSong(AppDbContext db, Guid owner, SongProject s, string origin, Guid? operationId, DateTimeOffset now)
    {
        db.PracticeSongRevisions.Add(new PracticeSongRevision
        {
            SongUid = s.Uid!.Value, SongProjectId = s.Id, Revision = s.Revision, OperationId = operationId, Origin = origin, At = now,
            SnapshotJson = Json(SongView(s)),
        });
        PracticeChangeFeed.Emit(db, owner, "songs", "song", s.Uid.Value, s.Revision, SongView(s), now);
    }

    /// <summary>
    /// Give every song an id and a first revision in the songs scope, so a fresh snapshot lists
    /// songs that existed before v2. Idempotent; runs before a songs read.
    /// </summary>
    public static async Task SeedSongsAsync(AppDbContext db, Guid owner, DateTimeOffset now, CancellationToken ct = default)
    {
        var unseeded = await db.SongProjects.Where(s => s.Uid == null || s.Revision == 0).ToListAsync(ct);
        if (unseeded.Count == 0) return;
        foreach (var s in unseeded)
        {
            s.Uid ??= Guid.NewGuid();
            s.Revision = Math.Max(1, s.Revision);
            if (s.Id == 0) continue;
            RecordSong(db, owner, s, "baseline", null, now);
        }
        await db.SaveChangesAsync(ct);
    }

    static async Task<Outcome> SongSaveAsync(Cmd c)
    {
        var p = c.Payload<SongSavePayload>();
        if (p?.Changes is null) return Outcome.Reject("changes", "required", "Name the fields that changed.");
        var f = p.Changes;
        var checks = new Checks().Text("changes.title", f.Title, 200, required: false).Text("changes.centralLine", f.CentralLine, 400, required: false)
            .Text("changes.currentLyricsText", f.CurrentLyricsText, 50_000, required: false).Text("changes.notes", f.Notes, 20_000, required: false)
            .Rule(f.Stage is null || SongStages.Contains(f.Stage), "changes.stage", "one_of", "vault, anvil, campaign or shipped (archive separately).")
            .Rule(f.Title is null || !Blank(f.Title), "changes.title", "required", "A title cannot be blank.")
            .Rule(p.Dossier is null || p.Dossier.Value.GetRawText().Length <= MaxDossierChars, "dossier", "max_length", "Dossier too large.")
            .Rule(p.Dossier is null || p.Dossier.Value.ValueKind == JsonValueKind.Object, "dossier", "type", "The dossier is an object.")
            .Text("clientId", p.ClientId, 80, required: false);
        if (checks.Result() is { } bad) return bad;
        if (!c.Access.AllowsSong(c.Id)) return Outcome.Reject("entityId", "song_not_granted", "This connection may not change that song.");

        await SeedSongsAsync(c.Db, c.Owner, c.Now, c.Ct);
        var song = await c.Db.SongProjects.FirstOrDefaultAsync(s => s.Uid == c.Id, c.Ct);
        if (song is null && p.ClientId is not null && await c.Db.SongProjects.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == p.ClientId, c.Ct) is { } mapped)
            return Outcome.Conflicted("already_exists", mapped.Revision, SongView(mapped), c.Env.Payload);
        if (c.CheckRevision(song?.Revision, () => song is null ? null : SongView(song)) is { } pre) return pre;
        if (song is { Stage: "archived" }) return Outcome.Conflicted("archived", song.Revision, SongView(song), c.Env.Payload);
        if (p.Dossier is not null && (song?.DossierRevision ?? 0) != (p.DossierBaseRevision ?? 0))
            return Outcome.Conflicted("dossier_stale", song?.Revision, song is null ? null : SongView(song), c.Env.Payload);

        if (song is null)
        {
            if (Blank(f.Title)) return Outcome.Reject("changes.title", "required", "A new song needs a title.");
            song = new SongProject
            {
                Title = f.Title!.Trim(), Uid = c.Id, Stage = f.Stage ?? "vault", ClientId = p.ClientId, CreatedAt = c.Now,
                InitialDraftText = f.CurrentLyricsText ?? "",
            };
            c.Db.SongProjects.Add(song);
        }
        if (f.Title is not null) song.Title = f.Title.Trim();
        if (f.CentralLine is not null) song.CentralLine = f.CentralLine;
        if (f.CurrentLyricsText is not null) song.CurrentLyricsText = f.CurrentLyricsText;
        if (f.Notes is not null) song.Notes = f.Notes;
        if (f.Stage is not null) song.Stage = f.Stage;
        if (p.Dossier is { } dossier)
        {
            song.DossierJson = dossier.GetRawText();
            song.DossierRevision++;
        }
        song.Revision++;
        song.UpdatedAt = c.Now;
        await c.Db.SaveChangesAsync(c.Ct); // the song row id, inside the command transaction
        RecordSong(c.Db, c.Owner, song, "v2", c.Env.OperationId, c.Now);
        return Outcome.Applied(song.Revision, c.Id);
    }

    static async Task<Outcome> SongArchiveAsync(Cmd c, bool archive)
    {
        var p = c.Payload<SongArchivePayload>() ?? new SongArchivePayload(null);
        if (new Checks().Text("reason", p.Reason, 400, required: false).Result() is { } bad) return bad;
        if (!c.Access.AllowsSong(c.Id)) return Outcome.Reject("entityId", "song_not_granted", "This connection may not change that song.");
        await SeedSongsAsync(c.Db, c.Owner, c.Now, c.Ct);
        var song = await c.Db.SongProjects.FirstOrDefaultAsync(s => s.Uid == c.Id, c.Ct);
        if (song is null) return Outcome.Reject("entityId", "not_found", "No such song.");
        if (c.CheckRevision(song.Revision, () => SongView(song)) is { } pre) return pre;
        if ((song.Stage == "archived") == archive)
            return Outcome.Conflicted(archive ? "already_archived" : "not_archived", song.Revision, SongView(song), c.Env.Payload);
        // Restore returns a song to the Vault: its stage before archiving is not recorded.
        song.Stage = archive ? "archived" : "vault";
        if (archive) song.InAnvil = false;
        song.Revision++;
        song.UpdatedAt = c.Now;
        RecordSong(c.Db, c.Owner, song, "v2", c.Env.OperationId, c.Now);
        if (archive && song.Uid is Guid archivedUid)
            await HoldPendingCandidatesForArchivedSongAsync(c.Db, c.Owner, archivedUid, c.Now, c.Ct);
        return Outcome.Applied(song.Revision, c.Id);
    }

    /// <summary>
    /// Archiving a song never drops pending candidate ideas: any candidate still awaiting audition
    /// moves into needs_review so Studio and the phone keep it recoverable.
    /// </summary>
    public static async Task HoldPendingCandidatesForArchivedSongAsync(AppDbContext db, Guid owner, Guid songUid, DateTimeOffset now, CancellationToken ct = default)
    {
        var waiting = await db.PracticeCandidates
            .Where(x => x.OwnerId == owner && x.TargetSongId == songUid && x.State == "awaiting_audition")
            .ToListAsync(ct);
        foreach (var cand in waiting)
        {
            cand.State = "needs_review";
            cand.Revision++;
            cand.UpdatedAt = now;
            PracticeChangeFeed.Emit(db, owner, "candidates", "candidate", cand.Id, cand.Revision, CandidateView(cand), now);
        }
    }
}
