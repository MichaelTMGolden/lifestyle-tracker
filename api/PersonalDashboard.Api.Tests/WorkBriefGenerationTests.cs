using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkBriefGenerationTests
{
    [Fact]
    public async Task Reread_reuses_matching_work_evidence_and_resynthesizes_for_feedback_or_new_messages()
    {
        var providers = new Providers();
        var first = await providers.Reread([], null, null);
        Assert.NotNull(first.Fingerprint);
        var repeat = await providers.Reread([], first.Result, first.Fingerprint);
        Assert.Equal(1, providers.OpenAiCalls);
        Assert.Equal(first.Fingerprint, repeat.Fingerprint);

        List<BriefFeedbackInput> feedback = [new("ongoing", "brief", null, "Put the supplier reply first.")];
        var corrected = await providers.Reread(feedback, repeat.Result, repeat.Fingerprint);
        Assert.Equal(2, providers.OpenAiCalls);
        providers.MailReference = "New delivery update";
        await providers.Reread(feedback, corrected.Result, corrected.Fingerprint);
        Assert.Equal(3, providers.OpenAiCalls);
    }

    [Theory]
    [InlineData("indeterminate", 1, false)]
    [InlineData("done", 0, false)]
    [InlineData("unavailable", 0, true)]
    public async Task Opening_saved_brief_removes_claimed_closed_or_unverified_work_without_running_model(
        string state, int expectedActive, bool warning)
    {
        var providers = new Providers { IncludeJira = true, JiraExactState = state };
        var candidate = new BriefItem("candidate", "Start TEST-7", "Assigned", []) { TrackerReferences = ["TEST-7"] };
        var other = new BriefItem("followup", "Reply to supplier", "Reply owed", []);
        var saved = new WorkBriefResult(WorkBriefGenerator.Today, candidate, [other], [], []);
        var checkedBrief = await providers.Recheck(saved);
        Assert.Equal(other, checkedBrief.First);
        Assert.Empty(checkedBrief.Owe);
        Assert.Equal(expectedActive, checkedBrief.InProgress.Count);
        Assert.Equal(warning, checkedBrief.Warnings.Any(w => w.Contains("held back")));
        Assert.Equal(0, providers.OpenAiCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_still_requested_reviews_survive_opening_saved_brief(bool requested)
    {
        var providers = new Providers { GithubState = "open", DiscoverReview = requested };
        var review = new BriefItem("review", "Review PR", "Review requested", [])
            { IsRequestedReview = true, TrackerReferences = ["team/app#6"] };
        var saved = new WorkBriefResult(WorkBriefGenerator.Today, review, [], [], []);
        var result = await providers.Recheck(saved);
        Assert.Equal(requested ? review : null, result.First);
        Assert.Equal(0, providers.OpenAiCalls);
    }

    [Fact]
    public async Task Generates_from_recent_threads_and_direct_messages_with_server_verified_links()
    {
        var providers = new Providers();
        var feedback = new BriefFeedbackInput("ongoing", "assistant", null, "Put blocked colleagues first.");
        var brief = await providers.Generate([feedback]);

        Assert.Equal(WorkBriefGenerator.Today, brief.Day);
        Assert.Empty(brief.Warnings);
        Assert.Equal("Check the supplier response", brief.First!.Title);
        Assert.Equal("https://mail.google.com/mail/u/?authuser=owner%40example.invalid#all/abc123",
            Assert.Single(brief.First.Sources).Url);
        Assert.Equal("https://example.slack.com/archives/D123/p1720000000000001", Assert.Single(Assert.Single(brief.Waiting).Sources).Url);
        Assert.Matches("^wb_[a-f0-9]{24}$", brief.First.Key);
        Assert.Equal("Put blocked colleagues first.", providers.Context.GetProperty("feedback")[0].GetProperty("text").GetString());
        var excerpts = providers.Context.GetProperty("evidence").EnumerateArray().Select(e => e.GetProperty("excerpt").GetString()!).ToArray();
        Assert.Equal(3, excerpts.Length);
        Assert.Contains(excerpts, e => e.Contains("Send the supplier request") && e.Contains("You: Sent the request."));
        Assert.Contains(excerpts, e => e.Contains("You: I will follow up."));
        Assert.Contains(excerpts, e => e.Contains("Please check the stockroom"));
        Assert.DoesNotContain("EXCLUDED", string.Join(" ", excerpts));
        Assert.DoesNotContain("https://mail.google.com", providers.Context.GetRawText());
        Assert.DoesNotContain("https://example.slack.com", providers.Context.GetRawText());

        var regenerated = await providers.Generate([new("once", "item", brief.First.Key, "  already HANDLED.  ")]);
        Assert.Null(regenerated.First);
        Assert.Single(regenerated.Waiting);
        Assert.Equal(2, providers.OpenAiCalls);
    }

    [Fact]
    public async Task Work_already_underway_does_not_fill_the_first_work_block()
    {
        var brief = await new Providers { GmailCategory = "in_progress" }.Generate([]);
        Assert.Null(brief.First);
        Assert.Empty(brief.Owe);
        Assert.Single(brief.InProgress);
        Assert.Single(brief.Waiting);
    }

    [Fact]
    public async Task Unknown_citation_fails_closed()
    {
        var providers = new Providers { InvalidCitation = true };
        var ex = await Assert.ThrowsAsync<WorkBriefException>(() => providers.Generate([]));
        Assert.Equal(502, ex.StatusCode);
        Assert.DoesNotContain("invented", ex.Message);
        Assert.Contains("unknown source", ex.Message);
    }

    [Fact]
    public async Task A_missing_OpenAI_key_leaves_the_brief_unconfigured()
    {
        var providers = new Providers();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ANTHROPIC_API_KEY"] = "previous-provider-only"
        }).Build();
        var generator = new WorkBriefGenerator(providers, providers, config);
        Assert.False(generator.Configured);
        var error = await Assert.ThrowsAsync<WorkBriefException>(() => generator.GenerateAsync([], default));
        Assert.Equal(503, error.StatusCode);
        Assert.Contains("OPENAI_API_KEY", error.Message);
        Assert.Equal(0, providers.OpenAiCalls);
    }

    [Theory]
    [InlineData("length", null)]
    [InlineData("content_filter", null)]
    [InlineData("stop", "private refusal")]
    public async Task Incomplete_or_refused_output_never_becomes_a_work_brief(string finishReason, string? refusal)
    {
        var providers = new Providers { FinishReason = finishReason, Refusal = refusal };
        var error = await Assert.ThrowsAsync<WorkBriefException>(() => providers.Generate([]));
        Assert.Equal(502, error.StatusCode);
        Assert.DoesNotContain("private refusal", error.Message);
        Assert.Equal(1, providers.OpenAiCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 502)]
    [InlineData(HttpStatusCode.TooManyRequests, 429)]
    public async Task Provider_errors_are_sanitized(HttpStatusCode providerStatus, int expected)
    {
        var providers = new Providers { ProviderStatus = providerStatus };
        var error = await Assert.ThrowsAsync<WorkBriefException>(() => providers.Generate([]));
        Assert.Equal(expected, error.StatusCode);
        Assert.DoesNotContain("private upstream body", error.Message);
    }

    [Fact]
    public async Task One_failed_search_does_not_hide_the_available_source()
    {
        var providers = new Providers { FailSlackMentions = true, Disconnected = ["gmail"] };
        var brief = await providers.Generate([]);
        Assert.Null(brief.First);
        Assert.Single(brief.Waiting);
        Assert.Contains(brief.Warnings, w => w.Contains("Gmail"));
        Assert.Contains(brief.Warnings, w => w.Contains("channel mentions"));
        Assert.Equal(1, providers.OpenAiCalls);
    }

    [Fact]
    public async Task Empty_search_returns_no_items_and_skips_generation()
    {
        var providers = new Providers { Empty = true };
        var brief = await providers.Generate([]);
        Assert.Null(brief.First);
        Assert.Empty(brief.Owe);
        Assert.Empty(brief.Waiting);
        Assert.Empty(brief.Warnings);
        Assert.Equal(0, providers.OpenAiCalls);
    }

    [Fact]
    public async Task Unavailable_gmail_thread_keeps_other_threads_and_reports_the_gap()
    {
        var providers = new Providers { FailOneThread = true };
        var brief = await providers.Generate([]);
        Assert.NotNull(brief.First);
        Assert.Contains(brief.Warnings, w => w.Contains("Gmail threads"));
    }

    [Fact]
    public async Task Disconnected_providers_return_setup_error_and_skip_generation()
    {
        var providers = new Providers { Disconnected = ["gmail", "slack", "calendar"] };
        var ex = await Assert.ThrowsAsync<WorkBriefException>(() => providers.Generate([]));
        Assert.Equal(409, ex.StatusCode);
        Assert.Contains("Gmail", ex.Message);
        Assert.Contains("Slack", ex.Message);
        Assert.Equal(0, providers.OpenAiCalls);
    }

    [Fact]
    public async Task Calendar_alone_can_generate_a_cited_brief_with_only_planning_fields()
    {
        var providers = new Providers { Disconnected = ["gmail", "slack"], WithMeetings = true };
        var brief = await providers.Generate([]);
        Assert.Equal("Prepare for the delivery review", brief.First?.Title);
        Assert.Equal(1, brief.CalendarEventCount);
        Assert.Equal("https://calendar.google.com/calendar/event?eid=d29yaw", Assert.Single(brief.First!.Sources).Url);
        Assert.Contains(brief.Warnings, w => w.Contains("Gmail"));
        Assert.Contains(brief.Warnings, w => w.Contains("Slack"));
        var evidence = Assert.Single(providers.Context.GetProperty("evidence").EnumerateArray());
        var meeting = JsonSerializer.Deserialize<JsonElement>(evidence.GetProperty("excerpt").GetString()!);
        Assert.Equal("Delivery review", meeting.GetProperty("title").GetString());
        Assert.True(meeting.GetProperty("busy").GetBoolean());
        Assert.DoesNotContain("EXCLUDED", providers.Context.GetRawText());
        Assert.DoesNotContain("d29yaw", providers.Context.GetRawText());
        Assert.DoesNotContain("owner@example.invalid", providers.Context.GetRawText());
    }

    [Fact]
    public async Task Unavailable_calendar_does_not_hide_other_sources_or_imply_a_free_day()
    {
        var providers = new Providers { FailCalendar = true };
        var brief = await providers.Generate([]);
        Assert.Contains(brief.Warnings, w => w.Contains("Work Calendar"));
        Assert.Null(brief.CalendarEventCount);
        Assert.NotNull(brief.First);
        Assert.DoesNotContain("Work Calendar", providers.Context.GetProperty("sourcesRead").GetRawText());
    }

    [Theory]
    [InlineData("open", 1)]
    [InlineData("closed", 0)]
    public async Task Current_PR_state_overrides_a_model_action_citing_only_an_older_email(string state, int expectedActive)
    {
        var providers = new Providers { GithubState = state, MailReference = "team/app#5", Disconnected = ["calendar", "slack"] };
        var result = await providers.Generate([]);
        Assert.Null(result.First);
        Assert.Empty(result.Owe);
        Assert.Equal(expectedActive, result.InProgress.Count);
        Assert.Single(providers.Context.GetProperty("evidence").EnumerateArray(), e => e.GetProperty("provider").GetString() == "GitHub");
        Assert.DoesNotContain("private body", providers.Context.GetRawText());
        if (state == "open")
        {
            var item = Assert.Single(result.InProgress);
            Assert.Contains(item.Sources, s => s.Url == "https://github.com/team/app/pull/5");
            Assert.Contains(item.Sources, s => s.Url.Contains("mail.google.com"));
            var corrected = await providers.Generate([new("once", "item", item.Key, "Already handled")]);
            Assert.Empty(corrected.InProgress);
            Assert.Null(corrected.First);
        }
    }

    [Fact]
    public async Task Tracker_only_brief_renders_omitted_ongoing_work_and_outstanding_reviews()
    {
        var providers = new Providers { GithubState = "open", DiscoverReview = true, Disconnected = ["calendar", "slack", "gmail"] };
        var result = await providers.Generate([]);
        Assert.Equal("Review logging changes", result.First?.Title);
        Assert.Empty(result.Owe);
        Assert.Equal("Implement feature", Assert.Single(result.InProgress).Title);
        Assert.Equal(1, providers.OpenAiCalls);
        Assert.Contains("GitHub", providers.Context.GetProperty("sourcesRead").ToString());
    }

    [Fact]
    public async Task An_open_Jira_issue_cited_in_an_active_PR_is_not_suggested_as_new_work()
    {
        var providers = new Providers { GithubState = "open", IncludeJira = true, MailReference = "TEST-7", Disconnected = ["calendar", "slack"] };
        var result = await providers.Generate([]);
        Assert.Null(result.First);
        Assert.Empty(result.Owe);
        Assert.Equal("TEST-7 Implement feature", Assert.Single(result.InProgress).Title);
    }

    [Fact]
    public async Task GitHub_failure_reports_partial_coverage_and_keeps_other_sources()
    {
        var providers = new Providers { GithubState = "fail", MailReference = "team/app#5", SlackCategory = "action" };
        var result = await providers.Generate([]);
        Assert.Contains(result.Warnings, warning => warning.Contains("GitHub"));
        Assert.Equal("Supplier review", result.First?.Title);
        Assert.Empty(result.InProgress);
        Assert.Contains(BriefActionStatus.Unverified, result.Warnings);
        Assert.DoesNotContain(result.Owe, item => item.Title == "Check the supplier response");
    }

    [Theory]
    [InlineData("open")]
    [InlineData("closed")]
    public async Task A_verified_PR_named_by_the_model_cannot_be_promoted_using_an_unrelated_source(string state)
    {
        var providers = new Providers { GithubState = state, SlackReference = "team/app#5",
            GmailTitle = "Start team/app#5 from scratch" };
        var result = await providers.Generate([]);
        Assert.Null(result.First);
        Assert.Empty(result.Owe);
        Assert.Equal(state == "open" ? 1 : 0, result.InProgress.Count);
    }

    [Fact]
    public async Task An_uncited_review_reference_uses_its_own_evidence_and_rank()
    {
        var providers = new Providers { GithubState = "open", DiscoverReview = true, GmailTitle = "Start team/app#6", SlackCategory = "action" };
        var result = await providers.Generate([]);
        Assert.Equal("Supplier review", result.First?.Title);
        var review = Assert.Single(result.Owe);
        Assert.Equal("Review logging changes", review.Title);
        Assert.Equal("https://github.com/team/app/pull/6", Assert.Single(review.Sources).Url);
    }

    [Fact]
    public async Task Twenty_Jira_records_are_valid_source_choices_without_consuming_twenty_model_rows()
    {
        var providers = new Providers { IncludeJira = true, JiraCount = 20 };
        var result = await providers.Generate([]);
        Assert.Empty(result.Warnings);
        Assert.Equal(20, result.InProgress.Count);
        Assert.Equal("Check the supplier response", result.First?.Title);
        var items = providers.Schema.GetProperty("properties").GetProperty("items");
        Assert.Equal(10, items.GetProperty("maxItems").GetInt32());
        var fields = items.GetProperty("items").GetProperty("properties");
        Assert.Equal(180, fields.GetProperty("title").GetProperty("maxLength").GetInt32());
        Assert.Equal(700, fields.GetProperty("reason").GetProperty("maxLength").GetInt32());
        var citations = fields.GetProperty("sources");
        Assert.Equal(1, citations.GetProperty("minItems").GetInt32());
        Assert.Equal(5, citations.GetProperty("maxItems").GetInt32());
        var options = citations.GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        var evidence = providers.Context.GetProperty("evidence").EnumerateArray();
        Assert.Equal(evidence.Select(e => e.GetProperty("key").GetString()).Order(StringComparer.Ordinal), options);
        Assert.DoesNotContain("TEST-1", options);
    }

    [Theory]
    [InlineData("unknown", "unknown source")]
    [InlineData("too-many", "item limit")]
    [InlineData("empty-citations", "number of citations")]
    [InlineData("invalid-json", "parsed as JSON")]
    public async Task Invalid_model_rows_leave_only_verified_tracker_work_with_a_specific_diagnostic(string failure, string diagnostic)
    {
        var providers = new Providers { IncludeJira = true, JiraCount = 20, InvalidOutput = failure, GithubState = "open", DiscoverReview = true };
        var partial = await providers.Generate([]);
        Assert.Equal("Review logging changes", partial.First?.Title);
        Assert.Empty(partial.Waiting);
        Assert.Empty(partial.Owe);
        Assert.Equal(21, partial.InProgress.Count);
        var warning = Assert.Single(partial.Warnings);
        Assert.Contains("Partial brief", warning);
        Assert.Contains(diagnostic, warning);
        Assert.DoesNotContain("private", warning);
        Assert.All(partial.InProgress, i => Assert.DoesNotContain("private", i.Title));
    }

    [Fact]
    public async Task API_billing_errors_still_surface_with_verified_tracker_records()
    {
        var providers = new Providers { IncludeJira = true, JiraCount = 20, ProviderStatus = HttpStatusCode.TooManyRequests };
        var error = await Assert.ThrowsAsync<WorkBriefException>(() => providers.Generate([]));
        Assert.Equal(429, error.StatusCode);
    }

    private sealed class Providers : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource
    {
        public string GmailCategory { get; init; } = "action";
        public string GmailTitle { get; init; } = "Check the supplier response";
        public string SlackReference { get; init; } = "";
        public string SlackCategory { get; init; } = "waiting";
        public string? GithubState { get; init; }
        public string MailReference { get; set; } = "";
        public bool DiscoverReview { get; init; }
        public bool IncludeJira { get; init; }
        public string JiraExactState { get; init; } = "new";
        public int JiraCount { get; init; } = 1;
        public string? InvalidOutput { get; init; }
        public JsonElement Schema { get; private set; }
        public bool Empty { get; init; }
        public bool InvalidCitation { get; init; }
        public bool FailSlackMentions { get; init; }
        public bool FailOneThread { get; init; }
        public bool WithMeetings { get; init; }
        public bool FailCalendar { get; init; }
        public string FinishReason { get; init; } = "stop";
        public string? Refusal { get; init; }
        public HttpStatusCode ProviderStatus { get; init; } = HttpStatusCode.OK;
        public string[] Disconnected { get; init; } = [];
        public JsonElement Context { get; private set; }
        public int OpenAiCalls { get; private set; }
        private readonly IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["WORK_GMAIL_ACCOUNT"] = "owner@example.invalid", ["WORK_SLACK_TEAM_ID"] = "TEXAMPLE",
            ["OPENAI_API_KEY"] = "test-only", ["OPENAI_MODEL"] = "test-brief-model"
        }).Build();

        private IConfiguration Configuration()
        {
            if (GithubState != null)
            {
                config["WORK_GITHUB_REPOS"] = "team/app";
                config["WORK_GITHUB_TOKEN"] = "github-test";
            }
            if (IncludeJira)
            {
                config["WORK_JIRA_SITE"] = "team.atlassian.net";
                config["WORK_JIRA_CLOUD_ID"] = "b2402791-9145-42ed-85b2-d8c44f3523c8";
                config["WORK_JIRA_PROJECTS"] = "TEST";
                config["WORK_JIRA_TOKEN"] = "jira-test";
                config["WORK_JIRA_EMAIL"] = "a@example.invalid";
            }
            return config;
        }
        public Task<WorkBriefResult> Generate(List<BriefFeedbackInput> feedback) =>
            new WorkBriefGenerator(this, this, Configuration()).GenerateAsync(feedback, CancellationToken.None);
        public Task<(WorkBriefResult Result, string? Fingerprint)> Reread(List<BriefFeedbackInput> feedback, WorkBriefResult? previous, string? fingerprint) =>
            new WorkBriefGenerator(this, this, Configuration()).GenerateOrReuseAsync(feedback, previous, fingerprint, CancellationToken.None);
        public Task<WorkBriefResult> Recheck(WorkBriefResult saved) =>
            BriefActionStatus.RecheckAsync(saved, this, Configuration(), CancellationToken.None);
        public HttpClient CreateClient(string name) { Assert.Equal("WorkBriefHttp", name); return new(this, disposeHandler: false); }
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            Disconnected.Contains(source) ? throw new WorkConnectionException(409, "Connect the account.") : Task.FromResult("test-" + source);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                if (GithubState == "fail") return new(HttpStatusCode.ServiceUnavailable);
                object Pr(int number, string title, string state) => new {
                    number, title, state, html_url = $"https://github.com/team/app/pull/{number}",
                    repository_url = "https://api.github.com/repos/team/app", pull_request = new { }, body = "private body"
                };
                string title = IncludeJira ? "TEST-7 Implement feature" : "Implement feature";
                if (uri.AbsolutePath == "/search/issues")
                {
                    var query = Uri.UnescapeDataString(uri.Query);
                    object[] rows = query.Contains("review-requested:") && DiscoverReview ? [Pr(6, "logging changes", "open")]
                        : query.Contains("author:") && GithubState == "open" ? [Pr(5, title, "open")] : [];
                    return Json(new { total_count = rows.Length, incomplete_results = false, items = rows });
                }
                Assert.EndsWith("/issues/5", uri.AbsolutePath);
                return Json(Pr(5, title, GithubState!));
            }
            if (uri.Host == "api.atlassian.com")
            {
                var ticket = new { key = "TEST-7", fields = new { summary = "Implement feature",
                    status = new { name = "To Do", statusCategory = new { key = "new" } } } };
                if (uri.AbsolutePath.EndsWith("/search/jql"))
                {
                    var jql = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)["jql"].ToString();
                    var active = jql.Contains("statusCategory = \"In Progress\"");
                    Assert.True(active || jql.Contains("statusCategory = \"To Do\""));
                    if (active == (JiraCount == 1)) return Json(new { issues = Array.Empty<object>(), isLast = true });
                    if (JiraCount == 1) return Json(new { issues = new[] { ticket }, isLast = true });
                    var issues = Enumerable.Range(1, JiraCount).Select(n => new { key = $"TEST-{n}",
                        fields = new { summary = $"Work item {n}", status = new { name = "In progress", statusCategory = new { key = "indeterminate" } } } });
                    return Json(new { issues, isLast = true });
                }
                Assert.EndsWith("/issue/TEST-7", uri.AbsolutePath);
                if (JiraExactState == "unavailable") return new(HttpStatusCode.ServiceUnavailable);
                return Json(new { key = "TEST-7", fields = new { summary = "Implement feature",
                    status = new { name = JiraExactState == "new" ? "To Do" : JiraExactState, statusCategory = new { key = JiraExactState } } } });
            }
            if (uri.Host == "www.googleapis.com")
            {
                Assert.Equal("/calendar/v3/calendars/primary/events", uri.AbsolutePath);
                Assert.Equal("test-calendar", req.Headers.Authorization!.Parameter);
                if (FailCalendar) return new(HttpStatusCode.Forbidden);
                var today = WorkBriefGenerator.Today.ToString("yyyy-MM-dd");
                var start = new { dateTime = today + "T12:00:00Z" };
                var end = new { dateTime = today + "T13:00:00Z" };
                object[] events = WithMeetings ? [new { id = "EXCLUDED-id", summary = "Delivery review", start, end,
                    description = "EXCLUDED description", location = "EXCLUDED room", htmlLink = "https://www.google.com/calendar/event?eid=d29yaw&junk=EXCLUDED",
                    attendees = new[] { new { self = false, responseStatus = "declined", email = "EXCLUDED attendee" } } }] : [];
                return Json(new { items = events });
            }
            if (uri.Host == "gmail.googleapis.com")
            {
                Assert.Equal(HttpMethod.Get, req.Method);
                Assert.Equal("test-gmail", req.Headers.Authorization!.Parameter);
                if (uri.AbsolutePath.EndsWith("/threads"))
                {
                    Assert.Contains("after:", Uri.UnescapeDataString(uri.Query));
                    string[] ids = Empty ? [] : FailOneThread ? ["abc123", "deadbeef"] : ["abc123"];
                    return Json(new { threads = ids.Select(id => new { id }) });
                }
                if (uri.AbsolutePath.EndsWith("/deadbeef")) return new(HttpStatusCode.ServiceUnavailable);
                Assert.EndsWith("/threads/abc123", uri.AbsolutePath);
                return Json(new { messages = new object[] {
                    Message("INBOX", "1000", "Colleague", "Send the supplier request " + MailReference + "\nOn Monday Alex wrote: EXCLUDED quote"),
                    Message("SENT", "2000", "Work alias", "Sent the request."),
                    Message("DRAFT", "3000", "Work alias", "EXCLUDED draft")
                } });
            }
            if (uri.Host == "slack.com")
            {
                Assert.Equal(HttpMethod.Post, req.Method);
                Assert.Equal("test-slack", req.Headers.Authorization!.Parameter);
                if (uri.AbsolutePath.EndsWith("/auth.test")) return Json(new { ok = true, user_id = "UOWNER", team_id = "TEXAMPLE" });
                Assert.EndsWith("/assistant.search.context", uri.AbsolutePath);
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                var isDm = body.GetProperty("channel_types")[0].GetString() == "im";
                Assert.Equal(isDm ? "with:<@UOWNER>" : "<@UOWNER>", body.GetProperty("query").GetString());
                if (!isDm && FailSlackMentions) return Json(new { ok = false, error = "missing_scope" });
                var hits = new List<object>();
                if (!Empty && isDm)
                {
                    hits.Add(Hit("D123", "example.slack.com", "I am reviewing your request. " + SlackReference));
                    hits.Add(Hit("D456", "example.slack.com.example.invalid", "EXCLUDED false permalink"));
                    hits.Add(Hit("D789", "other.slack.com", "EXCLUDED other workspace", "TOTHER"));
                }
                if (!Empty && !isDm)
                {
                    hits.Add(Hit("C123", "example.slack.com", "<@UOWNER> Please check the stockroom."));
                    hits.Add(Hit("C124", "example.slack.com", "EXCLUDED unrelated channel message"));
                }
                return Json(new { ok = true, results = new { messages = hits } });
            }
            Assert.Equal("https://api.openai.com/v1/chat/completions", uri.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("test-only", req.Headers.Authorization?.Parameter);
            OpenAiCalls++;
            if (ProviderStatus != HttpStatusCode.OK) return new(ProviderStatus) { Content = new StringContent("private upstream body") };
            var request = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("test-brief-model", request.GetProperty("model").GetString());
            Assert.False(request.GetProperty("store").GetBoolean());
            Assert.True(request.GetProperty("max_completion_tokens").GetInt32() > 0);
            var format = request.GetProperty("response_format");
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
            Schema = format.GetProperty("json_schema").GetProperty("schema").Clone();
            var messages = request.GetProperty("messages");
            Assert.Equal("developer", messages[0].GetProperty("role").GetString());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            Assert.DoesNotContain("test-only", request.GetRawText());
            Context = JsonSerializer.Deserialize<JsonElement>(messages[1].GetProperty("content").GetString()!);
            var items = new List<object>();
            foreach (var e in Context.GetProperty("evidence").EnumerateArray())
            {
                if (e.GetProperty("provider").GetString() == "Work Calendar")
                {
                    items.Add(new { category = "action", title = "Prepare for the delivery review", reason = "The meeting is scheduled today.",
                        sources = new[] { e.GetProperty("key").GetString() } });
                    continue;
                }
                var gmail = e.GetProperty("provider").GetString() == "Gmail";
                if (!gmail && !e.GetProperty("excerpt").GetString()!.Contains("Slack DM")) continue;
                var key = InvalidCitation ? "invented" : e.GetProperty("key").GetString();
                items.Add(new { category = gmail ? GmailCategory : SlackCategory, title = gmail ? GmailTitle : "Supplier review",
                    reason = "The supplier has the request.", sources = new[] { key } });
            }
            // A valid model row before a malformed row must also be discarded in a partial brief.
            if (InvalidOutput is "unknown" or "empty-citations")
                items.Add(new { category = "action", title = "private recommendation", reason = "private reason",
                    sources = InvalidOutput == "unknown" ? new[] { "TEST-1" } : Array.Empty<string>() });
            if (InvalidOutput == "too-many") while (items.Count <= 10) items.Add(new { });
            return Json(new { choices = new[] { new { finish_reason = FinishReason, message = new {
                role = "assistant", content = InvalidOutput == "invalid-json" ? "private!" : JsonSerializer.Serialize(new { items }), refusal = Refusal
            } } } });
        }

        private static object Message(string label, string time, string sender, string text) => new {
            labelIds = new[] { label }, internalDate = time, snippet = "EXCLUDED fallback",
            payload = new { mimeType = "multipart/mixed",
                headers = new[] { new { name = "Subject", value = "Supplier" }, new { name = "From", value = sender } },
                parts = new[] { Part("attachment.txt", "EXCLUDED attachment"), Part("", text) } }
        };
        private static object Part(string name, string text) => new { filename = name, mimeType = "text/plain",
            body = new { data = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_') } };
        private static object Hit(string channel, string host, string content, string team = "TEXAMPLE") => new {
            channel_id = channel, team_id = team, author_user_id = "UCOLLEAGUE", author_name = "Colleague", message_ts = "1720000000.000001", content,
            permalink = $"https://{host}/archives/{channel}/p1720000000000001",
            context_messages = new { after = new[] { new { user_id = "UOWNER", ts = "1720000010.123456",
                text = channel.StartsWith('D') ? "I will follow up." : "EXCLUDED channel context" } } }
        };
        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }
}
