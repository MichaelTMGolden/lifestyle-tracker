namespace PersonalDashboard.Api.PractiseHubV2;

// Owner-scoped records for Practise Hub protocol v2. Every row carries the opaque owner id;
// nothing is keyed by a client-supplied owner. Revisions are server-assigned integers that
// start at 1 on create (a create command expects revision 0).

/// <summary>A durable command receipt. Unique per owner and operation id.</summary>
public class PracticeOperation
{
    public long Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid OperationId { get; set; }
    public required string Kind { get; set; }
    public Guid EntityId { get; set; }
    /// <summary>SHA-256 of the canonical command body; a changed body under the same id is a conflict.</summary>
    public required string BodyHash { get; set; }
    public required string Status { get; set; }
    public int HttpStatus { get; set; }
    public required string ReceiptJson { get; set; }
    public string? DeviceId { get; set; }
    public Guid? PairingId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One ordered change-feed entry. Seq gives a total order; a scope sees only its own rows.</summary>
public class PracticeChange
{
    public long Seq { get; set; }
    public Guid OwnerId { get; set; }
    public required string Scope { get; set; }
    public required string EntityKind { get; set; }
    public Guid EntityId { get; set; }
    public int Revision { get; set; }
    public bool Removed { get; set; }
    public string? PayloadJson { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A preview confirmation, usable once.</summary>
public class PracticePreview
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid RunId { get; set; }
    public DateTimeOffset UsedAt { get; set; }
}

public class PracticeRun
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public required string ProgrammeId { get; set; }
    public required string ProgrammeVersion { get; set; }
    public required string Purpose { get; set; }
    /// <summary>"programme" (one primary active at a time) or "one_off".</summary>
    public required string RunKind { get; set; }
    /// <summary>"active" or "archived".</summary>
    public string State { get; set; } = "active";
    public string? ArchiveReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An exact prompt snapshot. A pivot adds a new revision; earlier revisions stay.</summary>
public class PracticeStepSnapshot
{
    public long Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid RunId { get; set; }
    public Guid StepId { get; set; }
    public int Revision { get; set; }
    public int Position { get; set; }
    public required string Area { get; set; }
    public int Minutes { get; set; }
    public required string StoppingRule { get; set; }
    public string? ReviewGate { get; set; }
    public string EquipmentJson { get; set; } = "[]";
    public required string PromptRef { get; set; }
    public string? PromptText { get; set; }
    /// <summary>"open", "completed" or "superseded" (replaced by a later revision).</summary>
    public string State { get; set; } = "open";
    /// <summary>The completion generation the next completion must carry (undo increments it).</summary>
    public int Generation { get; set; }
    public Guid PreviewId { get; set; }
}

public class PracticeResponse
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public Guid RunId { get; set; }
    public Guid StepId { get; set; }
    public int StepRevision { get; set; }
    public required string FieldId { get; set; }
    /// <summary>"typed", "paper", "obsidian" or "listening".</summary>
    public required string Mode { get; set; }
    public string? Text { get; set; }
    public string? NoteRef { get; set; }
    public bool Favourite { get; set; }
    public required string DeviceId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Unique per owner, run, step, prompt revision and generation.</summary>
public class PracticeCompletion
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public Guid RunId { get; set; }
    public Guid StepId { get; set; }
    public int StepRevision { get; set; }
    public int Generation { get; set; }
    /// <summary>"active" or "undone". An undone completion is never resurrected.</summary>
    public string State { get; set; } = "active";
    public required string Mode { get; set; }
    public Guid? ResponseId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? SegmentId { get; set; }
    public required string DeviceId { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
}

/// <summary>One practice session: the unit of time credit (Ghostie Practice Time).</summary>
public class PracticeSessionRecord
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public required string Source { get; set; }
    /// <summary>The instrument that launched the session: voice, guitar or writing.</summary>
    public required string PrimaryInstrument { get; set; }
    public string TagsJson { get; set; } = "[]";
    /// <summary>The original local practice date; never moved by an edit.</summary>
    public DateOnly LocalDate { get; set; }
    public required string TimeZone { get; set; }
    /// <summary>An explicit whole-session total; supersedes the segments for credit.</summary>
    public int? EditedTotalSeconds { get; set; }
    public bool Estimated { get; set; }
    /// <summary>Computed recorded seconds; null = unknown (not zero).</summary>
    public int? RecordedSeconds { get; set; }
    public int CreditedMinutes { get; set; }
    public string? SplitJson { get; set; }
    public string OriginRefsJson { get; set; } = "[]";
    /// <summary>"active" or "void".</summary>
    public string State { get; set; } = "active";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PracticeSegment
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid SessionId { get; set; }
    public required string DeviceId { get; set; }
    public DateTimeOffset? StartUtc { get; set; }
    public DateTimeOffset? EndUtc { get; set; }
    public int? Seconds { get; set; }
    public bool Estimated { get; set; }
    public DateOnly LocalDate { get; set; }
    public required string TimeZone { get; set; }
    public string? SourceRef { get; set; }
    public int AddedInRevision { get; set; }
    /// <summary>A step undo withdraws its own contribution once.</summary>
    public bool Withdrawn { get; set; }
}

public class PracticeSessionRevision
{
    public long Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid SessionId { get; set; }
    public int Revision { get; set; }
    public required string SnapshotJson { get; set; }
    public Guid OperationId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>Credit from one source session to one habit; the net delta is applied on change.</summary>
public class PracticeAllocation
{
    public long Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid SessionId { get; set; }
    public int HabitId { get; set; }
    /// <summary>The habit day the credit landed on: the session's original date.</summary>
    public DateOnly LocalDate { get; set; }
    /// <summary>Minutes this allocation currently contributes to the habit day.</summary>
    public int CreditedMinutes { get; set; }
    /// <summary>Minutes a matched watch workout already added to the same habit day.</summary>
    public int WorkoutCoveredMinutes { get; set; }
    public string? WorkoutRef { get; set; }
    public int? FocusSessionId { get; set; }
    public int? SkillGoalId { get; set; }
    /// <summary>True when this allocation created the habit day row.</summary>
    public bool CreatedLog { get; set; }
    /// <summary>"credited", "uncredited" or "void".</summary>
    public string State { get; set; } = "credited";
    public string? Reason { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Something waiting for the owner: an overlap, a commitment review, a duration proposal.</summary>
public class PracticeReview
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    /// <summary>"overlap", "commitment" or "duration_proposal".</summary>
    public required string Kind { get; set; }
    public Guid SubjectId { get; set; }
    public int SubjectRevision { get; set; }
    public string? SubjectRef { get; set; }
    /// <summary>"open" or "resolved".</summary>
    public string State { get; set; } = "open";
    public string? DetailJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public class PracticePlan
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public required string Scope { get; set; }
    public required string Priority { get; set; }
    public required string TaskId { get; set; }
    public int TaskRevision { get; set; }
    public Guid? DecisionId { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? NextAction { get; set; }
    public int? Minutes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PracticePark
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public required string Scope { get; set; }
    /// <summary>"parked" or "resumed". Resume needs an explicit command naming the latest revision.</summary>
    public string State { get; set; } = "parked";
    public required string Reason { get; set; }
    public Guid? DecisionId { get; set; }
    public string? NextAction { get; set; }
    public DateTimeOffset ParkedAt { get; set; }
    public DateTimeOffset? ResumedAt { get; set; }
}

/// <summary>Consented concise preferences, kept apart from statements, instructions, observations and hypotheses.</summary>
public class PracticePreference
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    /// <summary>"preference", "statement", "teacher_instruction", "observation" or "hypothesis".</summary>
    public required string Kind { get; set; }
    public required string Key { get; set; }
    public string? Value { get; set; }
    public bool Consented { get; set; }
    /// <summary>"active" or "forgotten". Forgetting clears the value.</summary>
    public string State { get; set; } = "active";
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PracticeCommitment
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public Guid? OutcomeId { get; set; }
    public required string Deliverable { get; set; }
    public required string ProofRequested { get; set; }
    public required string NextAction { get; set; }
    public DateTimeOffset DueUtc { get; set; }
    public required string TimeZone { get; set; }
    /// <summary>The agreed channel ("in_app" or "push"); null = none agreed. Never a fallback.</summary>
    public string? Channel { get; set; }
    /// <summary>"agreed", "resolved" or "deferred".</summary>
    public string State { get; set; } = "agreed";
    public string? Outcome { get; set; }
    public string? OutcomeNote { get; set; }
    public string EvidenceJson { get; set; } = "[]";
    /// <summary>The one active review for this agreement revision.</summary>
    public Guid ReviewId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One scheduled delivery per commitment review and revision; stages recorded separately.</summary>
public class PracticeReminderDelivery
{
    public long Id { get; set; }
    public Guid OwnerId { get; set; }
    public Guid CommitmentId { get; set; }
    public int CommitmentRevision { get; set; }
    public Guid ReviewId { get; set; }
    public required string Channel { get; set; }
    /// <summary>"scheduled", "submitted", "acknowledged", "answered", "failed" or "skipped".</summary>
    public string State { get; set; } = "scheduled";
    public DateTimeOffset ScheduledFor { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public DateTimeOffset? FailedAt { get; set; }
    public string? Reason { get; set; }
}

/// <summary>A selected idea sent to Studio for audition. One delivery id; no elapsed time.</summary>
public class PracticeCandidate
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public Guid IdeaId { get; set; }
    public required string Passage { get; set; }
    public required string IntendedEffect { get; set; }
    public Guid? SourceRunId { get; set; }
    public Guid? SourceStepId { get; set; }
    public Guid? TargetSongId { get; set; }
    public int? TargetSongRevision { get; set; }
    public string? Section { get; set; }
    /// <summary>"awaiting_audition", "needs_review", "kept", "adapted" or "passed".</summary>
    public string State { get; set; } = "awaiting_audition";
    public string? DecisionNote { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class PracticeBookCheckpoint
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    public required string BookId { get; set; }
    public required string Unit { get; set; }
    public required string Stage { get; set; }
    public required string Field { get; set; }
    public int RemainingSeconds { get; set; }
    public required string Source { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Published evidence or profile summary: counts and pointers only.</summary>
public class PracticeEvidence
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public int Revision { get; set; }
    /// <summary>"evidence" or "profile".</summary>
    public required string Kind { get; set; }
    public required string PayloadJson { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Every accepted revision of a shared song, from either editor.</summary>
public class PracticeSongRevision
{
    public long Id { get; set; }
    public Guid SongUid { get; set; }
    public int SongProjectId { get; set; }
    public int Revision { get; set; }
    public required string SnapshotJson { get; set; }
    public Guid? OperationId { get; set; }
    /// <summary>"v2" (command) or "anvil" (Song Anvil editor).</summary>
    public required string Origin { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A named desktop pairing. The secret is never stored; only its verifier.</summary>
public class PracticePairing
{
    public Guid Id { get; set; }
    public Guid OwnerId { get; set; }
    public required string Name { get; set; }
    public string? DeviceId { get; set; }
    public Guid DestinationId { get; set; }
    public required string Verifier { get; set; }
    public required string Salt { get; set; }
    public string ScopesJson { get; set; } = "[]";
    public string ChoicesJson { get; set; } = "{}";
    public string SongIdsJson { get; set; } = "[]";
    public int GrantVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}
