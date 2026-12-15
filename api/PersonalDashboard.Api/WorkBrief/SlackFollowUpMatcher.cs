using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

// Fast paths for a directly anchored exchange. More distant replies need the meaning
// of both messages checked together, even when they share words or a thread.
internal static class SlackFollowUpMatcher
{
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase) {
        "about", "after", "also", "before", "check", "choose", "confirm", "could", "directly", "does",
        "from", "have", "just", "know", "like", "need", "please", "reply", "send", "share", "should",
        "some", "than", "that", "them", "then", "there", "they", "think", "this", "tomorrow", "want",
        "what", "when", "where", "which", "will", "with", "would", "your"
    };

    internal static bool Decide(string ask, string answer, bool adjacent, bool threaded)
    {
        if ((!adjacent && !threaded) || string.IsNullOrWhiteSpace(ask) || string.IsNullOrWhiteSpace(answer)) return false;
        // Strip Slack markup before comparing words. A quoted question or shared mention isn't reply evidence.
        ask = Plain(ask);
        answer = Plain(answer);
        if (ask.Length == 0 || answer.Length == 0 || answer.Contains('?') ||
            Is(answer, @"\b(?:fyi|unrelated|new topic|separately|by the way|on another note)\b")) return false;

        if (Is(answer, @"^(?:yes|no|yep|yeah|nope|sure|correct|agreed|approved|absolutely|okay|ok)[.!\s]*$"))
            return Is(ask, @"\b(?:can|could|would|will|should|do|did|are|is|have)\s+(?:you|we|i|it|that|this)\b") &&
                !Is(ask, @"\b(?:which|what|when|where|why|how|or|versus)\b");

        // In-thread conversational status-quo approvals (e.g. "I'm happy", "Fine by me", "Works for me")
        // confirm the proposed date/plan even when the ask phrased a status-quo check ("ready by 15 Jan or pushed back?").
        if (threaded &&
            Is(answer, @"^(?:(?:yes|yep|yeah|sure|ok|okay)[,!.\s]+)?(?:i'?m happy(?: with (?:that|this|it|the current[\w\s]*))?|happy (?:with (?:that|this|it)|as is|to hold)|fine (?:by|with) me|works for me|good (?:with me|as is)|all good(?: here| with me)?|keep (?:it|that)(?: as is)?|let'?s (?:hold|stick with (?:that|it)))[.!,\s]*$") &&
            !Is(ask, @"\b(?:which|what|when|where|why|how)\b"))
            return true;

        if (Is(ask, @"\b(?:when|what time|which day)\b") &&
            Is(answer, @"^(?:(?:on|at|by|this|next)\s+)?(?:today|tomorrow|morning|afternoon|monday|tuesday|wednesday|thursday|friday|saturday|sunday|\d{1,2}(?::\d\d|\s?[ap]m))[.!\s]*$"))
            return true;

        if (Is(ask, @"\b(?:send|share)\b") &&
            Is(answer, @"^(?:(?:yes|yep|sure)[, ]+)?(?:i(?:'ve| have)\s+)?(?:sent|shared)\s+(?:it|that|them)[.!\s]*$"))
            return true;

        // Only accept an explicit action/choice with a shared subject on this shortcut.
        // Overlapping nouns alone also occur in questions, status chatter and reminders.
        if (Is(answer, @"\b(?:will|i'll)\b") &&
            !Is(ask, @"\b(?:(?:can|could|would|will) you (?:please )?(?:send|share|add|join|write|provide|prepare|post|leave)|(?:do|would) you (?:want|prefer|like))\b"))
            return false;
        if (!Is(answer, @"^(?:(?:yes|no|yep|sure)[, ]+)?(?:(?:i'll|i will|will) (?:add|send|share|leave|join|post|provide|write)|i (?:prefer|chose|picked|sent|shared|added|left|posted|approve)|(?:let's )?(?:use|choose|go with))\b"))
            return false;
        var terms = TopicWords(ask).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TopicWords(answer).Any(terms.Contains);
    }

    private static string Plain(string value) => Regex.Replace(
        string.Join(" ", value.Split('\n').Where(line => !line.TrimStart().StartsWith('>'))),
        "<[^>]+>", " ").Replace('’', '\'').Trim();

    private static IEnumerable<string> TopicWords(string text) => Regex.Matches(text, @"[\p{L}\p{N}][\p{L}\p{N}-]{3,}")
        .Select(m => m.Value).Where(word => !CommonWords.Contains(word));

    private static bool Is(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
