using System.Text.RegularExpressions;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class AssistantChatService
{
    private const RegexOptions LinkOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string LinkPrompt = "Save this in Tracked links in your daily brief? Say “track it” or “track it as” followed by a short description.";
    private const string PastePrompt = "Paste the link you want to track. For a Slack message, use Copy link on the message.";
    private const string LinkObject = @"(?:(?:this|that|an?|the|my) )?(?:(?:important|work) )?(?:Slack )?(?:message|thread|link)(?: for (?:later|me))?|this|that|it";
    private const string LinkVerb = @"(?:(?:can|could|would) you (?:please )?|please )?(?:track|save|bookmark|pin|remember|keep track of)\b";
    private static Match LinkMatch(string text, string pattern) => Regex.Match(text, @"\A(?:" + pattern + @")\z", LinkOptions);
    private static MatchCollection LinkTokens(string text) => Regex.Matches(text, """(?:[a-z][a-z0-9+.-]*://|(?:javascript|data):)[^\s<>"|]+""", LinkOptions);

    private async Task<ChatReply?> TryTrackLinkAsync(ChatRequest input, CancellationToken ct)
    {
        var messages = input.Messages!;
        var text = messages[^1].Content.Trim();
        if (LinkMatch(text, @"(?:what (?:links (?:am I tracking|have I (?:saved|tracked))|(?:links|messages) (?:did I (?:save|track)|am I tracking))|(?:show|list)(?: me)? (?:my |the )?(?:saved|tracked) (?:links|messages))(?:\?|\.)?").Success)
        {
            var links = await WorkTrackedLinks.OpenAsync(db, ct);
            if (links.Count == 0) return new("You have no tracked links.");
            var lines = new List<string>();
            var total = 0;
            foreach (var link in links.Take(10))
            {
                var line = $"• {link.Title} — {link.Url}";
                total += line.Length;
                if (total > 6000) break;
                lines.Add(line);
            }
            return new("Your tracked links:\n" + string.Join("\n", lines) +
                (links.Count > lines.Count ? $"\nOpen Tracked links in your daily brief for all {links.Count}." : ""));
        }
        bool after(string prompt) => messages.Count >= 3 && messages[^2].Role == "assistant" &&
            messages[^3].Role == "user" && messages[^2].Content == prompt;
        if (after(LinkPrompt) && LinkMatch(text.TrimEnd('.', '!'), @"(?:yes[, ]+)?(?:track|save|bookmark) (?:it|this)(?: as (?<title>.+))?|yes") is { Success: true } yes &&
            SingleBareLink(messages[^3].Content) is { } offered)
            return await Store(WorkTrackedLinks.Location(offered), yes.Groups["title"].Value);
        var bare = SingleBareLink(text);
        if (bare != null)
        {
            var location = WorkTrackedLinks.Location(bare);
            if (location == null) return new(PastePrompt);
            if (after(PastePrompt) && LinkMatch(messages[^3].Content.Trim().TrimEnd('.', '!', '?'), LinkVerb + @"\s+(?:" + LinkObject + @")").Success)
            {
                if (!location.IsSlack && messages[^3].Content.Contains("Slack", StringComparison.OrdinalIgnoreCase)) return new(PastePrompt);
                return await Store(location, null);
            }
            return new(LinkPrompt);
        }
        if (LinkMatch(text.TrimEnd('.', '!', '?'), LinkVerb + @"\s+(?:" + LinkObject + @")").Success) return new(PastePrompt);
        var verb = Regex.Match(text, @"\A" + LinkVerb, LinkOptions);
        if (!verb.Success) return null;
        var parts = LinkTokens(text);
        if (parts.Count == 0) return null;
        if (parts.Count != 1) return new("Send one link at a time so each can be tracked separately.");
        var token = parts[0];
        var raw = token.Value.TrimEnd('.', ',', '!', ';');
        var prefix = text[verb.Length..token.Index].Trim().TrimEnd(':', '<').Trim();
        var suffix = text[(token.Index + token.Length)..].Trim().TrimStart('>').Trim();
        string? title = null;
        // Labels are explicit user text. A question, condition or second command cannot
        // become a write just because the message happens to contain a URL.
        if (prefix.Length != 0 && !LinkMatch(prefix, LinkObject + @"(?: for me)?").Success)
        {
            if (!text[verb.Length..token.Index].TrimEnd().EndsWith(':') || !SafeLinkLabel(prefix)) return null;
            title = prefix;
        }
        if (suffix.Length != 0 && !LinkMatch(suffix, @"(?:for (?:me|later)|please)[.?!]?|[.?!]").Success)
        {
            var note = LinkMatch(suffix, @"(?:as\s+|(?:note|label)\s*:\s*|[-–—]\s*)(?<note>.+)");
            if (!note.Success || title != null || !SafeLinkLabel(note.Groups["note"].Value)) return null;
            title = note.Groups["note"].Value.Trim();
        }
        var target = WorkTrackedLinks.Location(raw);
        if (target is { IsSlack: false } && prefix.Contains("Slack", StringComparison.OrdinalIgnoreCase)) return new(PastePrompt);
        return await Store(target, title);

        async Task<ChatReply> Store(TrackedLocation? location, string? label)
        {
            if (location == null) return new("Use an HTTPS link. For Slack, paste the message’s Copy link URL.");
            if (label?.Length > WorkTrackedLinks.MaxTitle) return new($"Use a description of up to {WorkTrackedLinks.MaxTitle} characters.");
            if (label != null && !string.IsNullOrWhiteSpace(label) && !SafeLinkLabel(label))
                return new("Give the link a short description in a single sentence.");
            if (input.RequestId is not { } id) return new("Send the link again to save it.");
            var result = await WorkTrackedLinks.SaveAsync(location, label, id, db, ct);
            return new(result.Message, AppliedKind: result.Ok ? "tracked_link" : null);
        }
    }

    private static bool SafeLinkLabel(string label) => !label.Any(char.IsControl) && !label.Contains('?') &&
        !Regex.IsMatch(label, @"^(?:if|unless|maybe|don't|don’t|do not)\b|(?:\b(?:and|then|also|but) |[.;] )(?:if|unless|please|save|track|switch|send|add|delete|log|mark)\b", LinkOptions);

    private static string? SingleBareLink(string message)
    {
        var text = message.Trim().Trim('<', '>');
        var tokens = LinkTokens(text);
        return tokens.Count == 1 && tokens[0].Index == 0 && tokens[0].Length == text.Length ? text : null;
    }
}
