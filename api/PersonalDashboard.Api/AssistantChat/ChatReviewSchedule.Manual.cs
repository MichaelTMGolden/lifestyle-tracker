using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatReviewSchedule
{
    private sealed record ManualReview(ChatReviewReport Report, string Key);
    private sealed record ManualLease(Guid Id, DateTimeOffset Until);

    // Match the whole current user turn. Quoted examples, second instructions and questions
    // about reviews must not start a paid analysis.
    internal static bool IsCommand(string text) => text.Length <= 128 && Regex.IsMatch(text.Trim(),
        @"\A(?:(?:can|could|would) you )?(?:please )?(?:review my (?:dashboard )?chats|" +
        @"(?:run|start) (?:a |my |the )?(?:weekly )?chat review)(?: now)?(?: please)?[.!?]?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal async Task<ChatReply> ReviewNowAsync(CancellationToken ct)
    {
        if (!Enabled) throw new ChatException("Chat reviews need dashboard sign-in and an OpenAI connection.", 503);
        var now = time.GetUtcNow();
        var id = Guid.NewGuid();
        // Separate from the Monday claim and retry budget. A crash releases this lease by expiry.
        var state = await UpdateAsync(now, old => old.Lease?.Until > now ? old :
            old with { Lease = new(id, now.AddMinutes(3)) }, ct);
        if (state.Lease?.Id != id)
            return new("A chat review is already running. Check Chat audit in a moment.");

        try
        {
            var start = now - ChatAudit.Retention;
            var sample = await ReadSampleAsync(start, now, ct);
            var cached = state.Manual?.Key == sample.Key ? state.Manual.Report :
                state.ReportKey == sample.Key ? state.Report : null;
            var report = await AnalyzeAsync(sample, start, now, state.Report == null, cached?.Findings, ct);
            var saved = await UpdateAsync(now, old => old.Lease?.Id != id ? old :
                old with { Manual = new(report, sample.Key), Lease = null }, ct);
            if (saved.Lease != null || saved.Manual?.Key != sample.Key)
                return new("Another review took over. Check Chat audit for the latest result.");
            return Receipt(report, cached != null);
        }
        catch (Exception ex)
        {
            // Release promptly even if a phone disconnected. Never log the prompt or provider body.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await UpdateAsync(now, old => old.Lease?.Id == id ? old with { Lease = null } : old, timeout.Token);
            ct.ThrowIfCancellationRequested();
            log.LogWarning("On-demand chat review failed ({Type}).", ex.GetType().Name);
            throw new ChatException("I couldn’t finish the review. Please try again. Your Monday review is unchanged.", 503);
        }
    }

    private static ChatReply Receipt(ChatReviewReport report, bool reused)
    {
        if (report.Total == 0)
            return new("There are no eligible dashboard chats from the past seven days to review.") { ReviewReady = true };
        var count = report.Analyzed == report.Total ? $"{report.Total}" : $"the latest {report.Analyzed} of {report.Total}";
        var summary = reused ? "Your last review is still current." :
            $"I reviewed {count} dashboard {(report.Total == 1 ? "request" : "requests")} from the past seven days.";
        var top = report.Findings.FirstOrDefault();
        return new(summary + (top == null ? " I found no clear improvements to suggest." :
            $"\n\n{top.Title}\n{top.Suggestion}")) { ReviewReady = true };
    }
}
