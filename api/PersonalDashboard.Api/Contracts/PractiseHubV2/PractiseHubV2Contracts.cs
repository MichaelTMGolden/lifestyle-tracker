using System.Text.Json;
using System.Text.Json.Serialization;

namespace PersonalDashboard.Api.Contracts.PractiseHubV2;

// Authoritative request and receipt schemas for Practise Hub protocol v2.
// The JSON fixtures beside this file (fixtures/v2/*.json) are de-identified examples of
// every shape; the Dashboard tests deserialise each one against these types, and the Hub
// checks in identical copies. Field names are camelCase on the wire (System.Text.Json Web
// defaults). New IDs are opaque UUIDs, instants are UTC, practice dates are local
// YYYY-MM-DD, time zones are IANA names and durations are whole seconds.

/// <summary>Constants shared by both clients and the service.</summary>
public static class V2Protocol
{
    public const int Version = 2;

    /// <summary>Every command kind the service accepts (contract §3).</summary>
    public static readonly string[] CommandKinds =
    [
        "run.start", "run.pivot", "run.archive",
        "response.save", "step.complete", "step.undo",
        "session.save", "session.correct", "session.void",
        "plan.publish", "focus.park", "focus.resume", "preference.set", "preference.forget",
        "commitment.agree", "commitment.revise", "commitment.resolve",
        "book.checkpoint", "candidate.send", "candidate.decide",
        "song.save", "song.archive", "song.restore",
        "evidence.publish", "profile.publish",
    ];

    /// <summary>Separately grantable read/write scopes. No scope implies another.</summary>
    public static readonly string[] Scopes =
    [
        "session_time", "coaching_summaries", "commitments", "writing_progress", "prompts",
        "responses", "note_references", "candidates", "songs", "profile_summaries",
    ];

    /// <summary>The six writing areas. A prompt without a known mapping stays "unknown".</summary>
    public static readonly string[] WritingAreas =
    [
        "observation_ideas", "imagery_wordcraft", "hooks_central_line", "rhythm_prosody", "structure_arc", "revision_finishing",
    ];

    public static class Status
    {
        public const string Applied = "applied";
        public const string Duplicate = "duplicate";
        public const string Conflict = "conflict";
        public const string Rejected = "rejected";
    }
}

/// <summary>Separate choices that no scope implies.</summary>
public sealed record GrantChoices(
    bool BackgroundAi = false,
    bool SelectedText = false,
    bool DeviceCaching = false,
    bool ExternalCritique = false);

/// <summary>GET capabilities (phone) or the paired "capabilities" action. Metadata only.</summary>
public sealed record CapabilitiesResponse(
    int ProtocolVersion,
    Guid OwnerId,
    Guid DestinationId,
    int GrantVersion,
    DateTimeOffset ServerTime,
    string? CatalogueVersion,
    IReadOnlyList<string> SupportedCommands,
    IReadOnlyList<string> Scopes,
    GrantChoices Choices,
    IReadOnlyList<Guid>? SongIds,
    string ChangeCursor);

/// <summary>A related entity's revision, for compound changes.</summary>
public sealed record RelatedRevision(string Kind, Guid EntityId, int Revision);

/// <summary>One command per request (contract §2 Write).</summary>
public sealed record CommandEnvelope(
    Guid OperationId,
    string DeviceId,
    int ProtocolVersion,
    int GrantVersion,
    string Kind,
    Guid EntityId,
    int ExpectedRevision,
    DateTimeOffset OccurredAtUtc,
    string LocalDate,
    string TimeZone,
    JsonElement Payload,
    IReadOnlyList<RelatedRevision>? Related = null);

public sealed record FieldError(string Field, string Rule, string Message);

public sealed record CompletionReceipt(Guid CompletionId, Guid RunId, Guid StepId, int StepRevision, int Generation, string State, Guid? ResponseId);

/// <summary>Per-habit credit. Recorded time and credited time are reported separately.</summary>
public sealed record AllocationReceipt(int HabitId, string LocalDate, int CreditedMinutes, int DeltaMinutes, string State, string? Reason);

