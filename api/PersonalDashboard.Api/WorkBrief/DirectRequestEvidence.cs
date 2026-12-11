using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal static partial class DirectRequestEvidence
{
    private const string WorkVerb = @"(?:answer|reply|respond|follow up|get back|confirm|decide|check|find|send|share|deliver|draft|write|design|draw|prepare|create|build|update|provide|organise|organize|schedule|finish|take care of|sort out|look into|bring)";
    [GeneratedRegex(@"(?:^\s*|[.!?;]\s+)(?:(?:yes|yep|sure|okay|ok)[,\s]+)?(?:I(?:['’]ll| will)|will)\s+add\s+(?:my\s+)?(?:comments?|feedback|notes?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddOwnFeedback();
    [GeneratedRegex(@"\b(?:I owe you|I['’]m (?:working on|designing|drafting)|(?:I(?:['’]ll| will| shall| intend to| plan to| promise to|['’]m going to)|let me|will)\s+(?:(?:also|personally|definitely)\s+)?" + WorkVerb + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OwnerCommitment();

    internal static bool IsCommitment(string text) => OwnerCommitment().IsMatch(text) || AddOwnFeedback().IsMatch(text);

    internal static bool Matches(BriefDirectStatement statement, string actor, string quote, string title)
    {
        if (!string.Equals(statement.Actor, actor, StringComparison.OrdinalIgnoreCase)) return false;
        var at = statement.Text.IndexOf(quote, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        // Check the surrounding sentence as well. A short quote like “before noon” could otherwise
        // disguise a request to review a pull request. Other requests in the conversation stay eligible.
        const string boundaries = ".!?;\n";
        int start = at, end = at + quote.Length;
        while (start > 0 && !boundaries.Contains(statement.Text[start - 1])) start--;
        if (!boundaries.Contains(statement.Text[end - 1]))
        {
            while (end < statement.Text.Length && !boundaries.Contains(statement.Text[end])) end++;
            if (end < statement.Text.Length) end++;
        }
        var sentence = statement.Text[start..end].Trim();
        return !DirectWorkActions.IsExcludedTask(title, sentence) &&
            (statement.IsOwner ? IsCommitment(sentence) : DirectWorkActions.IsIncomingRequest(sentence));
    }
}
