namespace PersonalDashboard.Api.Domain;

/// <summary>
/// Display preference for an hour target on Today. Independent of skill-goal
/// placement, archive, completion and the goal's source list.
/// </summary>
public class HourGoalPin
{
    public int GoalId { get; set; }
    public Goal? Goal { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// The single durable task created when someone explicitly promotes a follow-up
/// onto a local day. The receipt survives a lost response and an undo.
/// </summary>
public class OpenQuestionPromotion
{
    public int Id { get; set; }
    public int OpenQuestionId { get; set; }
    public long? TodoItemId { get; set; }
    public Guid RequestId { get; set; }
    public DateOnly PlannedFor { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public string Outcome { get; set; } = "created";
    public string CreatedTitle { get; set; } = "";
    public string? CreatedNotes { get; set; }
    public int CreatedPriority { get; set; } = 2;
    public string CreatedScope { get; set; } = "personal";
    // Missing on receipts written before the undo snapshot was introduced.
    public int? CreatedSortOrder { get; set; }
    public DateTimeOffset? PreviousOwnerAckAt { get; set; }
    public string? PreviousOwnerAckNote { get; set; }
    public DateOnly? PreviousSnoozedUntil { get; set; }
}
