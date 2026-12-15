using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

/// <summary>
/// Bridges canonical Slack thread/message permalinks and Gmail thread URLs between the legacy
/// 08:00 WorkBrief snapshot and the live OpenQuestions ledger so stale morning cards never
/// resurface threads already tracked or answered in OpenQuestions.
/// </summary>
internal static class WorkBriefOpenQuestionBridge
{
    private static readonly Regex SlackArchivePath = new(
        @"^/archives/(?<channel>[CDG][A-Z0-9]+)/p(?<sec>\d{10})(?<frac>\d{6})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static HashSet<string> ExtractCoordinateTokens(IEnumerable<string?> urls)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in urls)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                continue;

            if (uri.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase))
            {
                var m = SlackArchivePath.Match(uri.AbsolutePath);
                if (!m.Success) continue;
                var channel = m.Groups["channel"].Value.ToUpperInvariant();
                var msgTs = $"{m.Groups["sec"].Value}.{m.Groups["frac"].Value}";
                tokens.Add($"slack:msg:{channel}:{msgTs}");
                tokens.Add($"slack:th:{channel}:{msgTs}");

                var query = QueryHelpers.ParseQuery(uri.Query);
                if (query.TryGetValue("thread_ts", out var threadVal) && !string.IsNullOrWhiteSpace(threadVal))
                    tokens.Add($"slack:th:{channel}:{threadVal.ToString().Trim()}");
                if (channel.StartsWith('D'))
                    tokens.Add($"slack:dm:{channel}");
            }
            else if (uri.Host.Equals("mail.google.com", StringComparison.OrdinalIgnoreCase))
            {
                var frag = uri.Fragment.TrimStart('#');
                var slash = frag.LastIndexOf('/');
                var threadId = slash >= 0 ? frag[(slash + 1)..] : frag;
                if (!string.IsNullOrWhiteSpace(threadId))
                    tokens.Add($"gmail:th:{threadId}");
            }
        }
        return tokens;
    }

    public static HashSet<string> BuildOpenQuestionTokens(
        IEnumerable<(string Provider, string? ThreadId, string? MessageId, string? SourceUrl)> rows)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            foreach (var t in ExtractCoordinateTokens([r.SourceUrl]))
                tokens.Add(t);

            if (r.Provider == "slack")
            {
                if (!string.IsNullOrWhiteSpace(r.ThreadId))
                {
                    // ThreadId is "th:C123:1765500000.123456" or "dm:D123"
                    tokens.Add($"slack:{r.ThreadId}");
                    var parts = r.ThreadId.Split(':', 3);
                    if (parts.Length == 3 && !string.IsNullOrWhiteSpace(r.MessageId))
                        tokens.Add($"slack:msg:{parts[1]}:{r.MessageId}");
                }
            }
            else if (r.Provider is "work_gmail" or "personal_gmail" && !string.IsNullOrWhiteSpace(r.ThreadId))
            {
                tokens.Add($"gmail:th:{r.ThreadId}");
            }
        }
        return tokens;
    }

    /// <summary>
    /// Removes any legacy 08:00 WorkBrief "You owe" items whose Slack/Gmail thread has already been
    /// marked answered, dismissed, or snoozed in OpenQuestions.
    /// </summary>
    public static async Task<WorkBriefResult?> FilterResolvedAsync(
        WorkBriefResult? brief,
        AppDbContext db,
        CancellationToken ct)
    {
        if (brief == null) return null;
        var actions = brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First).ToList();
        if (actions.Count == 0) return brief;

        var closed = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Status == "answered" || q.Status == "dismissed" || q.Status == "snoozed")
            .Select(q => new { q.Provider, q.ThreadId, q.MessageId, q.SourceUrl, q.Title })
            .ToListAsync(ct);
        if (closed.Count == 0) return brief;

        var closedTokens = BuildOpenQuestionTokens(closed.Select(q => (q.Provider, q.ThreadId, q.MessageId, q.SourceUrl)));
        var closedTitles = closed.Select(q => q.Title.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var remaining = actions.Where(item =>
        {
            if (closedTitles.Contains(item.Title.Trim())) return false;
            var itemTokens = ExtractCoordinateTokens(item.Sources.Select(s => s.Url));
            return !itemTokens.Any(closedTokens.Contains);
        }).ToList();

        if (remaining.Count == actions.Count) return brief;
        return brief with { First = remaining.FirstOrDefault(), Owe = remaining.Skip(1).ToList() };
    }
}
