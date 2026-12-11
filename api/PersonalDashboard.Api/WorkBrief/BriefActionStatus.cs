namespace PersonalDashboard.Api.WorkBrief;

internal static class BriefActionStatus
{
    internal const string Unverified = "A tracked suggestion was held back because its current status could not be verified.";

    // Recheck only actionable tracker items when the owner opens today's saved brief.
    // This does not read the inbox, run discovery, or call the model.
    internal static async Task<WorkBriefResult> RecheckAsync(WorkBriefResult brief, IHttpClientFactory clients,
        IConfiguration config, CancellationToken ct, TimeSpan? trackerTimeout = null)
    {
        if (brief.Day != WorkBriefGenerator.Today) return brief;
        using var client = clients.CreateClient("WorkBriefHttp");
        var lookup = new WorkTrackerLookup(client, config);
        var actions = (brief.First is null ? brief.Owe : brief.Owe.Prepend(brief.First)).Select(item => new {
            Item = item,
            References = item.TrackerReferences.Length > 0 ? item.TrackerReferences :
                lookup.References(item.Title + "\n" + item.Reason + "\n" + string.Join('\n', item.Sources.Select(s => s.Url))).Distinct().ToArray(),
        }).ToList();
        if (actions.All(a => a.References.Length == 0)) return brief;

        var warnings = new List<string>(brief.Warnings);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (trackerTimeout.HasValue) timeout.CancelAfter(trackerTimeout.Value);
        Dictionary<string, TrackerItem> states;
        HashSet<string> reviews;
        try
        {
            states = (await lookup.ReadAsync(actions.Where(a => !a.Item.IsRequestedReview).SelectMany(a => a.References),
                warnings, timeout.Token)).ToDictionary(t => t.Reference);
            reviews = await lookup.OutstandingReviewsAsync(actions.Where(a => a.Item.IsRequestedReview).SelectMany(a => a.References),
                warnings, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            // A previously open ticket may already be finished or claimed. Keep independently actionable saved items.
            var untracked = actions.Where(a => a.References.Length == 0 && !a.Item.IsRequestedReview).Select(a => a.Item).ToList();
            return brief with { First = untracked.FirstOrDefault(), Owe = untracked.Skip(1).ToList(),
                Warnings = [.. warnings, "Tracker checks timed out. Tracked work suggestions were held back."] };
        }
        var eligible = new List<BriefItem>();
        var progress = new List<BriefItem>(brief.InProgress);
        var seen = progress.SelectMany(item => item.Sources).Select(link => link.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unverified = false;
        foreach (var action in actions)
        {
            if (action.Item.IsRequestedReview)
            {
                if (action.References.Any(reviews.Contains)) eligible.Add(action.Item);
                continue;
            }
            var matches = action.References.Select(r => states.GetValueOrDefault(r)).ToList();
            if (matches.Any(t => t == null)) unverified = true;
            if (matches.All(t => t?.State == "open"))
            {
                eligible.Add(action.Item);
                continue;
            }
            foreach (var item in matches.OfType<TrackerItem>().Where(t => t.State == "active"))
            {
                if (!seen.Add(item.Link.Url)) continue;
                var provider = item.Reference.Contains('#') ? "GitHub" : "Jira";
                var evidence = BriefEvidence.Create(provider, item.Reference, item.Title, item.Link);
                progress.Add(new(evidence.Key, item.Title, $"{provider} now shows {item.Reference} in progress.", [item.Link]));
            }
        }
        if (unverified) warnings.Add(Unverified);
        return brief with { First = eligible.FirstOrDefault(), Owe = eligible.Skip(1).ToList(),
            InProgress = progress, Warnings = warnings.Distinct().ToList() };
    }
}
