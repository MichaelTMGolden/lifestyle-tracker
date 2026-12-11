using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatWorkItems
{
    internal const string Name = "find_work_brief_items";
    private const int PageSize = 20;
    internal static readonly object Definition = ChatActions.Tool(Name,
        "Search the saved work brief for a person, ticket, handoff or action. The promises list contains work promises explicitly tracked by the owner that are still open. The answered list contains verified Slack follow-ups with dates and source links. Use nextOffset for another page.",
        new {
            section = new { type = "string", @enum = new[] { "all", "first", "owe", "waiting", "in_progress", "finished", "answered", "promises" } },
            query = new { type = new[] { "string", "null" }, description = "A requester, topic, date, ticket key, or null for all. In answered, words can span the name and question." },
            offset = new { type = new[] { "integer", "null" }, description = "Zero or the offset of a later page." }
        }, "section", "query", "offset");

    internal static async Task<object> ReadAsync(AppDbContext db, IHttpClientFactory clients,
        IConfiguration config, JsonElement args, CancellationToken ct, string? answeredQuestion = null)
    {
        if (!args.TryGetProperty("section", out var sectionValue) || sectionValue.ValueKind != JsonValueKind.String ||
            !args.TryGetProperty("query", out var queryValue) || queryValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) ||
            !args.TryGetProperty("offset", out var offsetValue) || args.EnumerateObject().Count() != 3)
            throw new JsonException();
        var offset = 0;
        if (offsetValue.ValueKind != JsonValueKind.Null &&
            (offsetValue.ValueKind != JsonValueKind.Number || !offsetValue.TryGetInt32(out offset) || offset < 0))
            throw new JsonException();
        var section = sectionValue.GetString();
        var query = queryValue.GetString()?.Trim() ?? "";
        if (section is not ("all" or "first" or "owe" or "waiting" or "in_progress" or "finished" or "answered" or "promises") || query.Length > 160)
            throw new JsonException();
        var brief = section == "answered" ? (await DailyBriefRefresh.ReadSnapshotAsync(db, ct))?.Brief
            : await WorkBriefEndpoints.ReadLatestAsync(db, clients, config, ct, TimeSpan.FromSeconds(12));
        if (brief == null) return new { available = false, reason = "There is no saved brief yet." };

        var sections = new (string Name, IEnumerable<BriefItem> Items)[] {
            ("first", brief.First == null ? [] : [brief.First]),
            ("owe", section == "owe" ? ChatDayOverview.YouOwe(brief) : brief.Owe), ("waiting", brief.Waiting),
            ("in_progress", brief.InProgress), ("finished", brief.AgentFinished)
        };
        bool Includes(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        bool Matches(BriefItem item) => Includes(item.Title) || Includes(item.Reason) || Includes(item.RequestedBy) || Includes(item.AgentLog?.Ticket) ||
            Includes(item.AgentLog?.Agent) || Includes(item.AgentLog?.Note) || item.Sources.Any(s => Includes(s.Label)) ||
            item.TrackerReferences.Any(Includes);
        var hits = sections.Where(s => section == "all" || s.Name == section)
            .SelectMany(s => s.Items.Where(Matches).Select(item => new { section = s.Name, item = ChatDayOverview.WorkItem(item) })).ToList();
        if (section is "promises" or "all")
            hits.AddRange(brief.Promises.Where(p => Includes(p.Title) || Includes(p.SourceTitle))
                .Select(p => new { section = "promises", item = (object?)p }));
        if (section is "answered" or "all")
            hits.AddRange(FindAnswered(brief.VerifiedSlackFollowUps, answeredQuestion ?? query, rankCandidates: answeredQuestion != null)
                .Select(r => new { section = "answered", item = (object?)r }));
        var items = hits.Skip(offset).Take(PageSize);
        return new { available = true, brief.Day, brief.WorkRefreshedAt, stale = brief.Day != WorkBriefGenerator.Today,
            totalMatches = hits.Count, items, nextOffset = (long)offset + PageSize < hits.Count ? offset + PageSize : (int?)null,
            warnings = brief.Warnings.Take(6).Select(w => w[..Math.Min(w.Length, 200)]) };
    }

    // History questions can span several clauses. Prepare this read before asking the model for its
    // answer so it sees the saved proof even if it would otherwise guess that it cannot see Slack.
    internal static bool IsAnsweredLookup(string question) => Regex.IsMatch(question,
        @"\b(?:(?:did|have|when did|who did|what did) I (?:already |ever )?(?:reply|respond|answer|follow[ -]?up|get back|replied|responded|answered|followed[ -]?up|got(?:ten)? back)\b|(?:my |I['’]ve |I have )?(?:answered|verified) (?:work[ -]brief (?:items?|questions?)|Slack (?:questions?|replies|follow[ -]?ups?)|follow[ -]?ups?)\b|(?:who|what) (?:have I|I) followed[ -]?up\b|(?:who|what) I (?:replied|responded) to\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
        !Regex.IsMatch(question, @"\b(?:and|then|also) (?:please |can you )?(?:write|draft|log|mark|delete|schedule|create|add|send)\b|\b(?:email|gmail)\b(?!.*\bSlack\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static HashSet<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{Nd}]+")
        .Select(m => m.Value).Where(w => w.Length > 1 && !SearchBoilerplate.Contains(w))
        .Select(w => w.Length > 5 && w.EndsWith("ing", StringComparison.Ordinal) ? w[..^3] :
            w.Length > 3 && w.EndsWith('s') ? w[..^1] : w).ToHashSet(StringComparer.Ordinal);

    private static readonly HashSet<string> SearchBoilerplate = new((
        "about after all already am an and answer answered answers any are as asked at back be before brief by can " +
        "could did do does ever find follow followed for from get give got had has have how in is it item items " +
        "latest link list look me message my of on or our please question questions recent replied replies reply " +
        "respond responded saved search see show slack tell that the their there these this to up verified was we " +
        "were what when whether which who with work would you your").Split(' '), StringComparer.Ordinal);

    internal static IEnumerable<VerifiedSlackFollowUp> FindAnswered(IEnumerable<VerifiedSlackFollowUp> records, string query, bool rankCandidates)
    {
        const string month = @"(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|jun(?:e)?|jul(?:y)?|aug(?:ust)?|sep(?:tember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)";
        const string day = @"\d{1,2}(?:st|nd|rd|th)?";
        // Keep the month and day together so a question asked on Nov 25 and answered on Dec 1
        // cannot be returned as a confirmed match to Dec 25.
        var dates = new List<string>();
        var undated = Regex.Replace(query, $@"\b(?:\d{{4}}-\d{{2}}-\d{{2}}|(?:{month}\s+{day}|{day}\s+{month})(?:,?\s+\d{{4}})?)\b", match => {
            var value = Regex.Replace(match.Value, @"(?<=\d)(?:st|nd|rd|th)\b", "", RegexOptions.IgnoreCase);
            if (!DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)) return match.Value;
            dates.Add(date.ToString(Regex.IsMatch(value, @"\b\d{4}\b") ? "yyyy-MM-dd" : "MM-dd", CultureInfo.InvariantCulture));
            return " ";
        }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // A shared topic isn't evidence for a different named person. Bind an explicit recipient
        // before ranking natural-language candidates. A short tool query already requires every term.
        var recipient = rankCandidates ? Regex.Match(query,
            @"\b(?i:(?:reply|respond|get back) to|(?:work[ -]brief )?items? for|follow[ -]?up with)\s+(?<name>\p{Lu}[\p{L}-]+(?:\s+\p{Lu}[\p{L}-]+)?)").Groups["name"].Value : "";
        var recipientWords = Words(recipient);
        var terms = Words(undated);
        var scored = records.Select(record => {
            var name = Words(record.RequestedBy ?? "");
            var evidence = Words(record.Question);
            evidence.UnionWith(name);
            var localDates = new[] { record.AskedAt, record.RepliedAt }.Select(d => TimeZoneInfo.ConvertTime(d, WorkCalendar.Dublin)).ToArray();
            foreach (var local in localDates)
            {
                evidence.UnionWith(Words(local.ToString("yyyy MMM MMMM dddd", CultureInfo.InvariantCulture)));
            }
            var hits = terms.Count(evidence.Contains);
            var dateMatches = dates.All(d => localDates.Any(dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).EndsWith(d, StringComparison.Ordinal)));
            return (Record: record, Hits: hits, Score: hits + 2 * terms.Count(name.Contains),
                MatchesFilters: dateMatches && recipientWords.IsSubsetOf(name));
        });
        return scored.Where(r => r.MatchesFilters && (terms.Count == 0 || (rankCandidates ? r.Hits > 0 : r.Hits == terms.Count)))
            .OrderByDescending(r => r.Score).ThenByDescending(r => r.Record.RepliedAt).Select(r => r.Record);
    }
}
