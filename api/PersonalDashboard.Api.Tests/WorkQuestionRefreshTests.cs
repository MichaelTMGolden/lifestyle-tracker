using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

// DailyBriefRefresh deliberately rejects concurrent refreshes, even across test databases.
[CollectionDefinition("Question refresh", DisableParallelization = true)]
public sealed class QuestionRefreshCollection;

[Collection("Question refresh")]
public sealed class WorkQuestionRefreshTests
{
    private const string Ask = "Which layout should we use for the new intake screen?";
    private const string Title = "Choose an intake layout for Maya";
    private const string Owner = "owner@example.test";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_after_refresh_uses_verified_reply_state(bool replied)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = "test", ["WORK_GMAIL_ACCOUNT"] = Owner
        }).Build();
        using var provider = new Provider();
        await using var db = new AppDbContext(options);
        var service = new DailyBriefRefresh(db, new WorkBriefGenerator(provider, provider, config), config, provider, provider);
        var question = (await service.RefreshAsync(false, default)).First!;
        await WorkQuestionCompletion.MarkItemDoneAsync(question.Key, db, default);
        provider.Replied = replied;
        await service.RefreshAsync(false, default);
        Assert.Null((await WorkBriefEndpoints.ReadLatestAsync(db, provider, config, default))!.First);
        await using var reopened = new AppDbContext(options);
        await WorkQuestionCompletion.UndoAsync(question.Key, reopened, default);
        var visible = await WorkBriefEndpoints.ReadLatestAsync(reopened, provider, config, default);
        Assert.Equal(replied ? null : question.Key, visible!.First?.Key);
    }

    [Fact]
    public async Task Archived_question_survives_disconnected_day_and_server_restart_then_a_sent_reply_clears_today_and_chat()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = "test", ["WORK_GMAIL_ACCOUNT"] = Owner
        }).Build();
        using var provider = new Provider();
        DailyBriefRefresh Service(AppDbContext db) => new(db, new WorkBriefGenerator(provider, provider, config), config, provider, provider);
        async Task AssertChatCount(AppDbContext db, int expected)
        {
            var args = JsonSerializer.SerializeToElement(new { section = "owe", query = "Maya", offset = 0 });
            var result = JsonSerializer.SerializeToElement(await ChatWorkItems.ReadAsync(db, provider, config, args, default));
            Assert.Equal(expected, result.GetProperty("totalMatches").GetInt32());
        }

        using (var first = new AppDbContext(dbOptions))
        {
            var refresh = Service(first);
            var discovered = await refresh.RefreshAsync(false, default);
            Assert.Equal(Title, discovered.First?.Title);
            Assert.True(discovered.First!.IsTrackedQuestion);
            Assert.Equal("Maya", discovered.First.RequestedBy);
            Assert.Equal(provider.AskedMs, discovered.First.AskedAt!.Value.ToUnixTimeMilliseconds());
            Assert.Equal(1, discovered.QuestionScan!["Gmail"]);
            await AssertChatCount(first, 1);
            // Advance the persisted daily snapshot by one calendar boundary; no production clock or sleep needed.
            var stored = await refresh.LatestAsync(default);
            var previousDay = stored! with { Brief = stored.Brief with { Day = stored.Brief.Day.AddDays(-1) } };
            (await first.AppSecrets.FindAsync(DailyBriefRefresh.StorageKey))!.Value =
                SecretCrypto.Encrypt(JsonSerializer.Serialize(previousDay));
            await first.SaveChangesAsync();
        }
        provider.Connected = false;
        using (var restart = new AppDbContext(dbOptions))
        {
            var outage = await Service(restart).RefreshAsync(true, default);
            Assert.Null(outage.WorkRefreshedAt);
            Assert.Equal(Title, outage.First?.Title);
            Assert.Contains(outage.Warnings, w => w.Contains("could not be refreshed"));
            var saved = await WorkBriefEndpoints.ReadLatestAsync(restart, provider, config, default);
            Assert.Equal(Title, saved!.First?.Title);
            await AssertChatCount(restart, 1);
        }
        provider.Connected = true;
        provider.Replied = true;
        await using var reconnected = new AppDbContext(dbOptions);
        var answered = await Service(reconnected).RefreshAsync(false, default);
        Assert.Null(answered.First);
        Assert.Empty(answered.Owe);
        await AssertChatCount(reconnected, 0);
        Assert.Null((await WorkBriefEndpoints.ReadLatestAsync(reconnected, provider, config, default))!.First);
        Assert.Equal(1, provider.ClassifierCalls);
        Assert.Equal(1, provider.MetadataRechecks);
    }

    [Fact]
    public async Task Slack_bookmark_is_resolved_during_save_after_generation_and_persists_into_next_snapshot()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OPENAI_API_KEY"] = "test", ["WORK_SLACK_TEAM_ID"] = "TTEST", ["WORK_SLACK_USER_ID"] = "UOWNER"
        }).Build();
        using var provider = new Provider("slack");
        DailyBriefRefresh Service(AppDbContext db) => new(db, new WorkBriefGenerator(provider, provider, config), config, provider, provider);
        using (var first = new AppDbContext(dbOptions))
        {
            var discovered = await Service(first).RefreshAsync(false, default);
            Assert.Equal(Title, discovered.First?.Title);
            var link = Assert.Single(discovered.First!.Sources);
            Assert.Equal("Slack message", link.Label);
            Assert.Equal(provider.OfficialSlackLink, link.Url);
            Assert.DoesNotContain(discovered.Warnings, w => w.Contains("link could not be verified"));
            Assert.Equal(1, provider.PermalinkReads);
        }
        await using var reopened = new AppDbContext(dbOptions);
        var saved = await WorkBriefEndpoints.ReadLatestAsync(reopened, provider, config, default);
        Assert.Equal(provider.OfficialSlackLink, Assert.Single(saved!.First!.Sources).Url);
        provider.Replied = true;
        var answered = await Service(reopened).RefreshAsync(false, default);
        Assert.Null(answered.First);
        Assert.Empty(answered.Owe);
        Assert.Equal(Title, Assert.Single(answered.VerifiedSlackFollowUps).Question);
        Assert.Equal(1, provider.PermalinkReads);
    }

    private sealed class Provider(string connectedSource = "gmail") : HttpMessageHandler, IHttpClientFactory, IWorkTokenSource, IHostApplicationLifetime
    {
        internal long AskedMs { get; } = DateTimeOffset.UtcNow.AddDays(-40).ToUnixTimeMilliseconds();
        internal bool Connected { get; set; } = true;
        internal bool Replied { get; set; }
        internal int ClassifierCalls { get; private set; }
        internal int MetadataRechecks { get; private set; }
        internal int PermalinkReads { get; private set; }
        private string AskTs => (AskedMs / 1000m).ToString("0.000000", CultureInfo.InvariantCulture);
        private string ThreadTs => (AskedMs / 1000m - 3600).ToString("0.000000", CultureInfo.InvariantCulture);
        internal string OfficialSlackLink => $"https://example.slack.com/archives/DTEST/p{AskTs.Replace(".", "")}?thread_ts={ThreadTs}&cid=DTEST";
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        public Task<string> GetAccessTokenAsync(string source, CancellationToken ct) =>
            source == connectedSource && Connected ? Task.FromResult("mock") : throw new WorkConnectionException(409, "Source unavailable.");
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.openai.com")
            {
                var payload = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                var schema = payload.GetProperty("response_format").GetProperty("json_schema");
                if (schema.Str("name") == "slack_answer_evidence")
                {
                    var decision = JsonSerializer.Serialize(new { p1 = new { answered = true,
                        askQuote = "layout", replyQuote = "Use the compact layout." } });
                    return Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content = decision } } } });
                }
                Assert.Equal("older_work_questions", schema.GetProperty("name").GetString());
                ClassifierCalls++;
                var content = JsonSerializer.Serialize(new { q1 = new { kind = "decision", title = Title,
                    reason = "Maya needs your selection for the intake design.", anchor = Ask } });
                return Json(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } } });
            }
            if (uri.Host == "slack.com")
            {
                if (uri.AbsolutePath.EndsWith("/auth.test")) return Json(new { ok = true, user_id = "UOWNER", team_id = "TTEST" });
                if (uri.AbsolutePath.EndsWith("/chat.getPermalink"))
                {
                    PermalinkReads++;
                    Assert.Equal(AskTs, QueryHelpers.ParseQuery(uri.Query)["message_ts"].ToString());
                    return Json(new { ok = true, channel = "DTEST", permalink = OfficialSlackLink });
                }
                Assert.EndsWith("/assistant.search.context", uri.AbsolutePath);
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                var filter = body.Str("query");
                var hits = new List<object>();
                if (filter.StartsWith("with:") && body.TryGetProperty("before", out _) &&
                    (!Replied || filter.Contains("in:<#DTEST>", StringComparison.Ordinal)))
                    hits.Add(new { author_user_id = "UMAYA", author_name = "Maya", team_id = "TTEST", channel_id = "DTEST",
                        message_ts = AskTs, thread_ts = ThreadTs, content = Ask, permalink = OfficialSlackLink });
                if (filter.StartsWith("from:") && Replied)
                    hits.Add(new { author_user_id = "UOWNER", team_id = "TTEST", channel_id = "DTEST",
                        message_ts = body.GetProperty("before").GetInt64() - 1 + ".000000", thread_ts = ThreadTs, content = "Use the compact layout." });
                return Json(new { ok = true, results = new { messages = hits } });
            }
            Assert.Equal("gmail.googleapis.com", uri.Host);
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (uri.AbsolutePath.EndsWith("/threads"))
            {
                var historical = query["q"].ToString().Contains("before:");
                var ids = historical && !Replied ? new[] { new { id = "abc" } } : [];
                return Json(new { threads = ids });
            }
            Assert.EndsWith("/threads/abc", uri.AbsolutePath);
            var metadataOnly = query["format"] == "metadata";
            if (metadataOnly) MetadataRechecks++;
            var messages = new List<object> { Message("fa1", AskedMs, "Maya <maya@example.test>", Owner, [], Ask) };
            if (Replied)
            {
                Assert.True(metadataOnly);
                messages.Add(Message("fa2", AskedMs + 86_400_000, Owner, "maya@example.test", ["SENT"], "Use the compact layout."));
            }
            return Json(new { messages });
        }
        private static object Message(string id, long at, string from, string to, string[] labels, string text) => new {
            id, internalDate = at.ToString(), labelIds = labels, snippet = text,
            payload = new { mimeType = "text/plain", headers = new[] {
                new { name = "To", value = to }, new { name = "From", value = from }, new { name = "Subject", value = "Intake design" }
            }}
        };
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
