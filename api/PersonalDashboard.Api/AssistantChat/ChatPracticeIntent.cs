using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatActions
{
    // A null duration means undo. A correction always replaces the session's duration.
    internal sealed record PracticeEdit(int? Minutes);

    internal static PracticeEdit? ParsePracticeEdit(string text)
    {
        text = text.Trim();
        if (text.Length is 0 or > 180 || text.Any(char.IsControl)) return null;
        text = Regex.Replace(text, @"\s+", " ");
        var polite = Regex.Match(text, @"\A(?:(?:hey|hi)[, ]+)?(?:can|could|would|will) you ", Options);
        if (text.Contains('?') && !polite.Success) return null;
        text = Regex.Replace(text[polite.Length..].TrimEnd('.', '!', '?').Trim(), @"\Aplease,? |,? please\z", "", Options);

        const string lastLog = @"(?:(?:the|my) )?last (?:(?:practice|habit|time) )?(?:log|entry|session)";
        const string target = @"(?:that|it|" + lastLog + ")";
        if (Full(text, @"(?:actually,? )?undo(?: (?:" + target + @"|what I just logged|the last thing I logged))?(?: for me)?").Success)
            return new(Minutes: null);

        const string replace = @"(?:make (?:that|it)|(?:correct|change|update|set) " + target + @" to)";
        const string restate = @"(?:I meant|(?:that|it) (?:was|should be|should have been))";
        const string duration = Quantity + @"(?: *(?:minutes?|mins?|m))?";
        var edit = Full(text, @"(?:actually,? )?" + replace + " " + duration + @"(?: instead)?(?: for me)?");
        if (!edit.Success && !polite.Success)
        {
            const string cue = @"(?:actually,? (?:(?:" + restate + @"|I did) )?|" + restate + @" )";
            edit = Full(text, cue + @"(?:only )?" + duration + @"(?: instead)?|" + Amount + " instead");
        }
        return edit.Success ? new(Minutes(edit.Groups["minutes"].Value)) : null;
    }
}
