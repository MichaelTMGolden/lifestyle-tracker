using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkTrackerLookupTests
{
    [Fact]
    public void Normalizes_only_explicit_references_inside_the_configured_scope()
    {
        var lookup = new WorkTrackerLookup(new HttpClient(), Settings());
        var text = """
            ACT-14, <https://github.com/Team/Example/pull/42/files|pull request>, Team/Example#43
            [issue](https://team.atlassian.net/browse/ACT-15)
            #29 OTHER-10 elsewhere/example#44 https://elsewhere.invalid/t/ACT-99
            https://evil.invalid@github.com/team/example/pull/7
            https://github.com.other.invalid/team/example/issues/45
            https://other.atlassian.net/browse/ACT-46 PREFIXACT-10
            """;
        Assert.Equal(["ACT-14", "team/example#42", "team/example#43", "ACT-15"], lookup.References(text));
    }

    [Theory]
    [InlineData(true, "open", null, "", "active")]
    [InlineData(true, "closed", "2026-01-02T03:04:05Z", "", "done")]
    [InlineData(true, "closed", null, "", "done")]
    [InlineData(false, "open", null, "", "open")]
    [InlineData(false, "open", null, "status: in-progress", "active")]
    [InlineData(false, "closed", null, "", "done")]
    public async Task Maps_GitHub_issues_and_PRs_to_a_canonical_cited_state(bool isPr, string state, string? merged, string label, string expected)
    {
        var html = $"https://github.com/team/example/{(isPr ? "pull" : "issues")}/2";
        var requests = 0;
        using var client = new HttpClient(new Provider(request => {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/team/example/issues/2", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            return JsonContent.Create(new {
                html_url = html, title = "A work item", state, labels = new[] { new { name = label } },
                pull_request = isPr ? new { merged_at = merged } : null,
            });
        }));
        var warnings = new List<string>();
        var lookup = new WorkTrackerLookup(client, Settings());
        var result = Assert.Single(await lookup.ReadAsync(["TEAM/EXAMPLE#2", html], warnings, default));
        Assert.Equal(1, requests);
        Assert.Empty(warnings);
        Assert.Equal(expected, result.State);
        Assert.Equal(html, result.Link.Url);
        Assert.Equal("team/example#2", result.Reference);
        if (isPr && state == "closed" && merged == null) Assert.Contains("closed without merging", result.Link.Label);
    }

    [Theory]
    [InlineData("indeterminate", "active")]
    [InlineData("done", "done")]
    [InlineData("new", "open")]
    public async Task Uses_Jira_status_category_independently_of_custom_workflow_names(string category, string expected)
    {
        using var client = new HttpClient(new Provider(request => {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("api.atlassian.com", request.RequestUri!.Host);
            Assert.EndsWith("/rest/api/3/issue/ACT-2", request.RequestUri.AbsolutePath);
            Assert.Equal("?fields=summary,status", request.RequestUri.Query);
            Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
            return JsonContent.Create(new { key = "ACT-2", fields = new {
                summary = "An action", status = new { name = "Our wording", statusCategory = new { key = category } }
            } });
        }));
        var warnings = new List<string>();
        var result = Assert.Single(await new WorkTrackerLookup(client, Settings()).ReadAsync(["act-2"], warnings, default));
        Assert.Empty(warnings);
        Assert.Equal(expected, result.State);
        Assert.Equal("https://team.atlassian.net/browse/ACT-2", result.Link.Url);
    }

    [Fact]
    public async Task Keeps_failure_or_unconfigured_sources_distinct_from_verified_status()
    {
        using var client = new HttpClient(new Provider(request => {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            return JsonContent.Create(new { title = "Transferred", state = "closed", html_url = "https://github.com/other/example/issues/3" });
        }));
        var config = Settings();
        config["WORK_JIRA_TOKEN"] = null;
        var warnings = new List<string>();
        var lookup = new WorkTrackerLookup(client, config);
        Assert.Empty(await lookup.ReadAsync(["ACT-2 ACT-3 team/example#3"], warnings, default));
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, s => s.Contains("Jira") && s.Contains("setup"));
        Assert.Contains(warnings, s => s.Contains("GitHub") && s.Contains("could not"));
    }

    [Fact]
    public async Task Stops_after_twenty_distinct_references_and_reports_the_limit()
    {
        int requests = 0;
        using var client = new HttpClient(new Provider(request => {
            Interlocked.Increment(ref requests);
            var number = request.RequestUri!.Segments.Last();
            return JsonContent.Create(new { title = "Issue", state = "open", html_url = $"https://github.com/team/example/issues/{number}" });
        }));
        var warnings = new List<string>();
        var lookup = new WorkTrackerLookup(client, Settings());
        var results = await lookup.ReadAsync(Enumerable.Range(1, 25).Select(n => $"team/example#{n}"), warnings, default);
        Assert.Equal(20, requests);
        Assert.Equal(20, results.Count);
        Assert.Contains("20", Assert.Single(warnings));
    }

    [Fact]
    public async Task Empty_or_invalid_scope_makes_no_requests()
    {
        using var client = new HttpClient(new Provider(_ => throw new InvalidOperationException("Unexpected API call")));
        var config = Settings();
        config["WORK_GITHUB_REPOS"] = "team/.., team/app?incorrect";
        config["WORK_JIRA_PROJECTS"] = "ACT&OTHER";
        var lookup = new WorkTrackerLookup(client, config);
        var warnings = new List<string>();
        Assert.False(WorkTrackerLookup.IsGitHubConfigured(config));
        Assert.False(WorkTrackerLookup.IsJiraConfigured(config));
        Assert.Empty(await lookup.ReadAsync(["team/example#2, ACT-1"], warnings, default));
        Assert.Empty(warnings);
    }

    private static IConfigurationRoot Settings() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["WORK_GITHUB_REPOS"] = "Team/Example",
            ["WORK_GITHUB_TOKEN"] = "example-test",
            ["WORK_JIRA_SITE"] = "team.atlassian.net",
            ["WORK_JIRA_CLOUD_ID"] = "a431b973-e826-478c-8f02-7d5f17e15017",
            ["WORK_JIRA_PROJECTS"] = "ACT",
            ["WORK_JIRA_EMAIL"] = "owner@example.invalid",
            ["WORK_JIRA_TOKEN"] = "example-test",
        }).Build();

    private sealed class Provider(Func<HttpRequestMessage, HttpContent> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = reply(request) });
    }
}
