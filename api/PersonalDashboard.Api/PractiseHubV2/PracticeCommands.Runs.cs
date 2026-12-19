using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;

namespace PersonalDashboard.Api.PractiseHubV2;

// run.start / run.pivot / run.archive, response.save, step.complete / step.undo.
public static partial class PracticeCommands
{
    static readonly string[] Areas = [.. V2Protocol.WritingAreas, "unknown"];
    static readonly string[] ResponseModes = ["typed", "paper", "obsidian", "listening"];
    const int MaxSteps = 60;

    static Outcome? CheckSteps(IReadOnlyList<StepSnapshot>? steps, Checks checks)
    {
        if (steps is null || steps.Count == 0) { checks.Rule(false, "steps", "required", "Send the exact ordered prompt snapshots."); return checks.Result(); }
        checks.Rule(steps.Count <= MaxSteps, "steps", "max_items", $"At most {MaxSteps} steps.");
        checks.Rule(steps.Select(s => s.StepId).Distinct().Count() == steps.Count, "steps", "unique", "Step ids must be unique.");
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            var f = $"steps[{i}]";
            checks.Rule(s.StepId != Guid.Empty, f + ".stepId", "required", "Send a UUID step id.")
                .Rule(s.Revision >= 1, f + ".revision", "range", "Revisions start at 1.")
                .OneOf(f + ".area", s.Area, Areas)
                .Range(f + ".minutes", s.Minutes, 1, 240, required: true)
                .Text(f + ".stoppingRule", s.StoppingRule, 400)
                .Text(f + ".reviewGate", s.ReviewGate, 400, required: false)
                .Text(f + ".promptRef", s.PromptRef, 120)
                .Text(f + ".promptText", s.PromptText, 4000, required: false)
                .Rule((s.Equipment?.Count ?? 0) <= 10, f + ".equipment", "max_items", "At most 10 items.");
        }
        return checks.Result();
    }

    /// <summary>
    /// A client that names its catalogue version must be on the server's: otherwise it refreshes
    /// rather than mis-running a prompt. Matching versions also check every step against its entry.
    /// </summary>
    static Outcome? CheckCatalogue(Cmd c, string? version, string? programmeId, IReadOnlyList<StepSnapshot> steps)
    {
        if (version is null) return null;
        if (version != WritingCatalogue.Version)
            return Outcome.Conflicted("catalogue_refresh_required", null, new { catalogueVersion = WritingCatalogue.Version }, c.Env.Payload);
        return WritingCatalogue.Check(programmeId, steps) is { } bad ? Outcome.Reject(bad.Field, "catalogue", bad.Message) : null;
    }

    static PracticeStepSnapshot Snapshot(Cmd c, Guid runId, Guid previewId, StepSnapshot s) => new()
    {
        OwnerId = c.Owner, RunId = runId, StepId = s.StepId, Revision = s.Revision, Position = s.Position, Area = s.Area,
        Minutes = s.Minutes, StoppingRule = s.StoppingRule.Trim(), ReviewGate = s.ReviewGate?.Trim(), PromptRef = s.PromptRef.Trim(),
        PromptText = s.PromptText, EquipmentJson = Json(s.Equipment ?? []), PreviewId = previewId,
    };

    /// <summary>The run as each scope may see it: progress never carries prompt text; prompts does.</summary>
    static async Task EmitRunAsync(Cmd c, PracticeRun run)
    {
        var steps = (await c.Db.PracticeStepSnapshots.Where(s => s.RunId == run.Id).ToListAsync(c.Ct))
            .Concat(c.Db.PracticeStepSnapshots.Local.Where(s => s.RunId == run.Id && s.Id == 0))
            .DistinctBy(s => (s.StepId, s.Revision)).OrderBy(s => s.Position).ThenBy(s => s.Revision).ToList();
        object View(bool withText) => new
        {
            run.Id, run.Revision, run.ProgrammeId, run.ProgrammeVersion, run.Purpose, run.RunKind, run.State,
            currentStepId = steps.Where(s => s.State == "open").OrderBy(s => s.Position).Select(s => (Guid?)s.StepId).FirstOrDefault(),
            steps = steps.Select(s => new
            {
                s.StepId, s.Revision, s.Position, s.Area, s.Minutes, s.StoppingRule, s.ReviewGate, s.PromptRef, s.State, s.Generation,
                equipment = FromJson<List<string>>(s.EquipmentJson),
                promptText = withText ? s.PromptText : null,
            }),
        };
        c.Emit("writing_progress", "run", run.Id, run.Revision, View(false));
        c.Emit("prompts", "run", run.Id, run.Revision, View(true));
    }

    static async Task<Outcome> RunStartAsync(Cmd c)
    {
        var p = c.Payload<RunStartPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the run.");
        var checks = new Checks().Text("programmeId", p.ProgrammeId, 80).Text("programmeVersion", p.ProgrammeVersion, 80)
            .Text("purpose", p.Purpose, 400).OneOf("runKind", p.RunKind, "programme", "one_off")
            .Rule(p.PreviewId != Guid.Empty, "previewId", "required", "Start from an approved preview.");
        if (CheckSteps(p.Steps, checks) is { } bad) return bad;
        if (p.Steps.Any(s => s.Revision != 1)) return Outcome.Reject("steps", "revision", "New steps start at revision 1.");
        if (CheckCatalogue(c, p.CatalogueVersion, p.ProgrammeId, p.Steps) is { } stale) return stale;

        var existing = await c.Db.PracticeRuns.FirstOrDefaultAsync(r => r.Id == c.Id && r.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(existing?.Revision) is { } pre) return pre;
        if (await c.Db.PracticePreviews.AnyAsync(v => v.Id == p.PreviewId, c.Ct))
            return Outcome.Conflicted("preview_used", null, null, c.Env.Payload);

        var changed = new List<Guid> { c.Id };
        if (p.RunKind == "programme")
        {
            var active = await c.Db.PracticeRuns.FirstOrDefaultAsync(r => r.OwnerId == c.Owner && r.State == "active" && r.RunKind == "programme", c.Ct);
            if (active is not null)
            {
                // Replacing the primary programme names it and its current revision; otherwise keep it.
                if (p.ReplacesRunId != active.Id || c.RelatedRevision("run", active.Id) != active.Revision)
                    return Outcome.Conflicted("primary_programme_active", active.Revision, new { runId = active.Id, active.Revision, active.ProgrammeId }, c.Env.Payload);
                active.State = "archived";
                active.ArchiveReason = "replaced";
                active.Revision++;
                active.UpdatedAt = c.Now;
                await EmitRunAsync(c, active);
                changed.Add(active.Id);
            }
        }

        var run = new PracticeRun
        {
            Id = c.Id, OwnerId = c.Owner, Revision = 1, ProgrammeId = p.ProgrammeId.Trim(), ProgrammeVersion = p.ProgrammeVersion.Trim(),
            Purpose = p.Purpose.Trim(), RunKind = p.RunKind, CreatedAt = c.Now, UpdatedAt = c.Now,
        };
        c.Db.PracticeRuns.Add(run);
        c.Db.PracticePreviews.Add(new PracticePreview { Id = p.PreviewId, OwnerId = c.Owner, RunId = run.Id, UsedAt = c.Now });
        foreach (var s in p.Steps) c.Db.PracticeStepSnapshots.Add(Snapshot(c, run.Id, p.PreviewId, s));
        await EmitRunAsync(c, run);
        return Outcome.Applied(run.Revision, [.. changed]);
    }

    static async Task<Outcome> RunPivotAsync(Cmd c)
    {
        var p = c.Payload<RunPivotPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the previewed steps.");
        var checks = new Checks().Text("reason", p.Reason, 400)
            .Rule(p.PreviewId != Guid.Empty, "previewId", "required", "Pivot from an approved preview.");
        if (CheckSteps(p.Steps, checks) is { } bad) return bad;

        if (CheckCatalogue(c, p.CatalogueVersion, null, p.Steps) is { } stale) return stale;

        var run = await c.Db.PracticeRuns.FirstOrDefaultAsync(r => r.Id == c.Id && r.OwnerId == c.Owner, c.Ct);
        if (run is null) return Outcome.Reject("entityId", "not_found", "No such run.");
        if (c.CheckRevision(run.Revision, () => new { run.Id, run.Revision }) is { } pre) return pre;
        if (run.State != "active") return Outcome.Conflicted("run_archived", run.Revision, new { run.Id, run.State }, c.Env.Payload);
        if (await c.Db.PracticePreviews.AnyAsync(v => v.Id == p.PreviewId, c.Ct)) return Outcome.Conflicted("preview_used", run.Revision, null, c.Env.Payload);

        var current = await c.Db.PracticeStepSnapshots.Where(s => s.RunId == run.Id && s.State != "superseded").ToListAsync(c.Ct);
        foreach (var s in p.Steps)
        {
            var old = current.FirstOrDefault(x => x.StepId == s.StepId);
            if (old is null)
            {
                if (s.Revision != 1) return Outcome.Reject("steps", "revision", "A new step starts at revision 1.");
                continue;
            }
            // Only explicitly previewed unfinished steps change; completed pages stay as they were.
            if (old.State == "completed")
                return Outcome.Conflicted("step_completed", run.Revision, new { old.StepId, old.Revision, old.State }, c.Env.Payload);
            if (s.Revision != old.Revision + 1)
                return Outcome.Conflicted("stale_step_revision", run.Revision, new { old.StepId, old.Revision }, c.Env.Payload);
        }
        foreach (var s in p.Steps)
        {
            if (current.FirstOrDefault(x => x.StepId == s.StepId) is { } old) old.State = "superseded";
            c.Db.PracticeStepSnapshots.Add(Snapshot(c, run.Id, p.PreviewId, s));
        }
        c.Db.PracticePreviews.Add(new PracticePreview { Id = p.PreviewId, OwnerId = c.Owner, RunId = run.Id, UsedAt = c.Now });
        run.Revision++;
        run.UpdatedAt = c.Now;
        await EmitRunAsync(c, run);
        return Outcome.Applied(run.Revision, [run.Id, .. p.Steps.Select(s => s.StepId)]);
    }

    static async Task<Outcome> RunArchiveAsync(Cmd c)
    {
        var p = c.Payload<RunArchivePayload>() ?? new RunArchivePayload(null);
        if (new Checks().Text("reason", p.Reason, 400, required: false).Result() is { } bad) return bad;
        var run = await c.Db.PracticeRuns.FirstOrDefaultAsync(r => r.Id == c.Id && r.OwnerId == c.Owner, c.Ct);
        if (run is null) return Outcome.Reject("entityId", "not_found", "No such run.");
        if (c.CheckRevision(run.Revision, () => new { run.Id, run.Revision, run.State }) is { } pre) return pre;
        run.State = "archived";
        run.ArchiveReason = p.Reason?.Trim();
        run.Revision++;
        run.UpdatedAt = c.Now;
        await EmitRunAsync(c, run);
        return Outcome.Applied(run.Revision, run.Id);
    }

    static async Task<Outcome> ResponseSaveAsync(Cmd c)
    {
        var p = c.Payload<ResponseSavePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the response.");
        var checks = new Checks().Text("fieldId", p.FieldId, 80).OneOf("mode", p.Mode, ResponseModes)
            .Text("text", p.Text, 20000, required: false).Text("noteRef", p.NoteRef, 600, required: false);
        if (checks.Result() is { } bad) return bad;
        // Words and note references are separately granted; progress alone never carries them.
        if (!string.IsNullOrEmpty(p.Text) && !c.Access.Allows("responses"))
            return Outcome.Reject("text", "scope_not_granted", "This connection may not send response text.");
        if (!string.IsNullOrEmpty(p.NoteRef) && !c.Access.Allows("note_references"))
            return Outcome.Reject("noteRef", "scope_not_granted", "This connection may not send note references.");
        if (!await c.Db.PracticeStepSnapshots.AnyAsync(s => s.OwnerId == c.Owner && s.RunId == p.RunId && s.StepId == p.StepId && s.Revision == p.StepRevision, c.Ct))
            return Outcome.Reject("stepRevision", "not_found", "That run, step and prompt revision do not exist.");

        var row = await c.Db.PracticeResponses.FirstOrDefaultAsync(r => r.Id == c.Id && r.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision, () => row is null ? null : ResponseView(row, true)) is { } pre) return pre;
        if (row is null)
        {
            row = new PracticeResponse
            {
                Id = c.Id, OwnerId = c.Owner, RunId = p.RunId, StepId = p.StepId, StepRevision = p.StepRevision, FieldId = p.FieldId,
                Mode = p.Mode, DeviceId = c.Env.DeviceId,
            };
            c.Db.PracticeResponses.Add(row);
        }
        else if (row.RunId != p.RunId || row.StepId != p.StepId)
            return Outcome.Reject("stepId", "immutable", "A response stays with its original step.");
        row.Mode = p.Mode;
        row.Text = p.Text;
        row.NoteRef = p.NoteRef;
        row.Favourite = p.Favourite ?? row.Favourite;
        row.StepRevision = p.StepRevision;
        row.Revision++;
        row.UpdatedAt = c.Now;
        EmitResponse(c, row);
        return Outcome.Applied(row.Revision, row.Id);
    }

    static object ResponseView(PracticeResponse r, bool withText) => new
    {
        r.Id, r.Revision, r.RunId, r.StepId, r.StepRevision, r.FieldId, r.Mode, r.Favourite, hasText = !string.IsNullOrEmpty(r.Text),
        text = withText ? r.Text : null, r.UpdatedAt,
    };

    static void EmitResponse(Cmd c, PracticeResponse r)
    {
        c.Emit("writing_progress", "response", r.Id, r.Revision, ResponseView(r, false));
        c.Emit("responses", "response", r.Id, r.Revision, ResponseView(r, true));
        if (r.NoteRef is not null) c.Emit("note_references", "response", r.Id, r.Revision, new { r.Id, r.Revision, r.NoteRef });
    }

    static CompletionReceipt CompletionView(PracticeCompletion x) => new(x.Id, x.RunId, x.StepId, x.StepRevision, x.Generation, x.State, x.ResponseId);

    static async Task<Outcome> StepCompleteAsync(Cmd c)
    {
        var p = c.Payload<StepCompletePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Name the run, step and revision.");
        var checks = new Checks().OneOf("mode", p.Mode, ResponseModes).Range("generation", p.Generation, 0, 10_000, required: true);
        if (p.Session is { } sc)
            checks.Rule(sc.SessionId != Guid.Empty && sc.SegmentId != Guid.Empty, "session", "required", "Send session and segment ids.")
                .Range("session.seconds", sc.Seconds, 0, 86_400);
        if (checks.Result() is { } bad) return bad;

        var run = await c.Db.PracticeRuns.FirstOrDefaultAsync(r => r.Id == p.RunId && r.OwnerId == c.Owner, c.Ct);
        if (run is null) return Outcome.Reject("runId", "not_found", "No such run.");
        var step = await c.Db.PracticeStepSnapshots.FirstOrDefaultAsync(s => s.RunId == p.RunId && s.StepId == p.StepId && s.State != "superseded", c.Ct);
        if (step is null) return Outcome.Reject("stepId", "not_found", "No such step in this run.");

        // The same step, prompt revision and generation resolves to one completion from any device.
        var existing = await c.Db.PracticeCompletions.FirstOrDefaultAsync(x => x.OwnerId == c.Owner && x.RunId == p.RunId && x.StepId == p.StepId
            && x.StepRevision == p.StepRevision && x.Generation == p.Generation, c.Ct);
        if (existing is not null)
        {
            if (existing.State == "undone")
                return Outcome.Conflicted("completion_undone", existing.Revision, CompletionView(existing), c.Env.Payload);
            await ProposeDifferentDurationAsync(c, existing, p);
            return new Outcome
            {
                Status = V2Protocol.Status.Duplicate, EntityId = existing.Id, Revision = existing.Revision, Changed = [existing.Id],
                Completion = CompletionView(existing),
            };
        }
        if (step.Revision != p.StepRevision)
            return Outcome.Conflicted("prompt_replaced", step.Revision, new { step.StepId, step.Revision, step.PromptRef, step.Minutes }, c.Env.Payload);
        if (step.Generation != p.Generation)
            return Outcome.Conflicted("stale_generation", step.Generation, new { step.StepId, step.Generation }, c.Env.Payload);
        if (run.State != "active") return Outcome.Conflicted("run_archived", run.Revision, new { run.Id, run.State }, c.Env.Payload);
        if (c.Expected != 0) return Outcome.Reject("expectedRevision", "create", "A new completion expects revision 0.");
        if (await c.Db.PracticeCompletions.AnyAsync(x => x.Id == c.Id, c.Ct))
            return Outcome.Conflicted("already_exists", null, null, c.Env.Payload);

        var completion = new PracticeCompletion
        {
            Id = c.Id, OwnerId = c.Owner, Revision = 1, RunId = p.RunId, StepId = p.StepId, StepRevision = p.StepRevision,
            Generation = p.Generation, Mode = p.Mode, ResponseId = p.ResponseId, DeviceId = c.Env.DeviceId, CompletedAt = c.Now,
        };
        c.Db.PracticeCompletions.Add(completion);
        step.State = "completed";
        run.Revision++;
        run.UpdatedAt = c.Now;

        CreditReceipt? credit = null;
        SessionReceipt? session = null;
        if (p.Session is { } contribution)
        {
            var (s, receipt, problem) = await AddContributionAsync(c, contribution, "writing");
            if (problem is not null) return problem;
            completion.SessionId = contribution.SessionId;
            completion.SegmentId = contribution.SegmentId;
            (session, credit) = (s, receipt);
        }
        await EmitRunAsync(c, run);
        c.Emit("writing_progress", "completion", completion.Id, completion.Revision, CompletionView(completion));
        return new Outcome
        {
            Status = V2Protocol.Status.Applied, Revision = completion.Revision, Changed = [completion.Id, run.Id],
            Completion = CompletionView(completion), Session = session, Credit = credit,
        };
    }

    /// <summary>A second device finishing the same step with a different time: credit the first, propose the second.</summary>
    static async Task ProposeDifferentDurationAsync(Cmd c, PracticeCompletion first, StepCompletePayload second)
    {
        if (second.Session?.Seconds is not int seconds || first.SegmentId is not Guid segmentId) return;
        var segment = await c.Db.PracticeSegments.FirstOrDefaultAsync(s => s.Id == segmentId, c.Ct);
        if (segment?.Seconds == seconds || second.Session.SegmentId == segmentId) return;
        var key = "segment:" + second.Session.SegmentId;
        if (await c.Db.PracticeReviews.AnyAsync(r => r.OwnerId == c.Owner && r.Kind == "duration_proposal" && r.SubjectId == first.Id && r.SubjectRef == key, c.Ct)) return;
        c.Db.PracticeReviews.Add(new PracticeReview
        {
            Id = Guid.NewGuid(), OwnerId = c.Owner, Kind = "duration_proposal", SubjectId = first.Id, SubjectRevision = first.Revision,
            SubjectRef = key, CreatedAt = c.Now, DetailJson = Json(new { acceptedSeconds = segment?.Seconds, proposedSeconds = seconds, deviceId = c.Env.DeviceId }),
        });
    }

    static async Task<Outcome> StepUndoAsync(Cmd c)
    {
        var p = c.Payload<StepUndoPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Name the completion's run and step.");
        var completion = await c.Db.PracticeCompletions.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (completion is null) return Outcome.Reject("entityId", "not_found", "Undo names an accepted completion.");
        if (completion.RunId != p.RunId || completion.StepId != p.StepId) return Outcome.Reject("stepId", "mismatch", "That completion belongs to another step.");
        if (c.CheckRevision(completion.Revision, () => CompletionView(completion)) is { } pre) return pre;
        if (completion.State == "undone") return Outcome.Conflicted("already_undone", completion.Revision, CompletionView(completion), c.Env.Payload);

        completion.State = "undone";
        completion.UndoneAt = c.Now;
        completion.Revision++;
        var step = await c.Db.PracticeStepSnapshots.FirstAsync(s => s.RunId == completion.RunId && s.StepId == completion.StepId && s.Revision == completion.StepRevision, c.Ct);
        step.State = step.State == "superseded" ? step.State : "open";
        step.Generation = completion.Generation + 1;
        var run = await c.Db.PracticeRuns.FirstAsync(r => r.Id == completion.RunId, c.Ct);
        run.Revision++;
        run.UpdatedAt = c.Now;

        CreditReceipt? credit = null;
        SessionReceipt? session = null;
        if (completion.SegmentId is Guid segmentId && await c.Db.PracticeSegments.FirstOrDefaultAsync(s => s.Id == segmentId, c.Ct) is { Withdrawn: false } segment)
        {
            // Reverse its own time once; the rest of the session stays.
            segment.Withdrawn = true;
            var record = await c.Db.PracticeSessionRecords.FirstAsync(s => s.Id == segment.SessionId, c.Ct);
            var allSegments = await SegmentsAsync(c.Db, record.Id, c.Ct);
            if (allSegments.All(s => s.Withdrawn))
            {
                record.EditedTotalSeconds = null;
                record.State = "void";
            }
            else if (record.EditedTotalSeconds is int edited && segment.Seconds is int segSecs)
            {
                record.EditedTotalSeconds = Math.Max(0, edited - segSecs);
            }
            record.Revision++;
            (session, credit) = await RecomputeAsync(c, record, "undo");
        }
        await EmitRunAsync(c, run);
        c.Emit("writing_progress", "completion", completion.Id, completion.Revision, CompletionView(completion));
        return new Outcome
        {
            Status = V2Protocol.Status.Applied, Revision = completion.Revision, Changed = [completion.Id, run.Id],
            Completion = CompletionView(completion), Session = session, Credit = credit,
        };
    }
}
