using System.Text.Json;

namespace PersonalDashboard.Api.WorkBrief;

// Keep verified tracker state attached to its evidence even when the model cites only the email or Slack thread.
internal sealed class WorkBriefTrackers
{
    private readonly Dictionary<string, TrackerItem> items = [];
    private readonly Dictionary<string, BriefEvidence> trackerEvidence = [];
    private readonly Dictionary<string, string[]> relatedBySource = [];
    private readonly Dictionary<string, string[]> activePrsByTicket = [];
    private readonly Dictionary<string, List<BriefEvidence>> messages = [];
    private readonly WorkTrackerLookup lookup;

    internal WorkBriefTrackers(WorkTrackerLookup lookup, IEnumerable<TrackerItem> discovered, IEnumerable<TrackerItem> referenced,
        List<BriefEvidence> evidence)
    {
        this.lookup = lookup;
        foreach (var item in discovered) items[item.Reference] = item;
        foreach (var item in referenced)
        {
            // An exact issue read establishes closure, but omits a PR's reviewer relationship.
            if (items.TryGetValue(item.Reference, out var previous) && previous.State == "review" && item.State == "active") continue;
            if (previous != null && previous.State == item.State) continue;
            items[item.Reference] = item;
        }

        var links = new List<(string Ticket, string Pr)>();
        foreach (var item in items.Values)
        {
            bool github = item.Reference.Contains('#');
            var provider = github ? "GitHub" : "Jira";
            var excerpt = JsonSerializer.Serialize(new { reference = item.Reference, title = item.Title, state = item.State, relation = item.Link.Label });
            var source = BriefEvidence.Create(provider, item.Reference, excerpt, item.Link);
            trackerEvidence[item.Reference] = source;
            relatedBySource[source.Key] = [item.Reference];
            if (github && item.Link.Url.Contains("/pull/", StringComparison.Ordinal) && item.State is "active" or "review")
                foreach (var ticket in lookup.References(item.Title).Where(r => !r.Contains('#')).Distinct())
                    links.Add((ticket, item.Reference));
        }
        foreach (var ticket in links.GroupBy(link => link.Ticket))
            activePrsByTicket[ticket.Key] = ticket.Select(link => link.Pr).ToArray();

        foreach (var source in evidence)
        {
            var refs = lookup.References(source.Excerpt + "\n" + source.TrackerHints).Distinct()
                .Where(r => items.ContainsKey(r) || activePrsByTicket.ContainsKey(r)).ToArray();
            if (refs.Length == 0) continue;
            relatedBySource[source.Key] = refs;
            foreach (var reference in refs.Concat(refs.SelectMany(r => activePrsByTicket.GetValueOrDefault(r) ?? [])).Distinct())
            {
                if (!messages.TryGetValue(reference, out var list)) messages[reference] = list = [];
                list.Add(source);
            }
        }
        evidence.AddRange(trackerEvidence.Values);
    }

    internal IReadOnlyDictionary<string, string[]> SourceReferences => relatedBySource;

    internal string[] ActionReferences(List<TrackerItem> verified, string title, string reason, IEnumerable<BriefEvidence> sources)
    {
        if (verified.Count > 0) return verified.Select(item => item.Reference).Distinct().ToArray();
        var named = lookup.References(title + "\n" + reason).Distinct().ToArray();
        if (named.Length > 0) return named;
        // A paraphrased message can still refer to a tracker that was unreachable.
        return sources.SelectMany(s => lookup.References(s.Excerpt + "\n" + s.TrackerHints)).Distinct().ToArray();
    }

    // A concrete live status wins over a stale narrative about starting the same work.
    // Statuses from distinct PRs or tickets in a multi-item source must remain separate.
    internal bool TryResolveRow(List<string> sourceKeys, string title, string reason, out List<TrackerItem> verified)
    {
        verified = [];
        var cited = sourceKeys.Where(relatedBySource.ContainsKey).SelectMany(key => relatedBySource[key]).Distinct().ToList();
        var titleRefs = lookup.References(title).Distinct().ToList();
        // A generic citation cannot turn a known active, closed, or review item into a fresh recommendation.
        // A real review request still appears from its own verified tracker evidence.
        if (titleRefs.Except(cited).Any(r => activePrsByTicket.ContainsKey(r) || (items.TryGetValue(r, out var t) && t.State != "open")))
            return false;
        var named = titleRefs.Concat(lookup.References(reason)).Intersect(cited).ToList();
        foreach (var reference in named.Count > 0 ? named : cited)
        {
            if (items.TryGetValue(reference, out var item)) verified.Add(item);
            if ((item == null || item.State == "open") && activePrsByTicket.TryGetValue(reference, out var pulls))
                foreach (var pr in pulls) verified.Add(items[pr]);
        }
        return true;
    }

    internal IEnumerable<TrackerItem> Active => items.Values.Where(item => item.State == "active");
    internal IEnumerable<BriefItem> AssignedDesigns(HashSet<string> handled)
    {
        foreach (var tracker in items.Values.Where(t => t.State == "open" && !t.Reference.Contains('#') &&
            t.Link.Label.EndsWith(" · Assigned to you", StringComparison.Ordinal) &&
            DirectWorkActions.IsDesignDeliverable(t.Title) && !activePrsByTicket.ContainsKey(t.Reference)))
        {
            var evidence = trackerEvidence[tracker.Reference];
            if (handled.Contains(evidence.Key) || (messages.GetValueOrDefault(tracker.Reference) ?? []).Any(s => handled.Contains(s.Key))) continue;
            yield return new(evidence.Key, tracker.Title, $"Jira lists {tracker.Reference} in To Do and assigned to you.", [evidence.Link])
                { DirectRequestKind = "deliverable", RequestedBy = "Jira assignment", TrackerReferences = [tracker.Reference] };
        }
    }

    internal BriefItem? FromTracker(TrackerItem item, HashSet<string> handled)
    {
        var source = trackerEvidence[item.Reference];
        var related = messages.GetValueOrDefault(item.Reference) ?? [];
        if (handled.Contains(source.Key) || related.Any(s => handled.Contains(s.Key))) return null;
        var links = new[] { source.Link }.Concat(related.Select(s => s.Link)).DistinctBy(l => l.Url).Take(5).ToList();
        var reason = item.Reference.Contains('#')
            ? $"GitHub shows work underway on {item.Reference}."
            : $"Jira places {item.Reference} in an active status.";
        return new(source.Key, item.Title, reason, links);
    }
}
