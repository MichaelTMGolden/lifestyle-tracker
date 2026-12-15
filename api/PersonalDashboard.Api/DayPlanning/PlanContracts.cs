namespace PersonalDashboard.Api.DayPlanning;

// Id is stable within a day. Kind = habit | task | backlog | daily | brief | promise | open_question.
// SourceId is the record's stringified id or original brief item key.
internal sealed record PlanCandidate(string Id, string Kind, string SourceId, string Title,
    string Detail, int Minutes, bool Urgent = false, int? GoalId = null, bool TracksTime = false,
    bool Work = false, string? Evidence = null, string? Starter = null,
    int WorkPriorityTier = 0, string? SourceUrl = null);

internal sealed record PlanEvent(string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Source);

internal sealed record PlanInputs(IReadOnlyList<PlanCandidate> Candidates, IReadOnlyList<PlanEvent> Events,
    string? LightDayMode = null, string? CalendarNotice = null, string? Context = null,
    string? ActiveTimer = null, bool AwaitingBrief = false, bool Gentle = false);

internal sealed record PlanPick(string Id, int Minutes, string Reason, string When);
