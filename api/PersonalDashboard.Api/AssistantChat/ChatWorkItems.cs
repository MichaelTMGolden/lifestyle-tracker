using System.Text.Json;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatWorkItems
{
    internal const string Name = "find_work_brief_items";
    private const int PageSize = 20;
    internal static readonly object Definition = ChatActions.Tool(Name,
        "Search the saved work brief for a ticket, PR, person, handoff or action, or browse a whole list. Uses current tracker checks and agent overlays, without rereading inboxes. Use nextOffset for another page.",
        new {
            section = new { type = "string", @enum = new[] { "all", "first", "owe", "waiting", "in_progress", "finished" } },
            query = new { type = new[] { "string", "null" }, description = "Optional short text or ticket key." },
            offset = new { type = new[] { "integer", "null" }, description = "Zero or the offset of a later page." }
        }, "section", "query", "offset");

    internal static async Task<object> ReadAsync(AppDbContext db, IHttpClientFactory clients,
        IConfiguration config, JsonElement args, CancellationToken ct)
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
        if (section is not ("all" or "first" or "owe" or "waiting" or "in_progress" or "finished") || query.Length > 160)
            throw new JsonException();
        var brief = await WorkBriefEndpoints.ReadLatestAsync(db, clients, config, ct, TimeSpan.FromSeconds(12));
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
            .SelectMany(s => s.Items.Where(Matches).Select(item => (s.Name, Item: item))).ToArray();
        var items = hits.Skip(offset).Take(PageSize).Select(h => new { section = h.Name, item = ChatDayOverview.WorkItem(h.Item) });
        return new { available = true, brief.Day, brief.WorkRefreshedAt, stale = brief.Day != WorkBriefGenerator.Today,
            totalMatches = hits.Length, items, nextOffset = (long)offset + PageSize < hits.Length ? offset + PageSize : (int?)null,
            warnings = brief.Warnings.Take(6).Select(w => w[..Math.Min(w.Length, 200)]) };
    }
}
