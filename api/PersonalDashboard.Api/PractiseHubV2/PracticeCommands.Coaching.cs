using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;

namespace PersonalDashboard.Api.PractiseHubV2;

// plan.publish, focus.park / focus.resume, preference.set / preference.forget,
// commitment.agree / revise / resolve, book.checkpoint, candidate.send / decide,
// evidence.publish / profile.publish.
public static partial class PracticeCommands
{
    static readonly string[] PreferenceKinds = ["preference", "statement", "teacher_instruction", "observation", "hypothesis"];
    static readonly string[] Channels = ["in_app", "push"];

    static object PlanView(PracticePlan p) => new { p.Id, p.Revision, p.Scope, p.Priority, p.TaskId, p.TaskRevision, p.DecisionId, p.Reason, p.ExpiresAt, p.NextAction, p.Minutes, p.UpdatedAt };
    static object ParkView(PracticePark p) => new { p.Id, p.Revision, p.Scope, p.State, p.Reason, p.DecisionId, p.NextAction, p.ParkedAt, p.ResumedAt };
    static object PreferenceView(PracticePreference p) => new { p.Id, p.Revision, p.Kind, p.Key, p.Value, p.Consented, p.State, p.UpdatedAt };
    static object CommitmentView(PracticeCommitment x) => new
    {
        x.Id, x.Revision, x.OutcomeId, x.Deliverable, x.ProofRequested, x.NextAction, x.DueUtc, x.TimeZone, x.Channel, x.State, x.Outcome,
        x.OutcomeNote, evidenceIds = FromJson<List<Guid>>(x.EvidenceJson), x.ReviewId, x.UpdatedAt,
    };

