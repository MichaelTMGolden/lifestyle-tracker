namespace PersonalDashboard.Api.Domain;

public sealed class AgentLogEvent
{
    public Guid EventId { get; set; }
    public Guid TaskId { get; set; }
    public AgentLogTask Task { get; set; } = null!;
    public string Actor { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Note { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class AgentLogTask
{
    public Guid TaskId { get; set; }
    public string Title { get; set; } = "";
    public string Agent { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Ticket { get; set; }
    public string Actor { get; set; } = "";
    public string? Note { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