public sealed record CreditReceipt(
    Guid SessionId,
    int SessionRevision,
    int? RecordedSeconds,
    bool RecordedUnknown,
    int CreditedMinutes,
    IReadOnlyList<AllocationReceipt> Allocations,
    IReadOnlyList<string> Reasons,
    Guid? ReviewId);

public sealed record SessionReceipt(
    Guid SessionId,
    int Revision,
    string State,
    string PrimaryInstrument,
    IReadOnlyList<string> Tags,
    string LocalDate,
    int? RecordedSeconds,
    bool Estimated);

/// <summary>Both versions are preserved; the client shows the difference.</summary>
public sealed record ConflictReceipt(string Reason, int? CurrentRevision, JsonElement? Current, JsonElement? Submitted);

public sealed record CommandReceipt(
    Guid OperationId,
    Guid EntityId,
    string Status,
    int? Revision,
    IReadOnlyList<Guid> ChangedIds,
    DateTimeOffset ServerTime,
    CompletionReceipt? Completion = null,
    SessionReceipt? Session = null,
    CreditReceipt? Credit = null,
    ConflictReceipt? Conflict = null,
    IReadOnlyList<FieldError>? Errors = null);

/// <summary>Errors that are not command receipts: auth, revocation, version, expired cursor.</summary>
public sealed record ProtocolError(string Error, string Message);

// ---- Read ----

public sealed record ChangeItem(string Phase, string EntityKind, Guid EntityId, int Revision, string Op, JsonElement? Data);

public sealed record ChangesPage(string Scope, IReadOnlyList<ChangeItem> Items, string NextCursor, bool HasMore);

// ---- Paired Hub transport ----

/// <summary>POST /api/ingest/practise-hub/v2/exchange: one action per request.</summary>
public sealed record ExchangeRequest(string Action, string? Scope = null, string? Cursor = null, int? Limit = null, CommandEnvelope? Command = null);

// ---- Connection management ----

public sealed record PairingCreateRequest(string Name, string? DeviceId, IReadOnlyList<string> Scopes, GrantChoices? Choices, IReadOnlyList<Guid>? SongIds);

public sealed record PairingGrantsRequest(int GrantVersion, IReadOnlyList<string> Scopes, GrantChoices? Choices, IReadOnlyList<Guid>? SongIds);

public sealed record PairingSummary(
    Guid PairingId, string Name, string? DeviceId, Guid DestinationId, IReadOnlyList<string> Scopes, GrantChoices Choices,
    IReadOnlyList<Guid> SongIds, int GrantVersion, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt);

/// <summary>The secret is in this response only; the server keeps a verifier.</summary>
public sealed record PairingCreated(PairingSummary Pairing, string Secret);

// ---- Typed command payloads ----

public sealed record StepSnapshot(
    Guid StepId,
    int Revision,
    int Position,
    string Area,
    int Minutes,
    string StoppingRule,
    string? ReviewGate,
    IReadOnlyList<string>? Equipment,
    string PromptRef,
    string? PromptText);

public sealed record RunStartPayload(
    string ProgrammeId,
    string ProgrammeVersion,
    string Purpose,
    string RunKind,
    Guid PreviewId,
    IReadOnlyList<StepSnapshot> Steps,
    Guid? ReplacesRunId = null,
    string? CatalogueVersion = null);

public sealed record RunPivotPayload(Guid PreviewId, IReadOnlyList<StepSnapshot> Steps, string Reason, string? CatalogueVersion = null);

public sealed record RunArchivePayload(string? Reason);

public sealed record ResponseSavePayload(
    Guid RunId, Guid StepId, int StepRevision, string FieldId, string Mode, string? Text, string? NoteRef, bool? Favourite);

public sealed record SessionContribution(Guid SessionId, Guid SegmentId, int? Seconds, bool Estimated);

public sealed record StepCompletePayload(
    Guid RunId, Guid StepId, int StepRevision, int Generation, string Mode, Guid? ResponseId, SessionContribution? Session);

