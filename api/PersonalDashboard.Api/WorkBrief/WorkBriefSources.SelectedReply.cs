using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkBriefSources
{
    // Called on demand for the selected item. Only the owner's exact Slack reply or
    // emails explicitly replying to the original question can supply promise evidence.
    internal async Task<List<string>> SelectedOwnerRepliesAsync(WorkOweDetail item,
        IWorkTokenSource tokens, CancellationToken ct)
    {
        if (item.Reply != null && Uri.TryCreate(item.Reply.Url, UriKind.Absolute, out var url) &&
            url.Scheme == "https" && url.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase))
        {
            var path = Regex.Match(url.AbsolutePath, @"^/archives/(?<room>[CDG][A-Z0-9]+)/p(?<sec>\d{10})(?<frac>\d{6})$");
            if (!path.Success) return [];
            var channel = path.Groups["room"].Value;
            var timestamp = ParseSlackTime(path.Groups["sec"].Value + "." + path.Groups["frac"].Value);
            var token = await tokens.GetAccessTokenAsync("slack", ct);
            var (user, team) = await SlackIdentityAsync(token, ct);
            using var result = await SlackSearchAsync(token, new() {
                ["query"] = $"from:<@{user}> in:<#{channel}>",
                ["channel_types"] = channel.StartsWith('D') ? new[] { "im" } : ["mpim", "private_channel", "public_channel"],
                ["after"] = (long)timestamp - 1, ["before"] = (long)timestamp + 1, ["limit"] = SlackMatches
            }, ct);
            var exact = result.RootElement.GetProperty("results").Array("messages").FirstOrDefault(hit =>
                hit.Str("team_id") == team && hit.Str("channel_id") == channel && hit.Str("author_user_id") == user &&
                !SlackBot(hit) && ParseSlackTime(hit.Str("message_ts")) == timestamp);
            var text = exact.Str("content").Trim();
            return text.Length == 0 ? [] : [Clip(text, 1000)];
        }

        var mail = item.Sources.Select(s => Uri.TryCreate(s.Url, UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(u => u is { Scheme: "https", Host: "mail.google.com" } && u.Fragment.StartsWith("#all/", StringComparison.Ordinal));
        if (mail == null || !ValidGmailThreadId(mail.Fragment[5..])) return [];
        var threadId = mail.Fragment[5..];
        var gmailToken = await tokens.GetAccessTokenAsync("gmail", ct);
        using var thread = await FetchMailThreadAsync(gmailToken, threadId, metadataOnly: false, ct);
        if (thread == null) return [];
        var messages = ThreadMessages(thread);
        var original = messages.FirstOrDefault(m => m.Str("id").Length > 0 &&
            BriefEvidence.KeyFor("Gmail statement", $"{threadId}:{m.Str("id")}") == item.Key);
        if (original.ValueKind != System.Text.Json.JsonValueKind.Object) return [];
        var rfcId = MailHeader(original, "Message-ID").Trim();
        if (!rfcId.StartsWith('<') || !rfcId.EndsWith('>')) return [];
        var askedAt = ParseLong(original.Str("internalDate"));
        return messages.Where(m => ParseLong(m.Str("internalDate")) > askedAt &&
                m.Array("labelIds").Any(l => l.GetString() == "SENT") && !AutomatedMail(h => MailHeader(m, h)) &&
                MailHeader(m, "In-Reply-To").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(rfcId))
            .TakeLast(3).Select(m => GmailExcerpt(m, [])).Where(s => s.Length > 0).ToList();
    }
}
