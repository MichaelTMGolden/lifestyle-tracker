namespace PersonalDashboard.Api.Domain;

// Keep expiring transcripts separate from the dashboard's long-lived data and its backups.
internal sealed class ChatAuditRow
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string Payload { get; set; } = null!;
    public string? PreviewDigest { get; set; }
}
