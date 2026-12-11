using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed record TrackerItem(string Reference, string Title, string State, BriefSource Link);

internal sealed partial class WorkTrackerLookup(HttpClient client, IConfiguration config)
{
    private const int ReferenceLimit = 20;
    private const string RepoPattern = @"[A-Za-z0-9-]{1,39}/[A-Za-z0-9_.-]{1,100}";
    private const string KeyPattern = @"[A-Za-z][A-Za-z0-9_]{0,40}-[1-9][0-9]{0,9}";
    private static readonly Regex ExcerptReference = new(
        @"https?://[^\s<>|""']+|(?<![\w./#-])(?:" + RepoPattern + @"#[1-9][0-9]{0,9}|" + KeyPattern + @")(?![\w-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex GitHubPath = new("^/(?<repo>" + RepoPattern + ")/(?:pull|issues)/(?<number>[1-9][0-9]{0,9})(?:/|$)");
    private static readonly Regex JiraPath = new("/(?:browse|issues)/(?<key>" + KeyPattern + ")/?$");
    private readonly HashSet<string> repos = AllowedRepos(config);
    private readonly HashSet<string> projects = AllowedProjects(config);
    private readonly string jiraHost = (config["WORK_JIRA_SITE"] ?? "").Trim().ToLowerInvariant();

    private static string[] Entries(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static HashSet<string> AllowedRepos(IConfiguration config) =>
        Entries(config["WORK_GITHUB_REPOS"]).Where(r => Regex.IsMatch(r, "^" + RepoPattern + "$") && r.Split('/')[1] is not ("." or ".."))
            .Select(r => r.ToLowerInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> AllowedProjects(IConfiguration config) =>
        Entries(config["WORK_JIRA_PROJECTS"]).Where(p => Regex.IsMatch(p, "^[a-zA-Z][a-zA-Z0-9_]{0,40}$"))
            .Select(p => p.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static bool IsGitHubConfigured(IConfiguration config) =>
        AllowedRepos(config).Count > 0 && !string.IsNullOrWhiteSpace(config["WORK_GITHUB_TOKEN"]);

    internal static bool IsJiraConfigured(IConfiguration config) =>
        AllowedProjects(config).Count > 0 && JiraCredentialsConfigured(config);

    // Only the identifier survives parsing. Requests are built from fixed provider API hosts.
    internal IEnumerable<string> References(string text)
    {
        foreach (Match match in ExcerptReference.Matches(text))
        {
            string reference = match.Value;
            if (reference.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(reference.TrimEnd('.', ',', ';', ':', ')', ']', '}'), UriKind.Absolute, out var url)
                    || url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0) continue;
                if (url.IdnHost == "github.com" && GitHubPath.Match(url.AbsolutePath) is { Success: true } gh)
                    reference = gh.Groups["repo"].Value + "#" + gh.Groups["number"].Value;
                else if (url.IdnHost == jiraHost && JiraPath.Match(url.AbsolutePath) is { Success: true } jira)
                    reference = jira.Groups["key"].Value;
                else continue;
            }
            int hash = reference.IndexOf('#');
            if (hash > 0)
            {
                if (repos.Contains(reference[..hash])) yield return reference.ToLowerInvariant();
            }
            else if (projects.Contains(reference[..reference.LastIndexOf('-')]))
            {
                yield return reference.ToUpperInvariant();
            }
        }
    }

    internal async Task<List<TrackerItem>> ReadAsync(IEnumerable<string> excerpts, List<string> warnings, CancellationToken ct)
    {
        var references = excerpts.SelectMany(References).Distinct().Take(ReferenceLimit + 1).ToList();
        if (references.Count > ReferenceLimit)
            warnings.Add($"Only the first {ReferenceLimit} referenced GitHub and Jira items were checked.");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        var items = new List<TrackerItem>();
        var problems = new HashSet<string>();
        async Task<(TrackerItem? Item, string? Warning)> Read(string reference)
        {
            bool github = reference.Contains('#');
            string source = github ? "GitHub" : "Jira";
            if (github ? string.IsNullOrWhiteSpace(config["WORK_GITHUB_TOKEN"]) : !JiraConfigured())
                return (null, $"{source} status checks need server setup.");
            try
            {
                var item = github ? await ReadGitHubAsync(reference, budget.Token) : await ReadJiraAsync(reference, budget.Token);
                return (item, null);
            }
            catch (Exception ex) when (WorkBriefSources.IsReadFailure(ex, ct))
            {
                return (null, $"Some referenced {source} items could not be checked.");
            }
        }
        foreach (var group in references.Take(ReferenceLimit).Chunk(4))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var result in await Task.WhenAll(group.Select(Read)))
            {
                if (result.Item != null) items.Add(result.Item);
                if (result.Warning != null) problems.Add(result.Warning);
            }
        }
        warnings.AddRange(problems);
        return items;
    }

    private bool JiraConfigured() => projects.Count > 0 && JiraCredentialsConfigured(config);

    private static bool JiraCredentialsConfigured(IConfiguration config) =>
        Regex.IsMatch((config["WORK_JIRA_SITE"] ?? "").Trim().ToLowerInvariant(), @"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.atlassian\.net$")
        && Guid.TryParseExact(config["WORK_JIRA_CLOUD_ID"], "D", out _)
        && !string.IsNullOrWhiteSpace(config["WORK_JIRA_EMAIL"])
        && !string.IsNullOrWhiteSpace(config["WORK_JIRA_TOKEN"]);

    private async Task<TrackerItem> ReadGitHubAsync(string reference, CancellationToken ct)
    {
        var parts = reference.Split('#');
        var repo = parts[0];
        var number = parts[1];
        using var request = GitHubRequest($"https://api.github.com/repos/{repo}/issues/{number}");
        using var doc = await FetchAsync(request, ct);
        var item = doc.RootElement;
        bool isPr = item.TryGetProperty("pull_request", out var pr) && pr.ValueKind == JsonValueKind.Object;
        string url = $"https://github.com/{repo}/{(isPr ? "pull" : "issues")}/{number}";
        if (!string.Equals(item.Str("html_url"), url, StringComparison.OrdinalIgnoreCase))
            throw new JsonException("GitHub item does not match the reference.");
        var state = item.Str("state");
        var label = isPr ? "GitHub PR" : "GitHub issue";
        string triage = state switch
        {
            "open" when isPr || item.Array("labels").Any(l => ActiveIssueLabel(l.Str("name"))) => "active",
            "open" => "open",
            "closed" => "done",
            _ => throw new JsonException("Unknown GitHub state.")
        };
        if (state == "closed" && isPr) label += pr.Str("merged_at").Length > 0 ? " (merged)" : " (closed without merging)";
        return new(reference, Title(item.Str("title")), triage, new($"{label} · {reference}", url));
    }

    private static bool ActiveIssueLabel(string label) =>
        label.Trim().ToLowerInvariant().Replace('-', ' ') is "in progress" or "wip" or "status: in progress" or "status:in progress";

    private async Task<TrackerItem> ReadJiraAsync(string reference, CancellationToken ct)
    {
        using var request = JiraRequest($"issue/{reference}?fields=summary,status");
        using var doc = await FetchAsync(request, ct);
        return ParseJiraItem(reference, doc.RootElement);
    }

    private TrackerItem ParseJiraItem(string reference, JsonElement item)
    {
        if (!string.Equals(item.Str("key"), reference, StringComparison.OrdinalIgnoreCase))
            throw new JsonException("Jira item does not match the reference.");
        var fields = item.GetProperty("fields");
        var status = fields.GetProperty("status");
        var triage = status.GetProperty("statusCategory").Str("key") switch
        {
            "indeterminate" => "active",
            "done" => "done",
            "new" => "open",
            _ => throw new JsonException("Unknown Jira status category.")
        };
        return new(reference, Title(fields.Str("summary")), triage,
            new($"Jira · {reference} · {Title(status.Str("name"))}", $"https://{jiraHost}/browse/{reference}"));
    }

    private HttpRequestMessage GitHubRequest(string uri)
    {
        var target = new Uri(uri, UriKind.Absolute);
        if (target.Scheme != "https" || target.IdnHost != "api.github.com" || !target.IsDefaultPort || target.UserInfo.Length > 0)
            throw new InvalidOperationException("Unexpected GitHub API host.");
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["WORK_GITHUB_TOKEN"]!.Trim());
        request.Headers.UserAgent.ParseAdd("Personal-Dashboard-Work-Brief/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        return request;
    }

    private HttpRequestMessage JiraRequest(string pathAndQuery)
    {
        var cloud = config["WORK_JIRA_CLOUD_ID"];
        var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.atlassian.com/ex/jira/{cloud}/rest/api/3/{pathAndQuery}");
        var credential = Encoding.UTF8.GetBytes($"{config["WORK_JIRA_EMAIL"]!.Trim()}:{config["WORK_JIRA_TOKEN"]!.Trim()}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(credential));
        return request;
    }

    private async Task<JsonDocument> FetchAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await WorkBriefSources.ReadDocumentAsync(response, ct);
    }

    private static string Title(string value)
    {
        var text = value.Trim();
        if (text.Length == 0) throw new JsonException("Missing tracker title.");
        return text.Length <= 200 ? text : text[..200];
    }
}