public sealed record StepUndoPayload(Guid RunId, Guid StepId, string? Reason);

public sealed record SegmentInput(
    Guid SegmentId,
    string DeviceId,
    DateTimeOffset? StartUtc,
    DateTimeOffset? EndUtc,
    int? Seconds,
    bool Estimated,
    string LocalDate,
    string TimeZone,
    string? SourceRef = null);

public sealed record SplitInput(string Instrument, int Minutes);

/// <summary>Owner decision on a potential Garmin overlap: "same" or "different".</summary>
public sealed record ReconcileInput(string WorkoutRef, string Decision);

public sealed record SessionSavePayload(
    string Source,
    string PrimaryInstrument,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<SegmentInput>? Segments,
    int? EditedTotalSeconds,
    bool Estimated,
    IReadOnlyList<string>? OriginRefs,
    IReadOnlyList<SplitInput>? Split = null);

public sealed record SessionCorrectPayload(
    int? EditedTotalSeconds,
    IReadOnlyList<SegmentInput>? Segments,
    IReadOnlyList<string>? Tags,
    IReadOnlyList<SplitInput>? Split,
    string? Reason,
    ReconcileInput? Reconcile = null);

public sealed record SessionVoidPayload(string? Reason);

public sealed record PlanPublishPayload(
    string Scope, string Priority, string TaskId, int TaskRevision, Guid? DecisionId, string Reason,
    DateTimeOffset? ExpiresAtUtc, string? NextAction, int? Minutes);

public sealed record FocusParkPayload(string Scope, string Reason, Guid? DecisionId, string? NextAction);

public sealed record FocusResumePayload(string Scope, string? Reason);

public sealed record PreferenceSetPayload(string Kind, string Key, string Value, bool Consented);

public sealed record PreferenceForgetPayload(string? Reason);

public sealed record CommitmentAgreePayload(
    Guid? OutcomeId, string Deliverable, string ProofRequested, string NextAction, DateTimeOffset DueUtc, string TimeZone,
    string? Channel, IReadOnlyList<Guid>? EvidenceIds);

public sealed record CommitmentRevisePayload(
    string? Deliverable, string? ProofRequested, string? NextAction, DateTimeOffset? DueUtc, string? TimeZone,
    string? Channel, IReadOnlyList<Guid>? EvidenceIds);

public sealed record CommitmentResolvePayload(string Outcome, string? Note, IReadOnlyList<Guid>? EvidenceIds, DateTimeOffset? DeferToUtc);

public sealed record BookCheckpointPayload(string BookId, string Unit, string Stage, string Field, int RemainingSeconds, string Source, int? TargetRevision);

public sealed record CandidateSendPayload(
    Guid IdeaId, string Passage, string IntendedEffect, Guid? SourceRunId, Guid? SourceStepId,
    Guid? TargetSongId, int? TargetSongRevision, string? Section);

public sealed record CandidateDecidePayload(string Decision, string? Note);

/// <summary>Only the fields named in Changes are written; there is no full-project write.</summary>
public sealed record SongSavePayload(SongFieldChanges Changes, int? DossierBaseRevision, JsonElement? Dossier, string? ClientId = null);

public sealed record SongFieldChanges(string? Title, string? CentralLine, string? CurrentLyricsText, string? Notes, string? Stage);

public sealed record SongArchivePayload(string? Reason);

/// <summary>
/// Consented counts and pointers only. Any field not declared here (a clip, lyric, note path,
/// private prompt...) is captured by <see cref="Extra"/> and rejected.
/// </summary>
public sealed record EvidencePublishPayload(
    string TaskId,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyDictionary<string, string>? Units,
    string MetricVersion,
    IReadOnlyList<string>? EligibleDates,
    IReadOnlyList<string>? Exclusions,
    IReadOnlyList<string>? AchievementIds,
    IReadOnlyList<string>? SourcePointers)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}

public sealed record ProfilePublishPayload(
    string MetricVersion,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<string>? AchievementIds,
    IReadOnlyList<string>? SourcePointers)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; init; }
}
