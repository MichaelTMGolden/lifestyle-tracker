using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.OpenQuestions;

public sealed record OpenQuestionDto(
    int Id,
    string QuestionKey,
    string Provider,
    string Scope,
    string Kind,
    string Importance,
    string AttentionType,
    int EstimatedMinutes,
    string? WhyMine,
    string Status,
    string? ChannelName,
    string? ThreadId,
    string SenderName,
    string Title,
    string Summary,
    string? Quote,
    string? SourceUrl,
    bool PriorityChannel,
    DateTimeOffset AskedAt,
    DateTimeOffset LastActivityAt,
    DateTimeOffset? OwnerAckAt,
    string? OwnerAckNote,
    DateOnly? SnoozedUntil,
    DateTimeOffset? ResolvedAt,
    string? ResolutionReason,
    string? ReplyUrl,
    double AgeHours,
    DateTimeOffset? UpdatedAt = null,
    long? PromotedTodoId = null)
{
    public static OpenQuestionDto From(OpenQuestion row, DateTimeOffset now) => new(
        row.Id,
        row.QuestionKey,
        row.Provider,
        row.Scope,
        row.Kind,
        row.Importance,
        row.AttentionType,
        row.EstimatedMinutes > 0 ? row.EstimatedMinutes : 10,
        row.WhyMine,
        row.Status,
        row.ChannelName,
        row.ThreadId,
        row.SenderName,
        row.Title,
        row.Summary,
        row.Quote,
        row.SourceUrl,
        row.PriorityChannel,
        row.AskedAt,
        row.LastActivityAt,
        row.OwnerAckAt,
        row.OwnerAckNote,
        row.SnoozedUntil,
        row.ResolvedAt,
        row.ResolutionReason,
        row.ReplyUrl,
        Math.Max(0, Math.Round((now - row.AskedAt).TotalHours, 1)),
        row.UpdatedAt);
}

public sealed record OpenQuestionCountsDto(
    int TotalActive,
    int Open,
    int PromisedFollowup,
    int Snoozed,
    int ReviewsAndAlerts,
    Dictionary<string, int> ByProvider);

public sealed record ProviderSyncStatusDto(
    string Provider,
    bool Connected,
    DateTimeOffset? LastCheckedAt,
    DateTimeOffset? LastFullSweepAt,
    DateTimeOffset? WatermarkUtc,
    int LastDeltaCount,
    string? LastError);

public sealed record OpenQuestionScheduleInfoDto(
    string TimeZone,
    string MorningSweepLocal,
    string[] DeltaCheckpointsLocal,
    DateTimeOffset NextRunUtc,
    bool NextIsFullSweep);

public sealed record OpenQuestionFeedbackDto(
    int Id,
    int? QuestionId,
    string Kind,
    string Provider,
    string? ChannelName,
    string SenderName,
    string OriginalTitle,
    string PatternSummary,
    string? ResolutionChannel,
    bool Active,
    DateTimeOffset CreatedAt)
{
    public static OpenQuestionFeedbackDto From(OpenQuestionFeedback row) => new(
        row.Id,
        row.QuestionId,
        row.Kind,
        row.Provider,
        row.ChannelName,
        row.SenderName,
        row.OriginalTitle,
        row.PatternSummary,
        row.ResolutionChannel,
        row.Active,
        row.CreatedAt);
}

public sealed record OpenQuestionBundleDto(
    List<OpenQuestionDto> Items,
    List<OpenQuestionDto> SnoozedItems,
    List<OpenQuestionDto> RecentlyResolved,
    OpenQuestionCountsDto Counts,
    List<ProviderSyncStatusDto> Providers,
    OpenQuestionScheduleInfoDto Schedule,
    List<string> Warnings,
    List<OpenQuestionFeedbackDto>? LearnedRules = null);

public sealed record TriageOpenQuestionRequest(
    string? Action,
    DateOnly? SnoozeUntil = null,
    string? Note = null);

public sealed record FlagOpenQuestionRequest(
    string? Kind,
    string? ResolutionChannel = null,
    string? CustomRule = null);

public sealed record SyncOpenQuestionsRequest(
    bool FullSweep = false,
    string[]? Providers = null);

public sealed record WhatsAppIngestMessageInput(
    string? ExternalId,
    string? ChatJid,
    string? ChatName,
    string? SenderJid,
    string? SenderName,
    bool IsFromMe,
    bool IsGroup,
    string? QuotedMessageId,
    string? Text,
    DateTimeOffset? SentAt);

public sealed record WhatsAppIngestBatchInput(
    List<WhatsAppIngestMessageInput>? Messages);

internal sealed record CandidateTurn(
    string MessageId,
    string SenderName,
    string? SenderId,
    bool IsOwner,
    DateTimeOffset SentAt,
    string Text,
    string? SourceUrl,
    string? RecipientRole = null,
    bool IsPureForward = false,
    bool DirectedToOtherOnly = false);

internal sealed record OwnerOutboundMessage(
    string Provider,
    string TargetOrChannel,
    DateTimeOffset SentAt,
    string Text,
    string? SourceUrl);

internal sealed record CandidateConversation(
    string Provider,
    string Scope,
    string ThreadId,
    string? ChannelName,
    bool IsDirect,
    bool PriorityChannel,
    string? DefaultUrl,
    List<CandidateTurn> Turns);

internal static class PriorityChannels
{
    private static readonly string[] DefaultTokens = [
        "tech", "testing", "test", "qa", "uat", "stability", "alert", "alerts", "incident", "prod"
    ];

    public static bool Matches(string? channelName, IConfiguration? config = null)
    {
        if (string.IsNullOrWhiteSpace(channelName)) return false;
        var cleaned = channelName.Trim().TrimStart('#').ToLowerInvariant();
        var tokens = DefaultTokens;
        var configured = config?["OPEN_QUESTIONS_PRIORITY_CHANNELS"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var custom = configured.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.TrimStart('#').ToLowerInvariant()).Where(s => s.Length > 0).ToArray();
            if (custom.Length > 0) tokens = [.. DefaultTokens, .. custom];
        }
        var parts = cleaned.Split(['-', '_', '.', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(token => cleaned == token || parts.Contains(token) || cleaned.Contains(token, StringComparison.Ordinal));
    }
}
