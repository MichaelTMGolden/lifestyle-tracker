namespace PersonalDashboard.Api.Domain;

// Encrypted weekly report, latest on-demand review and checkpoint. No chat messages or model prompts.
internal sealed class ChatReviewState
{
    public int Id { get; set; }
    public string Payload { get; set; } = null!;
}
