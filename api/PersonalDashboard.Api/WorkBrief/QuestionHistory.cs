namespace PersonalDashboard.Api.WorkBrief;

// Provider-native coordinates are kept server-side. AskedAt uses the provider clock
// (Gmail milliseconds, Slack decimal seconds) to compare turns without rounding them.
internal sealed record QuestionPointer(string Provider, string ConversationId, string MessageId, decimal AskedAt)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset AskedOn => DateTimeOffset.FromUnixTimeMilliseconds(
        (long)(Provider == "Gmail" ? AskedAt : AskedAt * 1000));
}
internal sealed record QuestionWatch(string Key, QuestionPointer Pointer, string Topic = "", string? RequestedBy = null);
internal sealed record QuestionHistoryRequest(DateTimeOffset Now, DateTimeOffset Oldest, string? Cursor, IReadOnlyList<QuestionWatch> Open)
{
    public Dictionary<string, string> ReservedReplies { get; init; } = [];
}
internal sealed record QuestionHistoryRead(List<BriefEvidence> Evidence, List<string> AnsweredKeys, string? Cursor, List<string> Warnings)
{
    public int? Scanned { get; init; }
    public Dictionary<string, QuestionPointer> ReplyPointers { get; init; } = [];
    public List<BriefEvidence> FollowUpCommitments { get; init; } = [];
}
