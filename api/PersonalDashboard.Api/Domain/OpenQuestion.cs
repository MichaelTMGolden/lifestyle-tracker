namespace PersonalDashboard.Api.Domain;

/// <summary>
/// Persistent ledger entry for an open question, decision, review request, or actionable alert
/// across Slack, Work Gmail, Personal Gmail, and WhatsApp. Never truncated by summary caps.
/// </summary>
public class OpenQuestion
{
    public int Id { get; set; }

    /// <summary>Deterministic source message key (e.g. slack:C123:170000.001) for idempotent upserts.</summary>
    public string QuestionKey { get; set; } = "";

    /// <summary>slack | work_gmail | personal_gmail | whatsapp</summary>
    public string Provider { get; set; } = "";

    /// <summary>work | personal</summary>
    public string Scope { get; set; } = "work";

    /// <summary>question | decision | review | alert | action</summary>
    public string Kind { get; set; } = "question";

    /// <summary>critical | high | normal | low</summary>
    public string Importance { get; set; } = "normal";

    /// <summary>reply | investigate | decision | review</summary>
    public string AttentionType { get; set; } = "reply";

    public int EstimatedMinutes { get; set; } = 10;

    /// <summary>Concise ownership justification from the Stage-2 reasoning judge.</summary>
    public string? WhyMine { get; set; }

    /// <summary>open | promised_followup | snoozed | answered | dismissed</summary>
    public string Status { get; set; } = "open";

    public string? ChannelName { get; set; }
    public string? ThreadId { get; set; }
    public string? MessageId { get; set; }
    public string SenderName { get; set; } = "";
    public string? SenderId { get; set; }

    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Quote { get; set; }
    public string? SourceUrl { get; set; }
    public bool PriorityChannel { get; set; }

    public DateTimeOffset AskedAt { get; set; }
    public DateTimeOffset LastActivityAt { get; set; }

    /// <summary>Populated when the owner replied with a placeholder ("I'll check tomorrow").</summary>
    public DateTimeOffset? OwnerAckAt { get; set; }
    public string? OwnerAckNote { get; set; }

    /// <summary>Hidden from active triage until this local date arrives.</summary>
    public DateOnly? SnoozedUntil { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolutionReason { get; set; }
    public string? ReplyUrl { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Per-provider high-water timestamp cursor so delta sweeps only classify brand-new messages.
/// </summary>
public class QuestionSyncCursor
{
    public string Provider { get; set; } = "";
    public DateTimeOffset WatermarkUtc { get; set; }
    public string? CursorToken { get; set; }
    public DateTimeOffset LastCheckedAt { get; set; }
    public DateTimeOffset? LastFullSweepAt { get; set; }
    public int LastDeltaCount { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Rolling short-lived buffer of WhatsApp text messages pushed by the Linked-Device sidecar
/// so incoming/outgoing messages accumulate at zero LLM cost between scheduled sweeps.
/// </summary>
public class WhatsAppBufferedMessage
{
    public long Id { get; set; }
    public string ExternalId { get; set; } = "";
    public string ChatJid { get; set; } = "";
    public string ChatName { get; set; } = "";
    public string SenderJid { get; set; } = "";
    public string SenderName { get; set; } = "";
    public bool IsFromMe { get; set; }
    public bool IsGroup { get; set; }
    public string? QuotedMessageId { get; set; }
    public string Text { get; set; } = "";
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Processed { get; set; }
}

/// <summary>
/// User-flagged false positives, cross-channel resolution examples, and standing structural rules
/// fed back into Stage 2 (gpt-5.4 Judge) with an asymmetric high-recall guard so important items are never suppressed.
/// </summary>
public class OpenQuestionFeedback
{
    public int Id { get; set; }
    public int? QuestionId { get; set; }

    /// <summary>answered_elsewhere | not_for_me | fyi_or_forward | handled_by_other | custom_rule</summary>
    public string Kind { get; set; } = "not_for_me";

    public string Provider { get; set; } = "";
    public string? ChannelName { get; set; }
    public string SenderName { get; set; } = "";
    public string? RecipientRole { get; set; }
    public string OriginalTitle { get; set; } = "";
    public string PatternSummary { get; set; } = "";
    public string? ResolutionChannel { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
