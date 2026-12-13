namespace PersonalDashboard.Api.Domain;

// One encrypted weekly report and the scheduler's checkpoint. No chat messages or model prompts.
internal sealed class ChatReviewState
{
    public int Id { get; set; }
    public string Payload { get; set; } = null!;
}
