using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class WorkConnectionTests : IDisposable
{
    private const string GmailScope = "https://www.googleapis.com/auth/gmail.readonly";
    private const string SlackScopes = "search:read.public,search:read.private,search:read.im,search:read.mpim";
    private sealed class ProviderStub : HttpMessageHandler, IHttpClientFactory
    {
        public readonly Queue<object> Responses = new();
        public readonly List<(Uri Url, string? Body, string? Bearer)> Requests = [];
        public HttpClient CreateClient(string name) => new(this, disposeHandler:false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests.Add((req.RequestUri!, req.Content == null ? null : await req.Content.ReadAsStringAsync(ct), req.Headers.Authorization?.Parameter));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(Responses.Dequeue()) };
        }
    }

    private readonly ServiceProvider services;
    private readonly IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
        ["WORK_BRIEF_ORIGIN"] = "https://work.example.test", ["WORK_BRIEF_ENCRYPTION_KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        ["WORK_GOOGLE_CLIENT_ID"] = "gmail-app", ["WORK_GOOGLE_CLIENT_SECRET"] = "local-test", ["WORK_GMAIL_ACCOUNT"] = "owner@example.test",
        ["WORK_SLACK_CLIENT_ID"] = "slack-app", ["WORK_SLACK_CLIENT_SECRET"] = "local-test", ["WORK_SLACK_TEAM_ID"] = "T-EXPECTED"
    }).Build();
    private readonly ProviderStub http = new();
    private readonly WorkConnections work;

    public WorkConnectionTests()
    {
        var dbName = Guid.NewGuid().ToString();
        services = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName)).BuildServiceProvider();
        work = new(services.GetRequiredService<IServiceScopeFactory>(), config, http);
    }
    public void Dispose() => services.Dispose();

    private static string State(WorkAuthorizationStart start) => QueryHelpers.ParseQuery(new Uri(start.Url).Query)["state"].Single()!;
    private void GmailGrant(string account = "owner@example.test", int expires = 3600, string scope = GmailScope)
    {
        http.Responses.Enqueue(new { scope, access_token = "gmail-test-access", refresh_token = "gmail-test-refresh", expires_in = expires });
        http.Responses.Enqueue(new { emailAddress = account });
    }

    [Fact]
    public async Task Gmail_checks_browser_state_mailbox_and_exact_read_scope_and_stores_only_ciphertext()
    {
        var start = await work.BeginAsync("gmail", default);
        var query = QueryHelpers.ParseQuery(new Uri(start.Url).Query);
        Assert.Equal(GmailScope, query["scope"].Single());
        Assert.Equal("https://work.example.test/api/work-brief/connections/gmail/callback", query["redirect_uri"].Single());
        Assert.Equal("S256", query["code_challenge_method"].Single());
        Assert.Equal("retry", await work.CompleteAsync("gmail", State(start), new string('b',43), "code", false, default));
        Assert.Empty(http.Requests);
        GmailGrant();
        Assert.Equal("connected", await work.CompleteAsync("gmail", State(start), start.BrowserNonce, "code", false, default));
        Assert.Equal("retry", await work.CompleteAsync("gmail", State(start), start.BrowserNonce, "code", false, default));
        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("gmail-test-access", http.Requests.Last().Bearer);
        Assert.DoesNotContain("gmail-test-access", http.Requests.Last().Url.ToString());
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = Assert.Single(await db.WorkBriefConnections.ToListAsync());
        Assert.Equal("gmail", row.Source);
        Assert.DoesNotContain("gmail-test", row.Ciphertext);
        Assert.True((await work.StatusAsync(default))["gmail"].Connected);
        Assert.Equal("gmail-test-access", await work.GetAccessTokenAsync("gmail", default));
        config["WORK_GMAIL_ACCOUNT"] = "new@example.test";
        Assert.False((await work.StatusAsync(default))["gmail"].Connected);
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("gmail", default));
    }

    [Fact]
    public async Task Wrong_google_account_or_unexpected_write_permission_never_replaces_grant()
    {
        var start = await work.BeginAsync("gmail", default);
        GmailGrant("wrong@example.test");
        Assert.Equal("wrong-account", await work.CompleteAsync("gmail", State(start), start.BrowserNonce, "code", false, default));
        Assert.False((await work.StatusAsync(default))["gmail"].Connected);
        start = await work.BeginAsync("gmail", default);
        GmailGrant(scope:GmailScope + " https://www.googleapis.com/auth/gmail.send");
        Assert.Equal("retry", await work.CompleteAsync("gmail", State(start), start.BrowserNonce, "code", false, default));
        Assert.False((await work.StatusAsync(default))["gmail"].Connected);
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Replacing_or_disconnecting_an_authorization_cancels_the_old_flow()
    {
        var first = await work.BeginAsync("slack", default);
        var replacement = await work.BeginAsync("slack", default);
        Assert.Equal("retry", await work.CompleteAsync("slack", State(first), first.BrowserNonce, "code", false, default));
        await work.RemoveAsync("slack", default);
        Assert.Equal("retry", await work.CompleteAsync("slack", State(replacement), replacement.BrowserNonce, "code", false, default));
        Assert.Empty(http.Requests);
    }

    private void SlackGrant(string team = "T-EXPECTED", string user = "U-OWNER", int expires = 43200) =>
        http.Responses.Enqueue(new { ok = true, team = new { id = team }, authed_user = new {
            id = user, scope = SlackScopes, token_type = "user", access_token = "first-access",
            refresh_token = "first-refresh", expires_in = expires
        }});

    [Theory]
    [InlineData("T-OTHER","U-OWNER")]
    [InlineData("T-EXPECTED","U-OTHER")]
    public async Task Slack_validates_team_and_configured_user(string team, string user)
    {
        config["WORK_SLACK_USER_ID"] = "U-OWNER";
        var start = await work.BeginAsync("slack", default);
        SlackGrant(team,user);
        Assert.Equal("wrong-account", await work.CompleteAsync("slack", State(start), start.BrowserNonce, "code", false, default));
        Assert.False((await work.StatusAsync(default))["slack"].Connected);
    }

    [Fact]
    public async Task Rotating_slack_refresh_tokens_are_persisted_after_each_exchange_and_revocation_unlinks()
    {
        var start = await work.BeginAsync("slack", default);
        SlackGrant(expires:1);
        Assert.Equal("connected", await work.CompleteAsync("slack", State(start), start.BrowserNonce, "code", false, default));
        http.Responses.Enqueue(new { ok = true, token_type = "user", access_token = "second-access", refresh_token = "second-refresh", expires_in = 1 });
        Assert.Equal("second-access", await work.GetAccessTokenAsync("slack", default));
        Assert.Contains("refresh_token=first-refresh", http.Requests.Last().Body);
        http.Responses.Enqueue(new { ok = false, error = "invalid_refresh_token" });
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("slack", default));
        Assert.Contains("refresh_token=second-refresh", http.Requests.Last().Body);
        Assert.False((await work.StatusAsync(default))["slack"].Connected);
    }

    [Fact]
    public async Task Config_pins_trusted_https_origin_and_fails_closed_for_invalid_key()
    {
        config["WORK_BRIEF_ORIGIN"] = null;
        config["RENDER_EXTERNAL_URL"] = "https://render.example.test";
        config["WORK_BRIEF_ENCRYPTION_KEY"] = null;
        config["GARMIN_ENC_KEY"] = new string('g',48);
        Assert.True((await work.StatusAsync(default))["gmail"].Configured);
        config["WORK_BRIEF_ENCRYPTION_KEY"] = "invalid";
        Assert.False((await work.StatusAsync(default))["gmail"].Configured);
        config["WORK_BRIEF_ORIGIN"] = "http://render.example.test";
        Assert.Null(work.PublicOrigin);
    }
}
