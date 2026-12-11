using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkTrackerDiscoveryTests
{
    [Fact]
    public async Task Finds_personal_work_in_selected_repositories_and_projects_and_preserves_requested_reviews()
    {
        var (items, warnings, sources) = await Run(req => {
            var uri = req.RequestUri!;
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal(HttpMethod.Get, req.Method);
            if (uri.Host == "api.github.com")
            {
                Assert.Equal("/search/issues", uri.AbsolutePath);
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                string q = query["q"].ToString();
                Assert.Contains("repo:team/app", q);
                Assert.DoesNotContain("outside", q);
                var hits = q.Contains("review-requested:@me") ? new[] { GitHub(1), GitHub(51, repo: "elsewhere/secret") } :
                    q.Contains("author:@me") ? new[] { GitHub(1), GitHub(2), GitHub(55, badLink: true) } :
                    q.Contains("is:issue assignee:@me") ? new[] { GitHub(3, pr: false), GitHub(4, pr: false, label: "in-progress") } :
                    throw new Exception("Unexpected search.");
                return Ok(new { items = hits, total_count = hits.Length, incomplete_results = false });
            }
            Assert.Equal("api.atlassian.com", uri.Host);
            Assert.EndsWith("/rest/api/3/search/jql", uri.AbsolutePath);
            Assert.Equal("Basic", req.Headers.Authorization?.Scheme);
            Assert.Equal("summary,status", query["fields"].ToString());
            string jql = query["jql"].ToString();
            Assert.Contains("assignee = currentUser()", jql);
            Assert.Contains("project in (\"DEV\")", jql);
            Assert.EndsWith("ORDER BY updated DESC", jql);
            if (jql.Contains("statusCategory = \"In Progress\""))
            {
                Assert.Equal("50", query["maxResults"].ToString());
                return Ok(new { issues = new[] { Jira("DEV-21", "indeterminate"), Jira("OUT-20", "indeterminate") }, isLast = true });
            }
            Assert.Contains("statusCategory = \"To Do\"", jql);
            if (!query.ContainsKey("nextPageToken"))
                return Ok(new { issues = new[] { Jira("OUT-20", "new") }, nextPageToken = "next&only", isLast = false });
            Assert.Equal("next&only", query["nextPageToken"].ToString());
            return Ok(new { issues = new[] { Jira("DEV-20", "new"), Jira("DEV-22", "done") }, isLast = true });
        });

        Assert.Empty(warnings);
        Assert.Equal(new[] { "GitHub", "Jira" }, sources);
        Assert.Equal(6, items.Count);
        AssertItem("team/app#1", "review", "Review requested");
        AssertItem("team/app#2", "active", "Your pull request");
        AssertItem("team/app#3", "open", "Assigned to you");
        AssertItem("team/app#4", "active", "Assigned to you");
        AssertItem("DEV-20", "open", "Assigned to you");
        AssertItem("DEV-21", "active", "Assigned to you");
        void AssertItem(string key, string state, string relation)
        {
            var item = Assert.Single(items, i => i.Reference == key);
            Assert.Equal(state, item.State);
            Assert.Contains(relation, item.Link.Label);
        }
    }

    [Fact]
    public async Task Auth_errors_do_not_mark_a_source_as_read_and_successful_empty_searches_do()
    {
        var (items, warnings, sources) = await Run(req => req.RequestUri!.Host == "api.github.com"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : Ok(new { issues = Array.Empty<object>(), isLast = true }));
        Assert.Empty(items);
        Assert.Contains(warnings, s => s.Contains("GitHub"));
        Assert.Equal("Jira", Assert.Single(sources));
    }

    [Fact]
    public async Task Caps_work_and_explains_partial_searches()
    {
        var pageSizes = new List<string>();
        var (items, warnings, sources) = await Run(req => {
            if (req.RequestUri!.Host == "api.github.com")
            {
                bool authored = req.RequestUri.Query.Contains("author", StringComparison.Ordinal);
                return Ok(new { items = authored ? Enumerable.Range(1, 20).Select(i => GitHub(i)).ToArray() : [],
                    total_count = authored ? 105 : 0, incomplete_results = true });
            }
            var query = QueryHelpers.ParseQuery(req.RequestUri.Query);
            pageSizes.Add(query["maxResults"].ToString());
            if (query["jql"].ToString().Contains("statusCategory = \"To Do\""))
                return Ok(new { issues = Enumerable.Range(501, 20).Select(i => Jira($"DEV-{i}", "new")),
                    isLast = false, nextPageToken = "newer-backlog" });
            Assert.Contains("statusCategory = \"In Progress\"", query["jql"].ToString());
            if (!query.ContainsKey("nextPageToken"))
                return Ok(new { issues = Enumerable.Range(1, 25).Select(i => Jira($"DEV-{i}", "indeterminate")),
                    isLast = false, nextPageToken = "older-active" });
            Assert.Equal("older-active", query["nextPageToken"].ToString());
            return Ok(new { issues = Enumerable.Range(26, 6).Select(i => Jira($"DEV-{i}", "indeterminate")), isLast = true });
        });

        Assert.Equal(new[] { "20", "25", "50" }, pageSizes.Order().ToArray());
        Assert.Equal(71, items.Count);
        Assert.Equal(31, items.Count(i => i.State == "active" && i.Reference.StartsWith("DEV-")));
        Assert.Contains(items, i => i.Reference == "DEV-31" && i.State == "active");
        Assert.Equal(2, sources.Count);
        Assert.Contains(warnings, w => w.Contains("partial"));
        Assert.Contains(warnings, w => w.Contains("20"));
        Assert.Contains(warnings, w => w.Contains("20") && w.Contains("To Do"));
        Assert.DoesNotContain(warnings, w => w.Contains("In Progress"));
    }

    [Fact]
    public async Task Jira_reports_separate_active_cap_and_to_do_failure()
    {
        var config = Config();
        config["WORK_GITHUB_TOKEN"] = "";
        var (items, warnings, sources) = await Run(req => {
            string jql = QueryHelpers.ParseQuery(req.RequestUri!.Query)["jql"].ToString();
            return jql.Contains("statusCategory = \"In Progress\"")
                ? Ok(new { issues = Enumerable.Range(1, 50).Select(i => Jira($"DEV-{i}", "indeterminate")),
                    isLast = false, nextPageToken = "more-active" })
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }, config);
        Assert.Equal(50, items.Count);
        Assert.Contains(warnings, w => w.Contains("50") && w.Contains("In Progress"));
        Assert.Contains(warnings, w => w.Contains("To Do") && w.Contains("0 read"));
        Assert.Equal("Jira", Assert.Single(sources));
    }

    [Fact]
    public async Task Skips_credentials_without_any_valid_scope()
    {
        var config = Config();
        config["WORK_GITHUB_REPOS"] = "elsewhere/..";
        config["WORK_JIRA_PROJECTS"] = "DEV OR assignee = user";
        var (items, _, sources) = await Run(_ => throw new Exception("Unexpected HTTP."), config);
        Assert.Empty(items);
        Assert.Empty(sources);
    }

    private static object GitHub(int id, bool pr = true, string repo = "team/app", string label = "", bool badLink = false) => new {
        number = id, title = "Work item", state = "open", labels = new[] { new { name = label } },
        pull_request = pr ? new { } : null,
        repository_url = $"https://api.github.com/repos/{repo}",
        html_url = badLink ? "https://example.test/other" : $"https://github.com/{repo}/{(pr ? "pull" : "issues")}/{id}",
        updated_at = "2026-01-03T19:00:00Z"
    };

    private static object Jira(string key, string state) => new {
        key, fields = new { summary = "Work item", status = new { name = "Status", statusCategory = new { key = state } } }
    };

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => Task.FromResult(respond(req));
    }

    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["WORK_GITHUB_REPOS"] = "team/App", ["WORK_GITHUB_TOKEN"] = "test",
        ["WORK_JIRA_PROJECTS"] = "dev", ["WORK_JIRA_SITE"] = "example.atlassian.net",
        ["WORK_JIRA_CLOUD_ID"] = "00000000-0000-0000-0000-000000000001",
        ["WORK_JIRA_TOKEN"] = "test", ["WORK_JIRA_EMAIL"] = "owner@example.test"
    }).Build();

    private static async Task<(List<TrackerItem> Items, List<string> Warnings, List<string> Sources)> Run(
        Func<HttpRequestMessage, HttpResponseMessage> respond, IConfiguration? config = null)
    {
        using var http = new HttpClient(new Handler(respond));
        var warnings = new List<string>();
        var sources = new List<string>();
        var items = await new WorkTrackerLookup(http, config ?? Config()).DiscoverAsync(warnings, default, sources);
        return (items, warnings, sources);
    }
}
