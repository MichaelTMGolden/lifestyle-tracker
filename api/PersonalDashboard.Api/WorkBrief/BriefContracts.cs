namespace PersonalDashboard.Api.WorkBrief;

public sealed record BriefSource(string Label, string Url);
public sealed record BriefItem(string Key, string Title, string Reason, List<BriefSource> Sources);
public sealed record WorkBriefResult(DateOnly Day, BriefItem? First, List<BriefItem> Owe,
    List<BriefItem> Waiting, List<string> Warnings, int? CalendarEventCount = null)
{
    public List<BriefItem> InProgress { get; init; } = [];
}
public sealed record BriefFeedbackInput(string Scope, string Target, string? ItemKey, string Text);