    static async Task<Outcome> PlanPublishAsync(Cmd c)
    {
        var p = c.Payload<PlanPublishPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the plan.");
        var checks = new Checks().Text("scope", p.Scope, 80).Text("priority", p.Priority, 40).Text("taskId", p.TaskId, 80)
            .Range("taskRevision", p.TaskRevision, 1, int.MaxValue, required: true).Text("reason", p.Reason, 400)
            .Text("nextAction", p.NextAction, 400, required: false).Range("minutes", p.Minutes, 1, 600)
            .Rule(p.ExpiresAtUtc is null || p.ExpiresAtUtc > c.Now, "expiresAtUtc", "future", "Expiry must be in the future.");
        if (checks.Result() is { } bad) return bad;
        if (await c.Db.PracticeParks.FirstOrDefaultAsync(x => x.OwnerId == c.Owner && x.Scope == p.Scope && x.State == "parked", c.Ct) is { } park)
            return Outcome.Conflicted("scope_parked", park.Revision, ParkView(park), c.Env.Payload);
        var plan = await c.Db.PracticePlans.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(plan?.Revision, () => plan is null ? null : PlanView(plan)) is { } pre) return pre;
        if (plan is null)
        {
            plan = new PracticePlan { Id = c.Id, OwnerId = c.Owner, Scope = p.Scope, Priority = p.Priority, TaskId = p.TaskId, Reason = p.Reason };
            c.Db.PracticePlans.Add(plan);
        }
        (plan.Scope, plan.Priority, plan.TaskId, plan.TaskRevision, plan.DecisionId, plan.Reason) = (p.Scope.Trim(), p.Priority.Trim(), p.TaskId.Trim(), p.TaskRevision, p.DecisionId, p.Reason.Trim());
        (plan.ExpiresAt, plan.NextAction, plan.Minutes, plan.UpdatedAt) = (p.ExpiresAtUtc, p.NextAction?.Trim(), p.Minutes, c.Now);
        plan.Revision++;
        c.Emit("coaching_summaries", "plan", plan.Id, plan.Revision, PlanView(plan));
        return Outcome.Applied(plan.Revision, plan.Id);
    }

    static async Task<Outcome> FocusParkAsync(Cmd c)
    {
        var p = c.Payload<FocusParkPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the scope to park.");
        if (new Checks().Text("scope", p.Scope, 80).Text("reason", p.Reason, 400).Text("nextAction", p.NextAction, 400, required: false).Result() is { } bad) return bad;
        // Parking an already-parked scope is the same decision: answer with the existing park.
        if (await c.Db.PracticeParks.FirstOrDefaultAsync(x => x.OwnerId == c.Owner && x.Scope == p.Scope && x.State == "parked", c.Ct) is { } existing)
            return new Outcome { Status = V2Protocol.Status.Duplicate, EntityId = existing.Id, Revision = existing.Revision, Changed = [existing.Id] };
        var park = await c.Db.PracticeParks.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(park?.Revision, () => park is null ? null : ParkView(park)) is { } pre) return pre;
        if (park is null)
        {
            park = new PracticePark { Id = c.Id, OwnerId = c.Owner, Scope = p.Scope.Trim(), Reason = p.Reason.Trim() };
            c.Db.PracticeParks.Add(park);
        }
        else if (park.Scope != p.Scope) return Outcome.Reject("scope", "immutable", "A park keeps its scope.");
        (park.State, park.Reason, park.DecisionId, park.NextAction, park.ParkedAt, park.ResumedAt) = ("parked", p.Reason.Trim(), p.DecisionId, p.NextAction?.Trim(), c.Now, null);
        park.Revision++;
        c.Emit("coaching_summaries", "park", park.Id, park.Revision, ParkView(park));
        return Outcome.Applied(park.Revision, park.Id);
    }

    static async Task<Outcome> FocusResumeAsync(Cmd c)
    {
        var p = c.Payload<FocusResumePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Name the parked scope.");
        if (new Checks().Text("scope", p.Scope, 80).Text("reason", p.Reason, 400, required: false).Result() is { } bad) return bad;
        var park = await c.Db.PracticeParks.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (park is null) return Outcome.Reject("entityId", "not_found", "No such park.");
        if (park.Scope != p.Scope) return Outcome.Reject("scope", "mismatch", "That park is for another scope.");
        if (c.CheckRevision(park.Revision, () => ParkView(park)) is { } pre) return pre;
        if (park.State != "parked") return Outcome.Conflicted("not_parked", park.Revision, ParkView(park), c.Env.Payload);
        park.State = "resumed";
        park.ResumedAt = c.Now;
        park.Revision++;
        c.Emit("coaching_summaries", "park", park.Id, park.Revision, ParkView(park));
        return Outcome.Applied(park.Revision, park.Id);
    }

    static async Task<Outcome> PreferenceSetAsync(Cmd c)
    {
        var p = c.Payload<PreferenceSetPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the preference.");
        var checks = new Checks().OneOf("kind", p.Kind, PreferenceKinds).Text("key", p.Key, 80).Text("value", p.Value, 400)
            .Rule(p.Kind != "preference" || p.Consented, "consented", "required", "A remembered preference needs the owner's consent.");
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticePreferences.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision, () => row is null ? null : PreferenceView(row)) is { } pre) return pre;
        if (row is null)
        {
            row = new PracticePreference { Id = c.Id, OwnerId = c.Owner, Kind = p.Kind, Key = p.Key };
            c.Db.PracticePreferences.Add(row);
        }
        (row.Kind, row.Key, row.Value, row.Consented, row.State, row.UpdatedAt) = (p.Kind, p.Key.Trim(), p.Value.Trim(), p.Consented, "active", c.Now);
        row.Revision++;
        c.Emit("coaching_summaries", "preference", row.Id, row.Revision, PreferenceView(row));
        return Outcome.Applied(row.Revision, row.Id);
    }

    static async Task<Outcome> PreferenceForgetAsync(Cmd c)
    {
        var p = c.Payload<PreferenceForgetPayload>() ?? new PreferenceForgetPayload(null);
        if (new Checks().Text("reason", p.Reason, 400, required: false).Result() is { } bad) return bad;
        var row = await c.Db.PracticePreferences.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (row is null) return Outcome.Reject("entityId", "not_found", "No such preference.");
        if (c.CheckRevision(row.Revision, () => PreferenceView(row)) is { } pre) return pre;
        if (row.State == "forgotten") return Outcome.Conflicted("already_forgotten", row.Revision, PreferenceView(row), c.Env.Payload);
        (row.Value, row.State, row.UpdatedAt) = (null, "forgotten", c.Now);
        row.Revision++;
        c.Emit("coaching_summaries", "preference", row.Id, row.Revision, null, removed: true);
        return Outcome.Applied(row.Revision, row.Id);
    }

    static PracticeReview CommitmentReview(Cmd c, PracticeCommitment x) => new()
    {
        Id = Guid.NewGuid(), OwnerId = c.Owner, Kind = "commitment", SubjectId = x.Id, SubjectRevision = x.Revision, CreatedAt = c.Now,
        DetailJson = Json(new { dueUtc = x.DueUtc }),
    };

    static async Task SupersedeReviewAsync(Cmd c, Guid reviewId)
    {
        if (await c.Db.PracticeReviews.FirstOrDefaultAsync(r => r.Id == reviewId, c.Ct) is { State: "open" } old)
        {
            old.State = "resolved";
            old.ResolvedAt = c.Now;
        }
        await CommitmentReminders.MarkAnsweredAsync(c.Db, reviewId, c.Now, c.Ct);
    }

    static async Task<Outcome> CommitmentAgreeAsync(Cmd c)
    {
        var p = c.Payload<CommitmentAgreePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the agreement.");
        var checks = new Checks().Text("deliverable", p.Deliverable, 400).Text("proofRequested", p.ProofRequested, 400).Text("nextAction", p.NextAction, 400)
            .Rule(p.DueUtc > c.Now, "dueUtc", "future", "The review time must be in the future.")
            .Rule(ValidZone(p.TimeZone), "timeZone", "iana", "Use an IANA time zone.")
            .Rule(p.Channel is null || Channels.Contains(p.Channel), "channel", "one_of", "in_app or push, or none.")
            .Rule((p.EvidenceIds?.Count ?? 0) <= 20, "evidenceIds", "max_items", "At most 20.");
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticeCommitments.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision, () => row is null ? null : CommitmentView(row)) is { } pre) return pre;
        row = new PracticeCommitment
        {
            Id = c.Id, OwnerId = c.Owner, Revision = 1, OutcomeId = p.OutcomeId, Deliverable = p.Deliverable.Trim(), ProofRequested = p.ProofRequested.Trim(),
            NextAction = p.NextAction.Trim(), DueUtc = p.DueUtc.ToUniversalTime(), TimeZone = p.TimeZone, Channel = p.Channel,
            EvidenceJson = Json(p.EvidenceIds ?? []), UpdatedAt = c.Now,
        };
        var review = CommitmentReview(c, row);
        row.ReviewId = review.Id;
        c.Db.PracticeCommitments.Add(row);
        c.Db.PracticeReviews.Add(review);
        c.Emit("commitments", "commitment", row.Id, row.Revision, CommitmentView(row));
        return Outcome.Applied(row.Revision, row.Id, review.Id);
    }

    static async Task<Outcome> CommitmentReviseAsync(Cmd c)
    {
        var p = c.Payload<CommitmentRevisePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the changes.");
        var checks = new Checks().Text("deliverable", p.Deliverable, 400, required: false).Text("proofRequested", p.ProofRequested, 400, required: false)
            .Text("nextAction", p.NextAction, 400, required: false)
            .Rule(p.DueUtc is null || p.DueUtc > c.Now, "dueUtc", "future", "The review time must be in the future.")
            .Rule(p.TimeZone is null || ValidZone(p.TimeZone), "timeZone", "iana", "Use an IANA time zone.")
            .Rule(p.Channel is null || Channels.Contains(p.Channel), "channel", "one_of", "in_app or push.");
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticeCommitments.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (row is null) return Outcome.Reject("entityId", "not_found", "No such commitment.");
        if (c.CheckRevision(row.Revision, () => CommitmentView(row)) is { } pre) return pre;
        if (row.State == "resolved") return Outcome.Conflicted("already_resolved", row.Revision, CommitmentView(row), c.Env.Payload);
        row.Deliverable = p.Deliverable?.Trim() ?? row.Deliverable;
        row.ProofRequested = p.ProofRequested?.Trim() ?? row.ProofRequested;
        row.NextAction = p.NextAction?.Trim() ?? row.NextAction;
        row.DueUtc = p.DueUtc?.ToUniversalTime() ?? row.DueUtc;
        row.TimeZone = p.TimeZone ?? row.TimeZone;
        row.Channel = p.Channel ?? row.Channel;
        if (p.EvidenceIds is not null) row.EvidenceJson = Json(p.EvidenceIds);
        row.Revision++;
        row.UpdatedAt = c.Now;
        // One review per agreement revision: the old one is superseded.
        await SupersedeReviewAsync(c, row.ReviewId);
        var review = CommitmentReview(c, row);
        row.ReviewId = review.Id;
        c.Db.PracticeReviews.Add(review);
        c.Emit("commitments", "commitment", row.Id, row.Revision, CommitmentView(row));
        return Outcome.Applied(row.Revision, row.Id, review.Id);
    }

    static async Task<Outcome> CommitmentResolveAsync(Cmd c)
    {
        var p = c.Payload<CommitmentResolvePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the outcome.");
        var checks = new Checks().OneOf("outcome", p.Outcome, "met", "missed", "partial", "deferred").Text("note", p.Note, 1000, required: false)
            .Rule(p.Outcome != "deferred" || p.DeferToUtc > c.Now, "deferToUtc", "future", "A deferral names a future review time.");
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticeCommitments.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (row is null) return Outcome.Reject("entityId", "not_found", "No such commitment.");
        if (c.CheckRevision(row.Revision, () => CommitmentView(row)) is { } pre) return pre;
        if (row.State == "resolved") return Outcome.Conflicted("already_resolved", row.Revision, CommitmentView(row), c.Env.Payload);
        await SupersedeReviewAsync(c, row.ReviewId);
        row.Outcome = p.Outcome;
        row.OutcomeNote = p.Note?.Trim();
        if (p.EvidenceIds is not null) row.EvidenceJson = Json(p.EvidenceIds);
        row.Revision++;
        row.UpdatedAt = c.Now;
        var changed = new List<Guid> { row.Id };
        if (p.Outcome == "deferred")
        {
            row.State = "deferred";
            row.DueUtc = p.DeferToUtc!.Value.ToUniversalTime();
            var review = CommitmentReview(c, row);
            row.ReviewId = review.Id;
            c.Db.PracticeReviews.Add(review);
            changed.Add(review.Id);
        }
        else row.State = "resolved";
        c.Emit("commitments", "commitment", row.Id, row.Revision, CommitmentView(row));
        return Outcome.Applied(row.Revision, [.. changed]);
    }

    static async Task<Outcome> BookCheckpointAsync(Cmd c)
    {
        var p = c.Payload<BookCheckpointPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the checkpoint.");
        var checks = new Checks().Text("bookId", p.BookId, 80).Text("unit", p.Unit, 80).Text("stage", p.Stage, 80).Text("field", p.Field, 80)
            .Range("remainingSeconds", p.RemainingSeconds, 0, MaxSessionSeconds, required: true).Text("source", p.Source, 40);
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticeBookCheckpoints.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision) is { } pre) return pre;
        if (row is null)
        {
            row = new PracticeBookCheckpoint { Id = c.Id, OwnerId = c.Owner, BookId = p.BookId, Unit = p.Unit, Stage = p.Stage, Field = p.Field, Source = p.Source };
            c.Db.PracticeBookCheckpoints.Add(row);
        }
        (row.BookId, row.Unit, row.Stage, row.Field, row.RemainingSeconds, row.Source, row.UpdatedAt) = (p.BookId, p.Unit, p.Stage, p.Field, p.RemainingSeconds, p.Source, c.Now);
        row.Revision++;
        c.Emit("writing_progress", "book_checkpoint", row.Id, row.Revision,
            new { row.Id, row.Revision, row.BookId, row.Unit, row.Stage, row.Field, row.RemainingSeconds, row.Source, row.UpdatedAt });
        return Outcome.Applied(row.Revision, row.Id);
    }

    static object CandidateView(PracticeCandidate x) => new
    {
        x.Id, x.Revision, x.IdeaId, x.Passage, x.IntendedEffect, x.SourceRunId, x.SourceStepId, x.TargetSongId, x.TargetSongRevision, x.Section,
        x.State, x.DecisionNote, x.UpdatedAt,
    };

    static async Task<Outcome> CandidateSendAsync(Cmd c)
    {
        var p = c.Payload<CandidateSendPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the candidate.");
        var checks = new Checks().Rule(p.IdeaId != Guid.Empty, "ideaId", "required", "Send the idea id.").Text("passage", p.Passage, 2000)
            .Text("intendedEffect", p.IntendedEffect, 400).Text("section", p.Section, 80, required: false);
        if (checks.Result() is { } bad) return bad;
        var row = await c.Db.PracticeCandidates.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision, () => row is null ? null : CandidateView(row)) is { } pre) return pre;
        var state = "awaiting_audition";
        if (p.TargetSongId is Guid target)
        {
            if (!c.Access.AllowsSong(target)) return Outcome.Reject("targetSongId", "song_not_granted", "This connection may not see that song.");
            var song = await c.Db.SongProjects.AsNoTracking().FirstOrDefaultAsync(s => s.Uid == target, c.Ct);
            if (song is null) return Outcome.Reject("targetSongId", "not_found", "No such song.");
            // A target that moved on or was archived waits for the owner's review; nothing is written into the song.
            if (song.Stage == "archived" || (p.TargetSongRevision is int r && r != song.Revision)) state = "needs_review";
        }
        row = new PracticeCandidate
        {
            Id = c.Id, OwnerId = c.Owner, Revision = 1, IdeaId = p.IdeaId, Passage = p.Passage.Trim(), IntendedEffect = p.IntendedEffect.Trim(),
            SourceRunId = p.SourceRunId, SourceStepId = p.SourceStepId, TargetSongId = p.TargetSongId, TargetSongRevision = p.TargetSongRevision,
            Section = p.Section?.Trim(), State = state, UpdatedAt = c.Now,
        };
        c.Db.PracticeCandidates.Add(row);
        c.Emit("candidates", "candidate", row.Id, row.Revision, CandidateView(row));
        return Outcome.Applied(row.Revision, row.Id);
    }

    static async Task<Outcome> CandidateDecideAsync(Cmd c)
    {
        var p = c.Payload<CandidateDecidePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the decision.");
        if (new Checks().OneOf("decision", p.Decision, "kept", "adapted", "passed").Text("note", p.Note, 1000, required: false).Result() is { } bad) return bad;
        var row = await c.Db.PracticeCandidates.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (row is null) return Outcome.Reject("entityId", "not_found", "No such candidate.");
        if (c.CheckRevision(row.Revision, () => CandidateView(row)) is { } pre) return pre;
        if (row.State is not ("awaiting_audition" or "needs_review")) return Outcome.Conflicted("already_decided", row.Revision, CandidateView(row), c.Env.Payload);
        (row.State, row.DecisionNote, row.UpdatedAt) = (p.Decision, p.Note?.Trim(), c.Now);
        row.Revision++;
        c.Emit("candidates", "candidate", row.Id, row.Revision, CandidateView(row));
        return Outcome.Applied(row.Revision, row.Id);
    }

    static async Task<Outcome> EvidencePublishAsync(Cmd c, string kind)
    {
        Dictionary<string, JsonElement>? extra;
        IReadOnlyDictionary<string, int>? counts;
        string? metricVersion;
        object stored;
        if (kind == "evidence")
        {
            var p = c.Payload<EvidencePublishPayload>();
            if (p is null) return Outcome.Reject("payload", "required", "Send the evidence.");
            (extra, counts, metricVersion, stored) = (p.Extra, p.Counts, p.MetricVersion, p with { Extra = null });
            if (new Checks().Text("taskId", p.TaskId, 80).Result() is { } bad) return bad;
        }
        else
        {
            var p = c.Payload<ProfilePublishPayload>();
            if (p is null) return Outcome.Reject("payload", "required", "Send the summary.");
            (extra, counts, metricVersion, stored) = (p.Extra, p.Counts, p.MetricVersion, p with { Extra = null });
        }
        var checks = new Checks();
        // Counts and pointers only: any undeclared field (a clip, lyric, note path, prompt...) is refused.
        foreach (var field in extra?.Keys ?? Enumerable.Empty<string>())
            checks.Rule(false, field, "not_allowed", "Only consented counts and pointers can be published.");
        checks.Text("metricVersion", metricVersion, 40)
            .Rule(counts is not null && counts.Count <= 50 && counts.Values.All(v => v >= 0) && counts.Keys.All(k => k.Length <= 80), "counts", "format",
                "Up to 50 non-negative counts with keys of 80 characters.");
        if (checks.Result() is { } invalid) return invalid;
        var row = await c.Db.PracticeEvidence.FirstOrDefaultAsync(x => x.Id == c.Id && x.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(row?.Revision) is { } pre) return pre;
        if (row is not null && row.Kind != kind) return Outcome.Reject("kind", "immutable", "An evidence record keeps its kind.");
        if (row is null)
        {
            row = new PracticeEvidence { Id = c.Id, OwnerId = c.Owner, Kind = kind, PayloadJson = "{}" };
            c.Db.PracticeEvidence.Add(row);
        }
        row.PayloadJson = Json(stored);
        row.Revision++;
        row.UpdatedAt = c.Now;
        c.Emit("profile_summaries", kind, row.Id, row.Revision, new { row.Id, row.Revision, row.Kind, payload = JsonSerializer.SerializeToElement(stored, JsonSerializerOptions.Web) });
        return Outcome.Applied(row.Revision, row.Id);
    }
}
