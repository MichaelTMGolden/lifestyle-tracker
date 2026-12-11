namespace PersonalDashboard.Api.WorkBrief;

public sealed record BriefSource(string Label, string Url);
public sealed record BriefWaitingMessage(string PreviousKey, DateTimeOffset At);
public sealed record BriefAgentActivity(string Agent, string? Ticket, DateTimeOffset At, string? Note, string? Actor);
public sealed record BriefItem(string Key, string Title, string Reason, List<BriefSource> Sources)
{
    public string[] TrackerReferences { get; init; } = [];
    public bool IsRequestedReview { get; init; }
    // Recorded only after the generator verifies the direct request against a human source.
    public string? DirectRequestKind { get; init; }
    public string? RequestedBy { get; init; }
    public bool IsTrackedQuestion { get; init; }
    public DateTimeOffset? AskedAt { get; init; }
    public BriefWaitingMessage? WaitingMessage { get; init; }
    public BriefAgentActivity? AgentLog { get; init; }
}
public sealed record WorkBriefResult(DateOnly Day, BriefItem? First, List<BriefItem> Owe,
    List<BriefItem> Waiting, List<string> Warnings, int? CalendarEventCount = null)
{
    public List<BriefItem> InProgress { get; init; } = [];
    public List<BriefItem> AgentFinished { get; init; } = [];
    public int AgentLogRevision { get; init; }
    public PersonalBriefData? Personal { get; init; }
    public BriefWorkCalendar? WorkCalendar { get; init; }
    public DateTimeOffset? RefreshedAt { get; init; }
    public DateTimeOffset? WorkRefreshedAt { get; init; }
    public Dictionary<string, int>? QuestionScan { get; init; }
    public List<VerifiedSlackFollowUp> VerifiedSlackFollowUps { get; init; } = [];
    public List<WorkPromise> Promises { get; init; } = [];
    public List<WorkTrackedLink> TrackedLinks { get; init; } = [];
}
public sealed record BriefFeedbackInput(string Scope, string Target, string? ItemKey, string Text);
