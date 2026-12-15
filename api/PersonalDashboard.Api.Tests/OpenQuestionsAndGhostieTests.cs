using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.OpenQuestions;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class OpenQuestionsAndGhostieTests
{
    private static AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);

    [Fact]
    public void Schedule_parses_0730_morning_full_sweep_and_every_3h_delta_checkpoints_in_Dublin()
    {
        var config = new ConfigurationBuilder().Build();
        var checkpoints = OpenQuestionSchedule.ParseCheckpoints(config);

        var morning = Assert.Single(checkpoints, c => c.FullSweep);
        Assert.Equal(new TimeOnly(7, 30), morning.LocalTime);
        Assert.Equal(5, checkpoints.Count(c => !c.FullSweep));

        // 07:00 UTC in December (Dublin = UTC+0) -> next is 07:30 full sweep
        var (nextMorning, targetMorning) = OpenQuestionSchedule.NextCheckpoint(
            DateTimeOffset.Parse("2026-12-15T07:00:00Z"), checkpoints);
        Assert.True(targetMorning.FullSweep);
        Assert.Equal(DateTimeOffset.Parse("2026-12-15T07:30:00Z"), nextMorning);

        // 08:00 UTC -> next is 11:00 delta sweep
        var (nextDelta, targetDelta) = OpenQuestionSchedule.NextCheckpoint(
            DateTimeOffset.Parse("2026-12-15T08:00:00Z"), checkpoints);
        Assert.False(targetDelta.FullSweep);
        Assert.Equal(DateTimeOffset.Parse("2026-12-15T11:00:00Z"), nextDelta);

        // Summer BST (Dublin = UTC+1): 06:00 UTC = 07:00 Dublin -> next is 06:30 UTC (07:30 Dublin)
        var (bstMorning, bstTarget) = OpenQuestionSchedule.NextCheckpoint(
            DateTimeOffset.Parse("2026-06-15T06:00:00Z"), checkpoints);
        Assert.True(bstTarget.FullSweep);
        Assert.Equal(DateTimeOffset.Parse("2026-06-15T06:30:00Z"), bstMorning);
    }

    [Fact]
    public void PriorityChannels_matches_tech_testing_stability_and_alerts_variants()
    {
        Assert.True(PriorityChannels.Matches("#tech"));
        Assert.True(PriorityChannels.Matches("testing"));
        Assert.True(PriorityChannels.Matches("prod-stability"));
        Assert.True(PriorityChannels.Matches("sys-bella-alerts"));
        Assert.False(PriorityChannels.Matches("random-watercooler"));
    }

    [Fact]
    public void Classifier_captures_group_dms_pr_reviews_priority_alerts_and_separates_placeholder_from_answer()
    {
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");

        // 1. Group DM with 5 follow-up lines after the opening ask (fixing TakeLast(3) & mpim drops)
        var groupDm = new CandidateConversation(
            "slack", "work", "th:G999:1700.1", "Group DM · mpdm-sarah--maya", IsDirect: true, PriorityChannel: false,
            "https://team.slack.com/archives/G999/p17001",
            [
                new("1700.1", "Sarah", "U2", false, now.AddHours(-3), "Curious what you think about moving the release window to Thursday?", null),
                new("1700.2", "Sarah", "U2", false, now.AddHours(-3).AddMinutes(1), "Attaching screenshot 1", null),
                new("1700.3", "Sarah", "U2", false, now.AddHours(-3).AddMinutes(2), "Attaching screenshot 2", null),
                new("1700.4", "Sarah", "U2", false, now.AddHours(-3).AddMinutes(3), "And the staging link", null),
                new("1700.5", "You", "U1", true, now.AddHours(-2), "Let me check after standup and get back to you", null),
            ]);

        // 2. Untagged PR review ask & stability alert in #tech / #stability
        var techPr = new CandidateConversation(
            "slack", "work", "th:CTECH:1800.1", "#tech", IsDirect: false, PriorityChannel: true,
            "https://team.slack.com/archives/CTECH/p18001",
            [
                new("1800.1", "Liam", "U3", false, now.AddHours(-1), "Could someone review https://github.com/acme/app/pull/1091?", null),
            ]);

        var stabilityAlert = new CandidateConversation(
            "slack", "work", "th:CSTAB:1900.1", "#stability", IsDirect: false, PriorityChannel: true,
            "https://team.slack.com/archives/CSTAB/p19001",
            [
                new("1900.1", "AlertBot", "bot:alerts", false, now.AddMinutes(-30), "502 errors spiking on staging worker rollout", null),
            ]);

        // 3. Existing open question that now received a substantive answer
        var existingRow = new OpenQuestion
        {
            Id = 10,
            QuestionKey = "work_gmail:th_abc:msg_1",
            Provider = "work_gmail",
            Scope = "work",
            Kind = "question",
            Status = "open",
            ThreadId = "th_abc",
            SenderName = "Elena",
            Title = "Approve Q1 budget table",
            AskedAt = now.AddDays(-1)
        };
        var answeredEmail = new CandidateConversation(
            "work_gmail", "work", "th_abc", "Q1 Budget", IsDirect: true, PriorityChannel: false,
            "https://mail.google.com/mail/#all/th_abc",
            [
                new("msg_1", "Elena", "elena@acme.test", false, now.AddDays(-1), "Can you approve the Q1 budget table?", null),
                new("msg_2", "You", "me@acme.test", true, now.AddMinutes(-10), "Approved — numbers look good, go ahead and submit.", null),
            ]);

        var existingLookup = new Dictionary<string, List<OpenQuestion>>(StringComparer.Ordinal)
        {
            ["work_gmail|th_abc"] = [existingRow]
        };

        var result = OpenQuestionClassifier.ClassifyHeuristic(
            [groupDm, techPr, stabilityAlert, answeredEmail],
            existingLookup);

        // Group DM opening ask kept & marked promised_followup because owner only said "Let me check..."
        var sarahAsk = Assert.Single(result.Detected, d => d.ThreadId == "th:G999:1700.1");
        Assert.Equal("promised_followup", sarahAsk.Status);
        Assert.Contains("Let me check", sarahAsk.OwnerAckNote);

        // PR review in #tech kept as kind="review"
        var prAsk = Assert.Single(result.Detected, d => d.ThreadId == "th:CTECH:1800.1");
        Assert.Equal("review", prAsk.Kind);
        Assert.Equal("open", prAsk.Status);

        // Stability alert in #stability kept as kind="alert"
        var stabAsk = Assert.Single(result.Detected, d => d.ThreadId == "th:CSTAB:1900.1");
        Assert.Equal("alert", stabAsk.Kind);

        // Existing email question closed by substantive reply in same thread
        var update = Assert.Single(result.Updates);
        Assert.Equal("work_gmail:th_abc:msg_1", update.QuestionKey);
        Assert.Equal("answered", update.NewStatus);
    }

    [Fact]
    public async Task Gmail_thread_isolation_keeps_Thread_A_open_even_when_owner_emails_same_person_in_Thread_B()
    {
        var now = DateTimeOffset.Parse("2026-12-15T14:00:00Z");
        var handler = new FakeMultiSourceHandler(now);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WORK_GMAIL_ACCOUNT"] = "owner@work.test",
            ["PERSONAL_GOOGLE_ACCOUNT"] = "owner@personal.test",
        }).Build();

        using var http = new HttpClient(handler);
        var gmailSource = new OpenQuestionGmailSource(http, config);

        var workRead = await gmailSource.ReadSinceAsync(
            "work-token", "work_gmail", "work", "WORK_GMAIL_ACCOUNT",
            now.AddDays(-2), now, fullSweep: true, new HashSet<string>(), default);

        var classified = OpenQuestionClassifier.ClassifyHeuristic(workRead.Conversations, []);

        // Thread A ("Can you sign off the API contract?") has NO reply in Thread A, even though owner sent an email to alex@work.test in Thread B!
        var threadA = Assert.Single(classified.Detected, d => d.ThreadId == "11aa");
        Assert.Equal("open", threadA.Status);
        Assert.Contains("API contract", threadA.Quote);

        // Personal Gmail captures real personal question and skips marketing newsletter with List-Unsubscribe
        var personalRead = await gmailSource.ReadSinceAsync(
            "personal-token", "personal_gmail", "personal", "PERSONAL_GOOGLE_ACCOUNT",
            now.AddDays(-2), now, fullSweep: true, new HashSet<string>(), default);
        var personalClassified = OpenQuestionClassifier.ClassifyHeuristic(personalRead.Conversations, []);
        var landlord = Assert.Single(personalClassified.Detected);
        Assert.Equal("personal_gmail", landlord.Provider);
        Assert.Equal("personal", landlord.Scope);
        Assert.Contains("lease renewal", landlord.Quote);
    }

    [Fact]
    public async Task WhatsApp_ingest_sync_snooze_wakeup_and_Ghostie_live_tools_work_end_to_end()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.Parse("2026-12-15T15:00:00Z");

        // 1. Ingest WhatsApp messages (one unanswered, one with placeholder ack)
        var stored = await WhatsAppSidecarClient.StoreBatchAsync(db,
        [
            new("chat1:m1", "353871111111@s.whatsapp.net", "Aoife", "353871111111@s.whatsapp.net", "Aoife", false, false, null,
                "What time should we arrive on Saturday?", now.AddHours(-4)),
            new("chat2:m1", "353872222222@s.whatsapp.net", "Ciaran", "353872222222@s.whatsapp.net", "Ciaran", false, false, null,
                "Can you send me the guitar stems?", now.AddHours(-2)),
            new("chat2:m2", "353872222222@s.whatsapp.net", "Ciaran", "me", "You", true, false, null,
                "I'll check tonight and send them over", now.AddHours(-1)),
        ], default);
        Assert.Equal(3, stored);

        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()))
            .AddHttpClient()
            .BuildServiceProvider();
        var httpFactory = new OfflineSidecarHttpFactory();
        var workConns = new WorkConnections(services.GetRequiredService<IServiceScopeFactory>(), config, httpFactory);
        var waClient = new WhatsAppSidecarClient(httpFactory, config);
        var syncSvc = new OpenQuestionSyncService(db, workConns, workConns, httpFactory, waClient, config);

        var bundle = await syncSvc.SyncAsync(fullSweep: false, ["whatsapp"], default);
        Assert.Equal(2, bundle.Counts.TotalActive);
        Assert.Equal(1, bundle.Counts.Open);
        Assert.Equal(1, bundle.Counts.PromisedFollowup);

        var aoife = Assert.Single(bundle.Items, i => i.SenderName == "Aoife");
        var ciaran = Assert.Single(bundle.Items, i => i.SenderName == "Ciaran");
        Assert.Equal("open", aoife.Status);
        Assert.Equal("promised_followup", ciaran.Status);

        // 2. Snooze Aoife's question until tomorrow, then verify it wakes up on tomorrow's read!
        var today = OpenQuestionSyncService.DublinToday(now);
        var snoozed = await syncSvc.TriageAsync(aoife.Id, new("snooze", today.AddDays(1)), today, default);
        Assert.Equal("snoozed", snoozed!.Status);

        var afterSnooze = await syncSvc.ReadBundleAsync(now, default);
        Assert.Single(afterSnooze.Items);
        Assert.Single(afterSnooze.SnoozedItems);

        // Fast-forward 24h -> wakes automatically!
        var tomorrowBundle = await syncSvc.ReadBundleAsync(now.AddDays(1), default);
        Assert.Equal(2, tomorrowBundle.Items.Count);
        Assert.Empty(tomorrowBundle.SnoozedItems);

        // 3. Ghostie ChatDayOverview + get_open_questions + propose_triage_open_question
        var clock = new ClientClock(0) { UtcNow = now.AddDays(1).UtcDateTime };
        var overviewJson = JsonSerializer.SerializeToElement(
            await ChatDayOverview.ReadAsync(db, clock, httpFactory, config, default),
            JsonSerializerOptions.Web);
        Assert.Equal(2, overviewJson.GetProperty("openQuestions").GetProperty("totalActive").GetInt32());

        var ledgerArgs = JsonSerializer.SerializeToElement(new { provider = "whatsapp", status = "active", query = (string?)null, refreshNow = false });
        var ledgerJson = JsonSerializer.SerializeToElement(
            await ChatOpenQuestions.ReadLedgerAsync(db, syncSvc, clock, ledgerArgs, default),
            JsonSerializerOptions.Web);
        Assert.Equal(2, ledgerJson.GetProperty("totalMatches").GetInt32());

        var chatActions = new ChatActions(db, new EphemeralDataProtectionProvider(), config);
        var triageArgs = JsonSerializer.SerializeToElement(new
        {
            questionId = (int?)aoife.Id,
            matchText = (string?)null,
            action = "todo",
            snoozeUntil = (string?)null,
            note = "Confirm Saturday arrival time with Aoife"
        });
        var preview = await chatActions.ProposeAsync(ChatOpenQuestions.TriageActionName, triageArgs, clock, default);
        Assert.Equal("Turn open question into Plan task", preview.Title);

        var confirmResult = await chatActions.ConfirmAsync(preview.Token, clock, default);
        Assert.Equal(200, ((IStatusCodeHttpResult)confirmResult).StatusCode);

        var createdTodo = Assert.Single(db.TodoItems);
        Assert.Equal("Confirm Saturday arrival time with Aoife", createdTodo.Title);
        Assert.Equal("personal", createdTodo.Scope);
    }

    private sealed class OfflineSidecarHttpFactory : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(new { error = "offline" })
            });
    }

    private sealed class FakeMultiSourceHandler(DateTimeOffset now) : HttpMessageHandler
    {
        private static string B64Url(string s) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var token = req.Headers.Authorization?.Parameter;
            var path = req.RequestUri!.AbsolutePath;
            bool isWork = token == "work-token";

            if (path.EndsWith("/profile"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { emailAddress = isWork ? "owner@work.test" : "owner@personal.test" })
                });
            }
            if (path.EndsWith("/threads"))
            {
                var ids = isWork
                    ? new[] { new { id = "11aa" }, new { id = "22bb" } }
                    : new[] { new { id = "33cc" }, new { id = "44dd" } };
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { threads = ids })
                });
            }
            if (path.Contains("/threads/11aa"))
            {
                // Thread A: unanswered ask from Alex
                return Task.FromResult(ThreadResponse("11aa",
                    Msg("1101", "11aa", now.AddHours(-5), ["INBOX"], "Alex <alex@work.test>", "owner@work.test", "API Contract", "Can you sign off the API contract today?", unsub: false)));
            }
            if (path.Contains("/threads/22bb"))
            {
                // Thread B: owner sent an unrelated email to Alex AFTER Thread A! Must NOT close Thread A!
                return Task.FromResult(ThreadResponse("22bb",
                    Msg("2201", "22bb", now.AddHours(-1), ["SENT"], "owner@work.test", "alex@work.test", "Lunch Friday", "See you at 1pm!", unsub: false)));
            }
            if (path.Contains("/threads/33cc"))
            {
                // Personal Thread C: real question from landlord
                return Task.FromResult(ThreadResponse("33cc",
                    Msg("3301", "33cc", now.AddHours(-6), ["INBOX"], "Dermot <dermot@example.org>", "owner@personal.test", "Lease", "Are you happy to sign the lease renewal for next month?", unsub: false)));
            }
            // Personal Thread D: automated marketing blast with List-Unsubscribe -> must be ignored
            return Task.FromResult(ThreadResponse("44dd",
                Msg("4401", "44dd", now.AddHours(-2), ["INBOX"], "Deals <no-reply@shop.example>", "owner@personal.test", "50% Off", "Want to save 50% today?", unsub: true)));
        }

        private static HttpResponseMessage ThreadResponse(string id, params object[] messages) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id, messages }) };

        private static object Msg(string id, string threadId, DateTimeOffset at, string[] labels, string from, string to, string subject, string text, bool unsub)
        {
            var headers = new List<object>
            {
                new { name = "From", value = from },
                new { name = "To", value = to },
                new { name = "Subject", value = subject },
            };
            if (unsub) headers.Add(new { name = "List-Unsubscribe", value = "<mailto:unsub@shop.example>" });
            return new
            {
                id,
                threadId,
                internalDate = at.ToUnixTimeMilliseconds().ToString(),
                labelIds = labels,
                payload = new
                {
                    mimeType = "text/plain",
                    headers,
                    body = new { data = B64Url(text) }
                }
            };
        }
    }
}
