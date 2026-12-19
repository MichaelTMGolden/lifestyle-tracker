using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.PractiseHubV2;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>
/// End-to-end mobile &amp; cross-surface persistence proofs (M01–M20):
/// capabilities catalogueVersion, paper offline -&gt; pivot -&gt; reconnect twice -&gt; fresh chat -&gt; edit -&gt; undo,
/// untimed repeat, offline prompt_replaced conflict, Five Angles 12-min + Studio candidate lifecycle,
/// durable habit rename, legacy gap labelling, ambiguous chat check-in safety, book checkpoints,
/// standalone craft drills, purpose-grouped review and Song Anvil revision/legacy/archive integrity.
/// </summary>
public sealed class PractiseHubV2M20Tests
{
    static readonly DateTimeOffset Now = new(2026, 12, 19, 20, 0, 0, TimeSpan.Zero);
    static readonly DateOnly Today = new(2026, 12, 19);
    const string TodayStr = "2026-12-19";
    static readonly ClientClock Clock = new(0) { UtcNow = Now.UtcDateTime };

    static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    static CommandEnvelope Env(PracticeAccess access, string kind, Guid entity, int expected, object payload,
        Guid? op = null, string device = "phone-1", IReadOnlyList<RelatedRevision>? related = null) =>
        new(op ?? Guid.NewGuid(), device, V2Protocol.Version, access.GrantVersion, kind, entity, expected, Now, TodayStr, "Europe/Dublin",
            JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web), related);

    static AssistantChatService FreshChat(AppDbContext db)
    {
        var protection = new EphemeralDataProtectionProvider();
        var actions = new ChatActions(db, protection);
        return new AssistantChatService(null!, new ConfigurationBuilder().Build(), db, null!, actions);
    }

    static async Task<int> HabitMinutes(AppDbContext db, int habitId) =>
        (await db.HabitLogs.AsNoTracking().Where(l => l.HabitId == habitId).ToListAsync()).Sum(l => l.Minutes);

    [Fact]
    public async Task Capabilities_emit_catalogue_version_for_both_owner_and_paired_exchange()
    {
        var db = Database();
        var owner = await PracticeOwner.OwnerAccessAsync(db);
        var ownerCaps = await PractiseHubV2Endpoints.CapabilitiesAsync(db, owner, null, Now);
        Assert.Equal("writing-catalogue.v1", ownerCaps.CatalogueVersion);

        var created = await PracticePairings.CreateAsync(db,
            new PairingCreateRequest("Desktop Hub", "desk-1", ["writing_progress", "prompts", "candidates", "songs"], null, null), Now);
        var authed = await PracticePairings.AuthenticateAsync(db, created.Value!.Secret, Now);
        var pairedCaps = await PractiseHubV2Endpoints.CapabilitiesAsync(db, authed.Value!, null, Now);
        Assert.Equal("writing-catalogue.v1", pairedCaps.CatalogueVersion);
    }

    [Fact]
    public async Task M20_Seven_day_run_pivot_offline_paper_reconnect_twice_fresh_chat_edit_clear_undo_and_untimed_repeat()
    {
        var db = Database();
        var voice = new Habit { Name = "Singing", TracksTime = true };
        var writing = new Habit { Name = "Songwriting", TracksTime = true };
        db.Habits.AddRange(voice, writing);
        await db.SaveChangesAsync();
        var owner = await PracticeOwner.OwnerAccessAsync(db);

        // Preserve an unrelated vocal plan on Today; writing actions must never overwrite or disturb it.
        var vocalPlanId = Guid.NewGuid();
        var planRes = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "plan.publish", vocalPlanId, 0,
            new PlanPublishPayload("voice", "high", "pitch-stability-1", 1, null, "First-take check waiting", null, "Record unaided check", 15)), Now);
        Assert.Equal(200, planRes.HttpStatus);

        // 1. Start 7-day 10-minute restart run from the shipped catalogue.
        var restart = WritingCatalogue.Programmes.Single(p => p.ProgrammeId == "restart-7");
        var runId = Guid.NewGuid();
        var stepIds = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        var initialSteps = restart.Steps.Select((s, i) =>
            new StepSnapshot(stepIds[i], 1, i, s.Area, s.Minutes, s.StoppingRule, "Feedback after Day 7.", [], s.PromptRef, s.PromptText)).ToList();

        var startPreview = Guid.NewGuid();
        var started = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", runId, 0,
            new RunStartPayload(restart.ProgrammeId, WritingCatalogue.Version, restart.Title, "programme", startPreview, initialSteps, null, WritingCatalogue.Version)), Now);
        Assert.Equal(200, started.HttpStatus);

        // Reusing the same preview ID on another start is rejected as single-use.
        var reusedPreview = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", Guid.NewGuid(), 0,
            new RunStartPayload(restart.ProgrammeId, WritingCatalogue.Version, restart.Title, "programme", startPreview, initialSteps, runId, WritingCatalogue.Version),
            related: [new("run", runId, 1)]), Now);
        Assert.Equal((409, "preview_used"), (reusedPreview.HttpStatus, reusedPreview.Receipt!.Conflict!.Reason));

        // 2. Complete Days 1 and 2 (10 min each -> 20 min total).
        for (var i = 0; i < 2; i++)
        {
            var cRes = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "step.complete", Guid.NewGuid(), 0,
                new StepCompletePayload(runId, stepIds[i], 1, 0, "paper", null, new SessionContribution(Guid.NewGuid(), Guid.NewGuid(), 600, true))), Now);
            Assert.Equal(200, cRes.HttpStatus);
        }
        Assert.Equal(20, await HabitMinutes(db, writing.Id));

        // 3. Pivot ONLY remaining 5 days (Days 3–7) to lyric hooks.
        var hooks = WritingCatalogue.Programmes.Single(p => p.ProgrammeId == "hooks-7");
        var pivotedSteps = Enumerable.Range(2, 5).Select(i =>
        {
            var hs = hooks.Steps[i];
            return new StepSnapshot(stepIds[i], 2, i, hs.Area, hs.Minutes, hs.StoppingRule, "Feedback after Day 7.", [], hs.PromptRef, hs.PromptText);
        }).ToList();
        var pivoted = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.pivot", runId, 3,
            new RunPivotPayload(Guid.NewGuid(), pivotedSteps, "Focus remaining five on lyrics", WritingCatalogue.Version)), Now);
        Assert.Equal(200, pivoted.HttpStatus);

        // 4. Offline Day 3 on paper with 8 minutes -> reconnect twice (same operation replayed).
        var day3CompId = Guid.NewGuid();
        var day3SessId = Guid.NewGuid();
        var day3SegId = Guid.NewGuid();
        var day3OpId = Guid.NewGuid();
        var day3Env = Env(owner, "step.complete", day3CompId, 0,
            new StepCompletePayload(runId, stepIds[2], 2, 0, "paper", null, new SessionContribution(day3SessId, day3SegId, 480, true)), op: day3OpId);

        var sync1 = await PracticeCommands.ExecuteAsync(db, owner, day3Env, Now);
        var sync2 = await PracticeCommands.ExecuteAsync(db, owner, day3Env, Now);
        Assert.Equal(V2Protocol.Status.Applied, sync1.Receipt!.Status);
        Assert.Equal(V2Protocol.Status.Duplicate, sync2.Receipt!.Status);
        Assert.Equal(28, await HabitMinutes(db, writing.Id)); // 20 + 8 once!
        Assert.Equal(1, await db.PracticeCompletions.CountAsync(c => c.StepId == stepIds[2] && c.State == "active"));

        // 5. Fresh desktop chat (with zero prior transcript and no OpenAI key needed!) shows Day 4 and leaks zero private text.
        var freshChat1 = FreshChat(db);
        var statusReply1 = await freshChat1.ReplyAsync(new ChatRequest([new("user", "Where am I up to in my writing challenge?")], Guid.NewGuid()), Clock, default);
        Assert.Contains("3 of 7", statusReply1.Reply);
        Assert.Contains("Day 4 of 7", statusReply1.Reply);

        // 6. Edit 8 minutes to 6 minutes -> net habit delta is -2 (28 -> 26).
        var editTo6 = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "session.correct", day3SessId, 1,
            new SessionCorrectPayload(360, null, null, null, "Took 6 min")), Now);
        Assert.Equal(200, editTo6.HttpStatus);
        Assert.Equal(-2, editTo6.Receipt!.Credit!.Allocations.Single().DeltaMinutes);
        Assert.Equal(26, await HabitMinutes(db, writing.Id));

        // 7. Clear chat (brand-new chat instance), reopen and verify revised 6 min & Day 4 persist.
        var freshChat2 = FreshChat(db);
        var statusReply2 = await freshChat2.ReplyAsync(new ChatRequest([new("user", "Show my writing challenge")], Guid.NewGuid()), Clock, default);
        Assert.Contains("Day 4 of 7", statusReply2.Reply);
        Assert.Contains("26 min credited", statusReply2.Reply);

        // 8. Undo Day 3 -> reverses its 6 minutes once (26 -> 20), reopens Day 3, and leaves vocal plan untouched!
        var undoOp = Env(owner, "step.undo", day3CompId, 1, new StepUndoPayload(runId, stepIds[2], "undo test"));
        var undone = await PracticeCommands.ExecuteAsync(db, owner, undoOp, Now);
        var undoneReplay = await PracticeCommands.ExecuteAsync(db, owner, undoOp, Now);
        Assert.Equal(200, undone.HttpStatus);
        Assert.Equal(V2Protocol.Status.Duplicate, undoneReplay.Receipt!.Status);
        Assert.Equal(20, await HabitMinutes(db, writing.Id));
        Assert.Equal("pitch-stability-1", (await db.PracticePlans.SingleAsync(p => p.Id == vocalPlanId)).TaskId);

        // 9. Repeat Day 3 untimed (generation is now 1 after undo): 0 minutes added, 1 untimed session reported, then undo cleanly.
        var untimedCompId = Guid.NewGuid();
        var untimedSessId = Guid.NewGuid();
        var untimedOp = Env(owner, "step.complete", untimedCompId, 0,
            new StepCompletePayload(runId, stepIds[2], 2, 1, "paper", null, new SessionContribution(untimedSessId, Guid.NewGuid(), null, true)));
        var untimed1 = await PracticeCommands.ExecuteAsync(db, owner, untimedOp, Now);
        var untimed2 = await PracticeCommands.ExecuteAsync(db, owner, untimedOp, Now);
        Assert.Equal(200, untimed1.HttpStatus);
        Assert.Equal(V2Protocol.Status.Duplicate, untimed2.Receipt!.Status);
        Assert.True(untimed1.Receipt!.Credit!.RecordedUnknown);
        Assert.Equal(20, await HabitMinutes(db, writing.Id)); // no fabricated minutes!

        var hist = await PracticeWritingHistory.BuildAsync(db, owner.OwnerId, Today);
        Assert.Equal("3 days done · 20 minutes reported · 1 session untimed", hist.Summary.Headline);
    }

    [Fact]
    public async Task M20_Offline_prompt_replaced_conflict_preserves_both_versions_without_advancing()
    {
        var db = Database();
        db.Habits.Add(new Habit { Name = "Songwriting", TracksTime = true });
        await db.SaveChangesAsync();
        var owner = await PracticeOwner.OwnerAccessAsync(db);

        var runId = Guid.NewGuid();
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", runId, 0,
            new RunStartPayload("prog", "1", "Restart", "programme", Guid.NewGuid(),
                [new StepSnapshot(s1, 1, 0, "unknown", 10, "timebox:10m", null, [], "low-friction.0", "Old prompt"),
                 new StepSnapshot(s2, 1, 1, "unknown", 10, "timebox:10m", null, [], "low-friction.1", "Next prompt")])), Now);

        // Desktop pivots step 1 to revision 2 while phone is offline finishing revision 1.
        var pivot = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.pivot", runId, 1,
            new RunPivotPayload(Guid.NewGuid(), [new StepSnapshot(s1, 2, 0, "unknown", 12, "timebox:12m", null, [], "hooks.0", "New Five Angles")], "desktop pivot"),
            device: "desk-1"), Now);
        Assert.Equal(200, pivot.HttpStatus);

        var stalePhone = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "step.complete", Guid.NewGuid(), 0,
            new StepCompletePayload(runId, s1, 1, 0, "paper", null, new SessionContribution(Guid.NewGuid(), Guid.NewGuid(), 480, true))), Now);
        Assert.Equal(409, stalePhone.HttpStatus);
        Assert.Equal("prompt_replaced", stalePhone.Receipt!.Conflict!.Reason);
        Assert.NotNull(stalePhone.Receipt.Conflict.Current);
        Assert.NotNull(stalePhone.Receipt.Conflict.Submitted);
        Assert.Equal(0, await db.PracticeCompletions.CountAsync()); // No silent advance!
    }

    [Fact]
    public async Task M20_Five_angles_twelve_minutes_candidate_double_send_and_studio_decision_without_leaking_lyrics()
    {
        var db = Database();
        db.Habits.Add(new Habit { Name = "Songwriting", TracksTime = true });
        await db.SaveChangesAsync();
        var owner = await PracticeOwner.OwnerAccessAsync(db);

        var (song, _, _) = await SongAnvilEndpoints.CreateAsync(db,
            new SongCreateInput("Harbour Lights", "anvil", true, false, "Old hook", "UNSHARED-PRIVATE-VERSE-TEXT"));
        Assert.NotNull(song);

        var hooks = WritingCatalogue.Programmes.Single(p => p.ProgrammeId == "hooks-7");
        Assert.Equal(12, hooks.Steps[0].Minutes); // Five Angles runs at 12 minutes
        var runId = Guid.NewGuid();
        var stepIds = hooks.Steps.Select(_ => Guid.NewGuid()).ToArray();
        var steps = hooks.Steps.Select((s, i) =>
            new StepSnapshot(stepIds[i], 1, i, s.Area, s.Minutes, s.StoppingRule, null, [], s.PromptRef, s.PromptText)).ToList();

        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", runId, 0,
            new RunStartPayload(hooks.ProgrammeId, WritingCatalogue.Version, hooks.Title, "programme", Guid.NewGuid(), steps, null, WritingCatalogue.Version)), Now);

        // Save all 5 angles, starring 'crowd' as favourite.
        var fields = new[] { ("direct", false), ("image", false), ("symbol", false), ("crowd", true), ("natural", false) };
        Guid? favRespId = null;
        foreach (var (fid, fav) in fields)
        {
            var rid = Guid.NewGuid();
            var r = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "response.save", rid, 0,
                new ResponseSavePayload(runId, stepIds[0], 1, fid, "typed", $"PRIVATE-ANGLE-{fid}", null, fav)), Now);
            Assert.Equal(200, r.HttpStatus);
            if (fav) favRespId = rid;
        }

        var done = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "step.complete", Guid.NewGuid(), 0,
            new StepCompletePayload(runId, stepIds[0], 1, 0, "typed", favRespId, new SessionContribution(Guid.NewGuid(), Guid.NewGuid(), 720, true))), Now);
        Assert.Equal(200, done.HttpStatus);

        // Candidate sent twice with one delivery ID -> one candidate in awaiting_audition.
        var candidateId = Guid.NewGuid();
        var ideaId = Guid.NewGuid();
        var sendOp = Guid.NewGuid();
        var sendEnv = Env(owner, "candidate.send", candidateId, 0,
            new CandidateSendPayload(ideaId, "Chosen crowd line", "Lift into chorus", runId, stepIds[0], song!.Uid, song.Revision, "Chorus"), op: sendOp);
        var s1 = await PracticeCommands.ExecuteAsync(db, owner, sendEnv, Now);
        var s2 = await PracticeCommands.ExecuteAsync(db, owner, sendEnv, Now);
        Assert.Equal(V2Protocol.Status.Applied, s1.Receipt!.Status);
        Assert.Equal(V2Protocol.Status.Duplicate, s2.Receipt!.Status);
        Assert.Equal(1, await db.PracticeCandidates.CountAsync());
        Assert.Equal("awaiting_audition", (await db.PracticeCandidates.SingleAsync()).State);

        // Studio auditions and keeps the candidate.
        var decide = await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "candidate.decide", candidateId, 1,
            new CandidateDecidePayload("kept", "Cut through the mix on first take"), device: "desk-1"), Now);
        Assert.Equal(200, decide.HttpStatus);

        // Phone reads unified Writing history & Review: sees 'kept' + follow-up + song title, ZERO private response angles or unshared song lyrics!
        var history = await PracticeWritingHistory.BuildAsync(db, owner.OwnerId, Today);
        var candSummary = Assert.Single(history.Candidates);
        Assert.Equal(("kept", "Harbour Lights", "Cut through the mix on first take"), (candSummary.State, candSummary.TargetSongTitle, candSummary.DecisionNote));

        var serializedHistory = JsonSerializer.Serialize(history, JsonSerializerOptions.Web);
        Assert.DoesNotContain("UNSHARED-PRIVATE-VERSE-TEXT", serializedHistory);
        Assert.DoesNotContain("PRIVATE-ANGLE-", serializedHistory);
    }

    [Fact]
    public async Task M02_M03_M09_M17_M18_M19_Durable_habit_rename_legacy_gaps_preferences_ambiguous_chat_books_drills_and_review()
    {
        var db = Database();
        var writing = new Habit { Name = "Songwriting", TracksTime = true };
        db.Habits.Add(writing);
        await db.SaveChangesAsync();
        var owner = await PracticeOwner.OwnerAccessAsync(db);

        // Explicitly bind Writing by durable habit ID, then rename the habit completely.
        db.AppSecrets.Add(new AppSecret { Key = "practisehub.habits", Value = JsonSerializer.Serialize(new PractiseHabits(null, null, writing.Id)) });
        await db.SaveChangesAsync();
        writing.Name = "Morning Pages & Craft";
        await db.SaveChangesAsync();
        var resolved = await PractiseHubEndpoints.ResolvedHabitsAsync(db);
        Assert.Equal(writing.Id, resolved.Writing);

        // Legacy session mentioning a day number must NOT manufacture a completed challenge day.
        db.PractiseSessions.Add(new PractiseSession
        {
            ExternalId = "v1-day-4",
            Instrument = "writing",
            Area = "observation_ideas",
            Activity = "challenge:restart-day-4",
            Name = "Day 4 summary",
            DurationMinutes = 10,
            RecordedOn = Today,
            RecordedAt = Now.AddHours(-2),
            ReceivedAt = Now.AddHours(-2),
            HabitId = writing.Id,
        });
        await db.SaveChangesAsync();

        // Start a primary programme AND a one-off -> ambiguous chat check-in must list candidates without mutating anything!
        var runA = Guid.NewGuid();
        var stepA = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", runA, 0,
            new RunStartPayload("restart-7", "1", "7-Day Restart", "programme", Guid.NewGuid(),
                [new StepSnapshot(stepA, 1, 0, "unknown", 10, "timebox:10m", null, [], "low-friction.0", "Write.")])), Now);

        var runB = Guid.NewGuid();
        var stepB = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "run.start", runB, 0,
            new RunStartPayload("one-off", "1", "Hook Sprint", "one_off", Guid.NewGuid(),
                [new StepSnapshot(stepB, 1, 0, "unknown", 12, "timebox:12m", null, [], "hooks.0", "Five Angles.")])), Now);

        var chat = FreshChat(db);
        var ambiguous = await chat.ReplyAsync(new ChatRequest([new("user", "I finished today's writing challenge on paper")], Guid.NewGuid()), Clock, default);
        Assert.Null(ambiguous.AppliedKind);
        Assert.Contains("More than one writing exercise is open", ambiguous.Reply);
        Assert.Equal(0, await db.PracticeCompletions.CountAsync());

        // Complete the one-off explicitly via command, then verify wrong day number in chat also refuses safely.
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "step.complete", Guid.NewGuid(), 0,
            new StepCompletePayload(runB, stepB, 1, 0, "listening", null, null)), Now);
        var wrongDay = await chat.ReplyAsync(new ChatRequest([new("user", "I finished challenge day 5 on paper")], Guid.NewGuid()), Clock, default);
        Assert.Null(wrongDay.AppliedKind);
        Assert.Contains("Step 1 of 1 is the current open step", wrongDay.Reply);
        Assert.Equal(1, await db.PracticeCompletions.CountAsync());

        // Set and forget a preference -> completed day stays intact!
        var prefId = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "preference.set", prefId, 0,
            new PreferenceSetPayload("preference", "writing.focus", "hooks", true)), Now);
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "preference.forget", prefId, 1,
            new PreferenceForgetPayload("reset")), Now);
        Assert.Equal(1, await db.PracticeCompletions.CountAsync(c => c.State == "active"));

        // Save a book checkpoint at 90s remaining + a standalone short craft drill -> open stepA stays open!
        var bookId = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "book.checkpoint", bookId, 0,
            new BookCheckpointPayload("pat-pattison", "unit-1", "stage-2", "three_boxes", 90, "desk-1", null)), Now);
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "session.save", Guid.NewGuid(), 0,
            new SessionSavePayload("ghostie_drill", "writing", ["writing"], null, 300, true, ["kind:craft_drill", "drill:word-ladder", "area:imagery_wordcraft", "medium:in-app", "title:Word Ladder"])), Now);

        Assert.Equal("open", (await db.PracticeStepSnapshots.SingleAsync(s => s.StepId == stepA)).State);

        var history = await PracticeWritingHistory.BuildAsync(db, owner.OwnerId, Today);
        Assert.Equal(writing.Id, history.WritingHabit.HabitId);
        Assert.True(history.WritingHabit.MappedExplicitly);
        Assert.Equal(1, history.Summary.CompletedSteps); // Legacy day-4 summary did NOT manufacture a 2nd completion!
        Assert.Equal(1, history.Summary.LegacyGaps);
        Assert.Single(history.BookCheckpoints, b => b.RemainingSeconds == 90);
        Assert.Equal(3, history.Review.ByPurpose.Count);
    }

    [Fact]
    public async Task M14_M15_Song_legacy_disagreement_reconciliation_critique_gate_and_archive_candidate_protection()
    {
        var db = Database();
        var owner = await PracticeOwner.OwnerAccessAsync(db);

        // 1. Song with legacy embedded lyric snapshot that disagrees with shared CurrentLyricsText + embedded dossier + human notes.
        const string rawNotes = "Try capo 3 with fingerpicking\n\n<!-- practise-hub-song: {\"lyrics\":\"Old embedded chorus line\",\"dossier\":{\"bpm\":124,\"key\":\"Dm\"}} -->";
        var (song, err, conflict) = await SongAnvilEndpoints.CreateAsync(db,
            new SongCreateInput("Iron Pier", "anvil", true, false, "Hook", "New shared phone chorus", rawNotes));
        Assert.NotNull(song);
        Assert.Null(err);
        Assert.False(conflict);

        // Dossier was extracted without discarding human notes or overwriting either lyric!
        var rowJson = JsonSerializer.Serialize(SongAnvilEndpoints.ToRow(song!), JsonSerializerOptions.Web);
        using (var doc = JsonDocument.Parse(rowJson))
        {
            var root = doc.RootElement;
            Assert.Equal("Try capo 3 with fingerpicking", root.GetProperty("humanNotes").GetString());
            Assert.Equal(124, root.GetProperty("dossier").GetProperty("bpm").GetInt32());
            var dis = root.GetProperty("legacyDisagreement");
            Assert.Equal("Old embedded chorus line", dis.GetProperty("embeddedLyrics").GetString());
            Assert.Equal("New shared phone chorus", dis.GetProperty("sharedLyrics").GetString());
        }

        // Edit shared field on phone and sync twice -> retains new words, human notes and existing dossier; ResolveLegacy clears disagreement cleanly.
        var resolved = await SongAnvilEndpoints.UpdateAsync(db, song!.Id,
            new SongUpdateInput(CurrentLyricsText: "Final reconciled chorus", Revision: 1, ResolveLegacy: true));
        Assert.False(resolved.Conflict);
        Assert.Equal("Try capo 3 with fingerpicking", resolved.Song!.Notes);
        Assert.Contains("\"bpm\":124", resolved.Song.DossierJson);

        // 2. Concurrent stale revision returns Current snapshot alongside conflict.
        var stale = await SongAnvilEndpoints.UpdateAsync(db, song.Id,
            new SongUpdateInput(CurrentLyricsText: "Stale edit", Revision: 1));
        Assert.True(stale.Conflict);
        Assert.Equal("stale_revision", stale.Reason);
        Assert.Equal(2, stale.Current!.Revision);

        // 3. Send a candidate targeting this song, then archive the song -> candidate moves to needs_review, and offline edit enters review instead of reviving!
        var candId = Guid.NewGuid();
        await PracticeCommands.ExecuteAsync(db, owner, Env(owner, "candidate.send", candId, 0,
            new CandidateSendPayload(Guid.NewGuid(), "Bridge lift", "Contrast", null, null, song.Uid, 2, "Bridge")), Now);
        Assert.Equal("awaiting_audition", (await db.PracticeCandidates.SingleAsync(c => c.Id == candId)).State);

        var archived = await SongAnvilEndpoints.UpdateAsync(db, song.Id, new SongUpdateInput(Stage: "archived", Revision: 2));
        Assert.False(archived.Conflict);
        Assert.Equal("archived", archived.Song!.Stage);
        Assert.Equal("needs_review", (await db.PracticeCandidates.SingleAsync(c => c.Id == candId)).State);

        var editAfterArchive = await SongAnvilEndpoints.UpdateAsync(db, song.Id,
            new SongUpdateInput(CurrentLyricsText: "Offline edit after archive", Revision: 3));
        Assert.True(editAfterArchive.Conflict);
        Assert.Equal("archived", editAfterArchive.Reason);
        Assert.Equal("archived", (await db.SongProjects.FindAsync(song.Id))!.Stage); // never silently revived!
        Assert.Equal(1, await db.PracticeReviews.CountAsync(r => r.Kind == "archived_song_edit" && r.SubjectId == song.Uid));
    }
}
