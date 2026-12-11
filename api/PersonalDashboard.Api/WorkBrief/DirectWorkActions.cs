using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal static partial class DirectWorkActions
{
    private const string RequestLead = @"(?:^\s*|[.!?;]\s+|\b(?:please|(?:could|can|will|would) you|I need you to)\s+)";
    private const RegexOptions MatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(RequestLead + @"(?:" +
        @"(?:review|approve|merge|sign[ -]off(?: on)?|take a look at)\s+" +
        @"(?:(?:the|my|this|that|our|these|those|open|pending|outstanding|requested|assigned|new|latest|draft|GitHub)\s+)*" +
        @"(?:PRs?\b|pull[ -]requests?\b|changesets?\b|code(?:\s+changes?)?\b|https://github\.com/[^/\s]+/[^/\s]+/pull/\d+)|" +
        @"(?:clear|work through|check|handle|catch up on|complete)\s+(?:(?:the|your|outstanding|pending)\s+)*(?:code reviews?|PR reviews?|review queue)\b|" +
        @"(?:code review|PR review|pull request review|requested review)s?(?:\s+(?:queue|request|for|on)\b|\s*#?\d*\s*$)|" +
        @"(?:PRs?|pull[ -]requests?)\s*#?\d*\s+(?:needs?|awaits?|is awaiting|is ready for|for)\s+(?:your\s+|a\s+)?(?:review|approval)\b)", MatchOptions)]
    private static partial Regex CodeReview();

    [GeneratedRegex(RequestLead + @"(?:triage|investigate|acknowledge|silence|dismiss|clear|resolve|monitor|check|handle|respond to|follow up on|look (?:at|into))\s+" +
        @"(?:(?:the|a|an|new|recent|recurring|latest|open|unresolved|active|outstanding|triggered|incoming|firing|automated|urgent|critical|" +
        @"deployment|prod(?:uction)?|Google|GCP|Cloud|Run|service|server|error|security|billing|monitoring|Sentry|PagerDuty|Grafana)\s+)*" +
        @"(?:alarms?|alerts?)\b(?!\s+(?:design|layout|copy|wording|mockup|wireframe)\b)", MatchOptions)]
    private static partial Regex AlertTriage();

    [GeneratedRegex(@"^(?:check|see|assess|determine|confirm|consider|decide)\s+(?:whether|if)\b.{0,130}\b" +
        @"(?:needs? (?:a |any )?follow[ -]?up|follow[ -]?up (?:is|might be) (?:needed|required)|anything (?:else )?is needed)\b", MatchOptions)]
    private static partial Regex SpeculativeFollowup();

    [GeneratedRegex(@"\b(?:no (?:action|reply|response|follow[ -]?up) (?:is )?(?:needed|required|necessary)|" +
        @"(?:no need|you (?:don['’]t|do not) need) to (?:act|reply|respond|follow[ -]?up)|" +
        @"let me know if (?:you have (?:any )?questions|anything (?:comes up|changes)|you need (?:anything|help)))\b", MatchOptions)]
    private static partial Regex NoActionNeeded();

    [GeneratedRegex(@"\b(?:(?:can|could|will|would|did|have) you\b|(?:need|want|would like) (?:you to|your (?:input|feedback|decision|approval|help|answer|advice))\b|" +
        @"(?:looking|waiting) for your (?:input|feedback|decision|approval|answer)\b|(?:up to|over to) you\b)|" +
        @"(?:^|[,;]\s*)(?:(?:please|kindly)\s+)?(?:send|share|deliver|draft|create|design|write|provide|choose|pick|select|decide|confirm|" +
        @"approve|reply|respond|answer|tell|clarify|let (?:me|us) know|advise|prepare|review|implement|fix|update|check|book|schedule)" +
        @"\s+(?!(?:on|is|was|has been|will be|complete|completed|done|ready|approved|sent|shipped|merged|deployed|underway)\b)", MatchOptions)]
    private static partial Regex DirectedAsk();

    [GeneratedRegex(@"\b(?:which|what|when|who|where|why|how|should|shall|do|does|did|are|is|any|can|could|would|will|have|has)\b[^!?]*\?", MatchOptions)]
    private static partial Regex DirectQuestion();

    // A verified ask or promise can still be mislabeled by the model. Implementation is never
    // a separate owner obligation merely because its generated category is “reply” or “decision”.
    [GeneratedRegex(@"^(?:(?:reply|respond|answer|tell|email|message|explain|clarify|confirm|advise|choose|decide|select|approve|decline|" +
        @"accept|reject|pick|sign[ -]off|weigh in)\b|(?:give|provide|send|share)\b.{0,80}\b(?:feedback|input|decision|approval|answer)\b|" +
        @"let\b.{0,60}\bknow\b|(?:decision|feedback|approval)\s+(?:on|for|about)\b|" +
        @"(?:review|evaluate)\b.{0,80}\b(?:mockups?|wireframes?|designs?|proposals?|options?)\b)", MatchOptions)]
    private static partial Regex OwnerResponse();

    // A concrete handoff of a separate artifact can still be owed while implementation is owned.
    [GeneratedRegex(@"^(?:send|share|deliver|forward|provide)\b.{0,100}\b" +
        @"(?:mockups?|wireframes?|designs?|drafts?|notes?|links?|summar(?:y|ies)|reports?|specs?|proposals?|answers?|files?|copies|copy|estimates?|schedules?)\b", MatchOptions)]
    private static partial Regex IndependentDeliverable();

    [GeneratedRegex(@"^(?:design\s+(?:the|an?|our|new)\s+\S|" +
        @"(?:create|draft|prepare|write|draw|design|deliver|share|produce|update|finali[sz]e)\s+.{0,80}\b" +
        @"(?:designs?|wireframes?|mockups?|prototypes?|design (?:specifications?|specs?|brief|document))\b|" +
        @"(?:(?:UX|UI|technical|product|interaction|visual)\s+)?(?:wireframes?|mockups?|prototypes?|design(?:s for| (?:brief|document|specs?)))\b)", MatchOptions)]
    private static partial Regex DesignDeliverable();

    // “Design system” often names a component rather than an assignment to produce a design.
    // Applying an existing design is also implementation work, even if its title names a mockup.
    [GeneratedRegex(@"^(?:(?:UX|UI)\s+)?design[ -]system\b|" +
        @"\b(?:to|and|then)\s+(?:fix|implement|deploy|merge|apply|integrate|match|reflect|align with)\b", MatchOptions)]
    private static partial Regex DesignImplementation();

    internal static bool IsDesignDeliverable(string title) =>
        DesignDeliverable().IsMatch(title.Trim()) && !DesignImplementation().IsMatch(title.Trim());

    private static bool HumanSource(BriefSource source) =>
        Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        (uri.Host == "mail.google.com" || uri.Host.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase));

    private static bool VerifiedSource(BriefItem item) => item.RequestedBy == "Jira assignment"
        ? item.DirectRequestKind == "deliverable" && IsDesignDeliverable(item.Title) &&
            item.TrackerReferences.Length == 1 && item.Sources.Any(s =>
                Uri.TryCreate(s.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
                uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.Equals("/browse/" + item.TrackerReferences[0], StringComparison.OrdinalIgnoreCase))
        : item.Sources.Any(HumanSource);

    internal static bool IsExcludedTask(string title, string verifiedQuote) =>
        SpeculativeFollowup().IsMatch(title.Trim()) || CodeReview().IsMatch(title) || CodeReview().IsMatch(verifiedQuote) ||
        AlertTriage().IsMatch(title) || AlertTriage().IsMatch(verifiedQuote);

    internal static bool IsIncomingRequest(string sentence) =>
        !NoActionNeeded().IsMatch(sentence) && (DirectedAsk().IsMatch(sentence.Trim()) || DirectQuestion().IsMatch(sentence));

    internal static bool IsIndependent(BriefItem item) =>
        item.RequestedBy != "Jira assignment" && !IsExcludedTask(item.Title, "") &&
            ((item.DirectRequestKind is "reply" or "decision" &&
                (OwnerResponse().IsMatch(item.Title.Trim()) || DirectQuestion().IsMatch(item.Title))) ||
            (item.DirectRequestKind == "deliverable" && IndependentDeliverable().IsMatch(item.Title.Trim())));

    internal static WorkBriefResult Filter(WorkBriefResult brief)
    {
        var actions = (brief.First == null ? brief.Owe : brief.Owe.Prepend(brief.First))
            .Where(item => item.DirectRequestKind is "reply" or "decision" or "deliverable" &&
                !item.IsRequestedReview && item.AgentLog == null && VerifiedSource(item) && !IsExcludedTask(item.Title, ""))
            .ToList();
        return brief with { First = actions.FirstOrDefault(), Owe = actions.Skip(1).ToList() };
    }
}
