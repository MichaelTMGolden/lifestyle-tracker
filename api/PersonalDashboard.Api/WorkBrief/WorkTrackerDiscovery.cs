using System.Text.Json;
using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkTrackerLookup
{
    private const int DiscoveryLimit = 20;
    private const int MaxDiscoveryScopes = 100;

    private sealed class Listing
    {
        internal List<TrackerItem> Items { get; } = [];
        internal HashSet<string> Warnings { get; } = [];
        internal bool Read { get; set; }
    }

    internal async Task<List<TrackerItem>> DiscoverAsync(List<string> warnings, CancellationToken ct, List<string>? sourcesRead = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var github = DiscoverGitHubAsync(budget.Token, ct);
        var jira = DiscoverJiraAsync(budget.Token, ct);
        await Task.WhenAll(github, jira);
        ct.ThrowIfCancellationRequested();

        var all = new List<TrackerItem>();
        foreach (var (provider, result) in new[] { ("GitHub", await github), ("Jira", await jira) })
        {
            if (result.Read && sourcesRead?.Contains(provider) == false) sourcesRead.Add(provider);
            warnings.AddRange(result.Warnings);
            all.AddRange(result.Items);
        }
        // A review request has a specific next action even though implementation is already underway.
        return all.OrderByDescending(item => item.State == "review").DistinctBy(item => item.Reference).ToList();
    }

    internal async Task<HashSet<string>> OutstandingReviewsAsync(IEnumerable<string> references, List<string> warnings, CancellationToken ct)
    {
        var reviewRepos = references.Select(r => r.Split('#')[0]).Where(repos.Contains).Distinct().ToArray();
        if (reviewRepos.Length == 0) return [];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await DiscoverGitHubAsync(budget.Token, ct, reviewRepos);
        warnings.AddRange(result.Warnings);
        return result.Items.Select(i => i.Reference).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<Listing> DiscoverGitHubAsync(CancellationToken budget, CancellationToken caller, string[]? reviewRepos = null)
    {
        var result = new Listing();
        if (repos.Count == 0 || string.IsNullOrWhiteSpace(config["WORK_GITHUB_TOKEN"])) return result;
        var groups = (reviewRepos ?? repos.Order(StringComparer.Ordinal).ToArray()).Take(MaxDiscoveryScopes).Chunk(25).ToArray();
        if (reviewRepos == null && repos.Count > MaxDiscoveryScopes)
            result.Warnings.Add($"GitHub discovery covered the first {MaxDiscoveryScopes} configured repositories.");

        foreach (var (filter, relation) in new[] {
            ("is:pr review-requested:@me", "Review requested"),
            ("is:pr author:@me", "Your pull request"),
            ("is:issue assignee:@me", "Assigned to you")
        })
        {
            if (reviewRepos != null && relation != "Review requested") continue;
            var matches = new List<(TrackerItem Item, string Updated)>();
            foreach (var group in groups)
            {
                var q = $"is:open {filter} " + string.Join(' ', group.Select(repo => "repo:" + repo));
                using var request = GitHubRequest($"https://api.github.com/search/issues?q={Uri.EscapeDataString(q)}&sort=updated&order=desc&per_page={DiscoveryLimit}");
                try
                {
                    using var response = await FetchAsync(request, budget);
                    var root = response.RootElement;
                    var items = root.GetProperty("items").EnumerateArray().ToArray();
                    if (!root.GetProperty("total_count").TryGetInt32(out int total) || total < 0)
                        throw new JsonException("Invalid GitHub search count.");
                    if (root.GetProperty("incomplete_results").GetBoolean())
                        result.Warnings.Add("GitHub returned partial search results.");
                    if (total > items.Length)
                        result.Warnings.Add($"GitHub shows up to {DiscoveryLimit} recently updated items per search.");
                    foreach (var row in items.Take(DiscoveryLimit))
                    {
                        var item = GitHubSearchItem(row, relation, group);
                        if (item != null) matches.Add((item, row.Str("updated_at")));
                    }
                    result.Read = true;
                }
                catch (Exception ex) when (WorkBriefSources.IsReadFailure(ex, caller))
                {
                    result.Warnings.Add($"GitHub could not finish this search: {relation}.");
                }
            }
            if (matches.Count > DiscoveryLimit)
                result.Warnings.Add($"GitHub shows up to {DiscoveryLimit} recently updated items per search.");
            result.Items.AddRange(matches.OrderByDescending(m => m.Updated, StringComparer.Ordinal)
                .DistinctBy(m => m.Item.Reference).Take(DiscoveryLimit).Select(m => m.Item));
        }
        return result;
    }

    private static TrackerItem? GitHubSearchItem(JsonElement row, string relation, string[] group)
    {
        const string prefix = "https://api.github.com/repos/";
        var repoUrl = row.Str("repository_url");
        if (!repoUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var repo = repoUrl[prefix.Length..].ToLowerInvariant();
        if (!group.Contains(repo, StringComparer.OrdinalIgnoreCase) || row.Str("state") != "open") return null;
        if (!row.TryGetProperty("number", out var number) || !number.TryGetInt32(out int id) || id < 1) return null;
        bool pr = row.TryGetProperty("pull_request", out var prInfo) && prInfo.ValueKind == JsonValueKind.Object;
        if (pr != (relation != "Assigned to you")) return null;
        var url = $"https://github.com/{repo}/{(pr ? "pull" : "issues")}/{id}";
        if (!url.Equals(row.Str("html_url"), StringComparison.OrdinalIgnoreCase)) return null;
        var reference = $"{repo}#{id}";
        var state = relation switch
        {
            "Review requested" => "review",
            "Your pull request" => "active",
            _ when row.Array("labels").Any(l => ActiveIssueLabel(l.Str("name"))) => "active",
            _ => "open"
        };
        return new(reference, Title(row.Str("title")), state, new($"GitHub · {relation} · {reference}", url));
    }

    private async Task<Listing> DiscoverJiraAsync(CancellationToken budget, CancellationToken caller)
    {
        var result = new Listing();
        if (projects.Count == 0 || !JiraConfigured()) return result;
        var scope = projects.Order(StringComparer.Ordinal).Take(MaxDiscoveryScopes).ToHashSet(StringComparer.Ordinal);
        if (projects.Count > MaxDiscoveryScopes)
            result.Warnings.Add($"Jira discovery covered the first {MaxDiscoveryScopes} configured projects.");
        // A busy backlog must not crowd older, still-active assignments out of the brief.
        var active = ReadJiraCategoryAsync(scope, "In Progress", "active", 50, budget, caller);
        var todo = ReadJiraCategoryAsync(scope, "To Do", "open", DiscoveryLimit, budget, caller);
        foreach (var category in await Task.WhenAll(active, todo))
        {
            result.Read |= category.Read;
            result.Items.AddRange(category.Items);
            result.Warnings.UnionWith(category.Warnings);
        }
        return result;
    }

    private async Task<Listing> ReadJiraCategoryAsync(HashSet<string> scope, string category, string expectedState,
        int limit, CancellationToken budget, CancellationToken caller)
    {
        var result = new Listing();
        var jql = $"assignee = currentUser() AND project in ({string.Join(',', scope.Select(p => $"\"{p}\""))}) AND statusCategory = \"{category}\" ORDER BY updated DESC";
        var query = $"search/jql?jql={Uri.EscapeDataString(jql)}&fields=summary,status";
        var capped = $"Showing the {limit} most recently updated assigned Jira tickets in {category}. More matched this search.";
        var seenTokens = new HashSet<string>();
        var seenKeys = new HashSet<string>();
        string token = "";
        try
        {
            // Jira may return a short page even though more results are available.
            for (int page = 1; page <= limit; page++)
            {
                var paging = token.Length == 0 ? "" : "&nextPageToken=" + Uri.EscapeDataString(token);
                using var request = JiraRequest($"{query}&maxResults={limit - result.Items.Count}{paging}");
                using var response = await FetchAsync(request, budget);
                var root = response.RootElement;
                foreach (var row in root.GetProperty("issues").EnumerateArray())
                {
                    string key = row.Str("key").ToUpperInvariant();
                    if (!Regex.IsMatch(key, "^" + KeyPattern + "$") || !scope.Contains(key[..key.LastIndexOf('-')]) || !seenKeys.Add(key)) continue;
                    var item = ParseJiraItem(key, row);
                    if (item.State != expectedState) continue;
                    if (result.Items.Count >= limit)
                    {
                        result.Warnings.Add(capped);
                        break;
                    }
                    result.Items.Add(item with { Link = item.Link with { Label = item.Link.Label + " · Assigned to you" } });
                }
                bool? isLast = root.TryGetProperty("isLast", out var last) ? last.GetBoolean() : null;
                token = root.Str("nextPageToken");
                result.Read = true;
                if (isLast == true || (token.Length == 0 && isLast == null)) break;
                if (result.Items.Count == limit)
                {
                    result.Warnings.Add(capped);
                    break;
                }
                if (page == limit || token.Length is 0 or > 4096 || !seenTokens.Add(token))
                {
                    result.Warnings.Add($"Jira returned a partial list of assigned tickets in {category} ({result.Items.Count} read).");
                    break;
                }
            }
        }
        catch (Exception ex) when (WorkBriefSources.IsReadFailure(ex, caller))
        {
            result.Warnings.Add($"Jira could not finish checking assigned tickets in {category} ({result.Items.Count} read).");
        }
        return result;
    }
}
