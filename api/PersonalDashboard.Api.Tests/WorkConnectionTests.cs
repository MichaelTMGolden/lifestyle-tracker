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
    private const string PersonalScope = "https://www.googleapis.com/auth/gmail.modify";
    private const string CalendarScope = "https://www.googleapis.com/auth/calendar.events.owned.readonly";
    private const string CalendarGrantScopes = CalendarScope + " openid https://www.googleapis.com/auth/userinfo.email";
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

    private void ConfigurePersonal()
    {
        config["PERSONAL_GOOGLE_ACCOUNT"] = "home@example.test";
        config["PERSONAL_GOOGLE_CLIENT_ID"] = "personal-client";
        config["PERSONAL_GOOGLE_CLIENT_SECRET"] = "personal-secret";
    }

    private async Task<string> ConnectPersonal(string account = "home@example.test", int expires = 3600, string scope = PersonalScope)
    {
        var start = await work.BeginAsync("personal-gmail", default);
        http.Responses.Enqueue(new { scope, access_token = "home-access", refresh_token = "home-refresh", expires_in = expires });
        if (scope == PersonalScope) http.Responses.Enqueue(new { emailAddress = account });
        return await work.CompleteAsync("personal-gmail", State(start), start.BrowserNonce, "code", false, default);
    }

    [Fact]
    public async Task Personal_mail_cannot_fall_back_to_work_or_grant_access_to_the_wrong_mailbox()
    {
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Configured);
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.BeginAsync("personal-gmail", default));
        ConfigurePersonal();
        config["PERSONAL_GOOGLE_ACCOUNT"] = "Owner@example.test";
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Configured);
        config["PERSONAL_GOOGLE_ACCOUNT"] = "home@example.test";
        Assert.True((await work.StatusAsync(default))["personal-gmail"].Configured);
        Assert.Equal("wrong-account", await ConnectPersonal("owner@example.test"));
        Assert.Equal("retry", await ConnectPersonal(scope: GmailScope));
        Assert.Equal("retry", await ConnectPersonal(scope: PersonalScope + " " + CalendarScope));
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Connected);
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("personal-gmail", default));
        Assert.Equal("connected", await ConnectPersonal());
        config["PERSONAL_GOOGLE_ACCOUNT"] = "other@example.test";
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Connected);
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("personal-gmail", default));
    }

    [Fact]
    public async Task Personal_mail_uses_a_separate_grant_and_disconnect_preserves_work_brief_mail_and_calendar()
    {
        ConfigurePersonal();
        config["SHARED_WORK_CALENDAR_ID"] = "owner@example.test";
        var workStart = await work.BeginAsync("gmail", default);
        var calendar = await work.BeginAsync("calendar", default);
        var personal = await work.BeginAsync("personal-gmail", default);
        var query = QueryHelpers.ParseQuery(new Uri(personal.Url).Query);
        Assert.Equal("personal-client", query["client_id"].Single());
        Assert.Equal("home@example.test", query["login_hint"].Single());
        Assert.Equal("https://work.example.test/api/work-brief/connections/gmail/callback", query["redirect_uri"].Single());
        Assert.Equal("S256", query["code_challenge_method"].Single());
        Assert.Equal("false", query["include_granted_scopes"].Single());
        Assert.Equal(PersonalScope, query["scope"].Single());
        Assert.Equal("personal-gmail", WorkConnections.CallbackSource("gmail", State(personal)));
        Assert.Equal("retry", await work.CompleteAsync("personal-gmail", State(personal), calendar.BrowserNonce, "code", false, default));
        Assert.Equal("retry", await work.CompleteAsync("gmail", State(personal), personal.BrowserNonce, "code", false, default));
        Assert.Empty(http.Requests);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.All(await db.WorkBriefConnections.ToListAsync(), row => Assert.True(row.Source.Length <= 16));
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = "prior-brief" });
        await db.SaveChangesAsync();
        GmailGrant();
        Assert.Equal("connected", await work.CompleteAsync("gmail", State(workStart), workStart.BrowserNonce, "code", false, default));
        http.Responses.Enqueue(new { scope = "https://www.googleapis.com/auth/calendar.events.readonly openid email",
            access_token = "calendar-access", refresh_token = "calendar-refresh", expires_in = 3600 });
        http.Responses.Enqueue(new { email = "home@example.test", email_verified = true });
        Assert.Equal("connected", await work.CompleteAsync("calendar", State(calendar), calendar.BrowserNonce, "code", false, default));
        http.Responses.Enqueue(new { scope = PersonalScope, access_token = "home-access", refresh_token = "home-refresh", expires_in = 1 });
        http.Responses.Enqueue(new { emailAddress = "home@example.test" });
        Assert.Equal("connected", await work.CompleteAsync("personal-gmail", State(personal), personal.BrowserNonce, "code", false, default));
        Assert.True((await work.StatusAsync(default))["personal-gmail"].Connected);
        Assert.DoesNotContain("home-access", (await db.WorkBriefConnections.AsNoTracking().SingleAsync(r => r.Source == "personal-gmail")).Ciphertext);
        http.Responses.Enqueue(new { scope = PersonalScope, access_token = "refreshed-home", expires_in = 3600 });
        http.Responses.Enqueue(new { emailAddress = "home@example.test" });
        Assert.Equal("refreshed-home", await work.GetAccessTokenAsync("personal-gmail", default));
        Assert.Contains("refresh_token=home-refresh", http.Requests[^2].Body);
        Assert.Equal("refreshed-home", http.Requests[^1].Bearer);
        Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/profile", http.Requests[^1].Url.AbsoluteUri);
        await work.RemoveAsync("personal-gmail", default);
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Connected);
        Assert.Equal("gmail-test-access", await work.GetAccessTokenAsync("gmail", default));
        Assert.Equal("calendar-access", await work.GetAccessTokenAsync("calendar", default));
        Assert.Equal("prior-brief", (await db.AppSecrets.AsNoTracking().SingleAsync()).Value);
    }

    [Theory]
    [InlineData(GmailScope, "home@example.test")]
    [InlineData(PersonalScope, "owner@example.test")]
    public async Task Personal_mail_refresh_rejects_mismatched_scope_or_address(string scope, string emailAddress)
    {
        ConfigurePersonal();
        Assert.Equal("connected", await ConnectPersonal(expires: 1));
        http.Responses.Enqueue(new { scope, access_token = "wrong-token", expires_in = 3600 });
        if (scope == PersonalScope) http.Responses.Enqueue(new { emailAddress });
        var failure = await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("personal-gmail", default));
        Assert.Equal(409, failure.StatusCode);
        Assert.False((await work.StatusAsync(default))["personal-gmail"].Connected);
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
    public async Task Unexpected_refreshed_Gmail_scopes_require_reconnection()
    {
        var start = await work.BeginAsync("gmail", default);
        GmailGrant(expires:1);
        Assert.Equal("connected", await work.CompleteAsync("gmail", State(start), start.BrowserNonce, "code", false, default));
        http.Responses.Enqueue(new { scope = GmailScope + " https://www.googleapis.com/auth/gmail.send", access_token = "expanded", expires_in = 3600 });
        var failure = await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("gmail", default));
        Assert.Equal(409, failure.StatusCode);
        Assert.False((await work.StatusAsync(default))["gmail"].Connected);
    }

    [Fact]
    public async Task Calendar_uses_existing_google_callback_but_separate_consent_identity_refresh_and_storage()
    {
        var mail = await work.BeginAsync("gmail", default);
        var calendar = await work.BeginAsync("calendar", default);
        var query = QueryHelpers.ParseQuery(new Uri(calendar.Url).Query);
        Assert.Equal(CalendarGrantScopes, query["scope"].Single());
        Assert.Equal("https://work.example.test/api/work-brief/connections/gmail/callback", query["redirect_uri"].Single());
        Assert.Equal("S256", query["code_challenge_method"].Single());
        Assert.Equal("calendar", WorkConnections.CallbackSource("gmail", State(calendar)));
        Assert.Equal("gmail", WorkConnections.CallbackSource("gmail", State(mail)));
        Assert.Equal("retry", await work.CompleteAsync("calendar", State(calendar), mail.BrowserNonce, "code", false, default));
        Assert.Empty(http.Requests);
        http.Responses.Enqueue(new { scope = CalendarGrantScopes, access_token = "cal-access", refresh_token = "cal-refresh", expires_in = 1 });
        http.Responses.Enqueue(new { email = "owner@example.test", email_verified = true });
        Assert.Equal("connected", await work.CompleteAsync("calendar", State(calendar), calendar.BrowserNonce, "code", false, default));
        Assert.Equal("https://openidconnect.googleapis.com/v1/userinfo", http.Requests.Last().Url.AbsoluteUri);
        Assert.Equal("cal-access", http.Requests.Last().Bearer);
        var status = await work.StatusAsync(default);
        Assert.True(status["calendar"].Connected);
        Assert.False(status["gmail"].Connected);
        http.Responses.Enqueue(new { access_token = "refreshed", expires_in = 3600 });
        Assert.Equal("refreshed", await work.GetAccessTokenAsync("calendar", default));
        Assert.Contains("refresh_token=cal-refresh", http.Requests.Last().Body);
        GmailGrant();
        Assert.Equal("connected", await work.CompleteAsync("gmail", State(mail), mail.BrowserNonce, "mail-code", false, default));
        await work.RemoveAsync("calendar", default);
        status = await work.StatusAsync(default);
        Assert.False(status["calendar"].Connected);
        Assert.True(status["gmail"].Connected);
    }

    [Theory]
    [InlineData(CalendarGrantScopes, "someone@example.test", true, "wrong-account")]
    [InlineData(CalendarGrantScopes, "owner@example.test", false, "retry")]
    [InlineData("openid email", "owner@example.test", true, "retry")]
    [InlineData(CalendarGrantScopes + " https://www.googleapis.com/auth/calendar.events", "owner@example.test", true, "retry")]
    public async Task Calendar_requires_the_verified_work_account_and_the_exact_read_only_grant(
        string scope, string email, bool verified, string expected)
    {
        var start = await work.BeginAsync("calendar", default);
        http.Responses.Enqueue(new { scope, access_token = "cal-access", refresh_token = "cal-refresh", expires_in = 3600 });
        http.Responses.Enqueue(new { email, email_verified = verified });
        Assert.Equal(expected, await work.CompleteAsync("calendar", State(start), start.BrowserNonce, "code", false, default));
        Assert.False((await work.StatusAsync(default))["calendar"].Connected);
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

    [Fact]
    public async Task Personal_calendar_grant_is_pinned_to_the_shared_calendar_identity_and_read_only_scope()
    {
        config["PERSONAL_GOOGLE_ACCOUNT"] = "personal@example.test";
        Assert.False((await work.StatusAsync(default))["calendar"].Configured);
        config["PERSONAL_GOOGLE_CLIENT_ID"] = "personal-client";
        config["PERSONAL_GOOGLE_CLIENT_SECRET"] = "test-secret";
        config["SHARED_WORK_CALENDAR_ID"] = "primary";
        Assert.False((await work.StatusAsync(default))["calendar"].Configured);
        config["SHARED_WORK_CALENDAR_ID"] = "personal@example.test";
        Assert.False((await work.StatusAsync(default))["calendar"].Configured);
        config["SHARED_WORK_CALENDAR_ID"] = "owner@example.test";
        const string scopes = "https://www.googleapis.com/auth/calendar.events.readonly openid email";
        async Task<string> Connect(string email, string returnedScopes)
        {
            var start = await work.BeginAsync("calendar", default);
            var query = QueryHelpers.ParseQuery(new Uri(start.Url).Query);
            Assert.Equal("personal-client", query["client_id"].Single());
            Assert.Equal("personal@example.test", query["login_hint"].Single());
            Assert.Contains("calendar.events.readonly", query["scope"].Single());
            http.Responses.Enqueue(new { scope = returnedScopes, access_token = "shared-access", refresh_token = "refresh", expires_in = 3600 });
            if (returnedScopes == scopes) http.Responses.Enqueue(new { email, email_verified = true });
            return await work.CompleteAsync("calendar", State(start), start.BrowserNonce, "code", false, default);
        }

        Assert.Equal("wrong-account", await Connect("owner@example.test", scopes));
        Assert.Equal("retry", await Connect("personal@example.test", scopes + " https://www.googleapis.com/auth/calendar.events"));
        Assert.Equal("connected", await Connect("personal@example.test", scopes));
        var status = (await work.StatusAsync(default))["calendar"];
        Assert.True(status.ViaPersonalAccount);
        Assert.True(status.Connected);
        Assert.Equal("shared-access", await work.GetAccessTokenAsync("calendar", default));
        Assert.False((await work.StatusAsync(default))["gmail"].Connected);
        config["SHARED_WORK_CALENDAR_ID"] = "other@example.test";
        Assert.False((await work.StatusAsync(default))["calendar"].Connected);
        await Assert.ThrowsAsync<WorkConnectionException>(() => work.GetAccessTokenAsync("calendar", default));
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
