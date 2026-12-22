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
    public void Forwarded_messages_and_colleague_only_mentions_are_rejected_unless_sender_explicitly_asks_owner()
    {
        var now = DateTimeOffset.Parse("2026-12-15T13:00:00Z");

        // 1. Pure forwarded email with a question buried inside the forward -> must be flagged IsPureForward and rejected!
        var (pureDirect, pureFwd, isPure) = OpenQuestionGmailSource.SplitForwardedAndReplyBody(
            "FYI\n\n---------- Forwarded message ---------\nFrom: Client <c@ext.test>\nCan you send the signed contract by Friday?",
            "Fwd: Contract question");
        Assert.True(isPure);
        Assert.Equal("FYI", pureDirect);
        Assert.Contains("signed contract", pureFwd);

        // 2. Forwarded email where sender adds an explicit ask above the forward -> NOT a pure forward; direct ask is preserved!
        var (askedDirect, askedFwd, isPure2) = OpenQuestionGmailSource.SplitForwardedAndReplyBody(
            "Can you look into why this failed before 4pm?\n\n---------- Forwarded message ---------\nFrom: Ops <ops@ext.test>\nBatch failed.",
            "Fwd: Batch");
        Assert.False(isPure2);
        Assert.Contains("look into why this failed", askedDirect);
        Assert.NotNull(askedFwd);

        // 3. Slack attachment share with no ask vs teammate-only @mention -> rejected by classifier
        using var shareJson = JsonDocument.Parse("""
            {
              "ts": "1765801000.000100",
              "user": "U_SARAH",
              "text": "FYI",
              "attachments": [
                { "is_share": true, "author_name": "Customer", "text": "When will dark mode ship?" }
              ]
            }
            """);
        var parsedShare = OpenQuestionSlackSource.ParseHit(shareJson.RootElement, "C_TECH", "tech", false, null, null);
        Assert.NotNull(parsedShare);
        Assert.True(parsedShare!.IsPureForward);

        var convWithNoise = new CandidateConversation(
            "slack", "work", "th:CTECH:2000.1", "#tech", IsDirect: false, PriorityChannel: true, null,
            [
                new("2000.1", "Sarah", "U2", false, now.AddMinutes(-20),
                    "[CHANNEL_MESSAGE_UNMENTIONED | PURE_FORWARD_NO_DIRECT_ASK]\nFYI\n[FORWARDED / QUOTED CONTENT]: When will dark mode ship?",
                    null, IsPureForward: true),
                new("2000.2", "Sarah", "U2", false, now.AddMinutes(-15),
                    "[ADDRESSED_TO_OTHER_TEAMMATE_ONLY(Liam)]\n@Teammate(Liam) can you restart the staging runner?",
                    null, RecipientRole: "ADDRESSED_TO_OTHER_TEAMMATE_ONLY(Liam)", DirectedToOtherOnly: true),
            ]);

        var res = OpenQuestionClassifier.ClassifyHeuristic([convWithNoise], []);
        Assert.Empty(res.Detected);
    }

    [Fact]
    public async Task Two_stage_pipeline_uses_gpt54mini_for_sweep_and_gpt54_with_xhigh_or_high_reasoning_for_judgment()
    {
        var now = DateTimeOffset.Parse("2026-12-15T07:30:00Z");
        var handler = new FakeTwoModelOpenAiHandler();
        using var http = new HttpClient(handler);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OPENAI_API_KEY"] = "test-openai-key"
        }).Build();

        var conv1 = new CandidateConversation(
            "slack", "work", "th:CSTAB:1", "#stability", IsDirect: false, PriorityChannel: true,
            "https://team.slack.com/archives/CSTAB/p1",
            [new("1", "Maya", "U2", false, now.AddMinutes(-30), "502 errors spiking on checkout API — nobody has looked into this yet", null)]);
        var conv2 = new CandidateConversation(
            "slack", "work", "th:CGEN:2", "#general", IsDirect: false, PriorityChannel: false,
            "https://team.slack.com/archives/CGEN/p2",
            [new("2", "Tom", "U3", false, now.AddMinutes(-20), "Happy Tuesday everyone! Coffee in the kitchen?", null)]);

        var judgeCtx = new OpenQuestionClassifier.JudgeContext(
            DeepMorningSweep: true,
            SavedFeedbackRules: ["Ignore kitchen chatter"],
            ActiveAgentTasks: ["STARTED: Fix login CSS (BAE-101)"]);

        var classified = await OpenQuestionClassifier.ClassifyAsync(http, config, [conv1, conv2], [], judgeCtx, default);

        Assert.Equal(1, classified.SweepCallsMade);
        Assert.Equal(1, classified.JudgeCallsMade);
        Assert.Equal(2, handler.Requests.Count);

        // Stage 1 must use gpt-5.4-mini with reasoning_effort="low"
        Assert.Equal("gpt-5.4-mini", handler.Requests[0].GetProperty("model").GetString());
        Assert.Equal("low", handler.Requests[0].GetProperty("reasoning_effort").GetString());

        // Stage 2 must use gpt-5.4 with reasoning_effort="xhigh" (morning sweep) and only receive shortlisted c1!
        Assert.Equal("gpt-5.4", handler.Requests[1].GetProperty("model").GetString());
        Assert.Equal("xhigh", handler.Requests[1].GetProperty("reasoning_effort").GetString());
        var stage2UserJson = handler.Requests[1].GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains("checkout API", stage2UserJson);
        Assert.DoesNotContain("Coffee in the kitchen", stage2UserJson);
        Assert.Contains("Ignore kitchen chatter", stage2UserJson);
        Assert.Contains("BAE-101", stage2UserJson);

        var item = Assert.Single(classified.Detected);
        Assert.Equal("high", item.Importance);
        Assert.Equal("investigate", item.AttentionType);
        Assert.Equal(20, item.EstimatedMinutes);
        Assert.Contains("Unowned 502 spike", item.WhyMine);
    }

    [Fact]
    public async Task Today_planner_prioritizes_unanswered_or_uninvestigated_work_over_Production_Mixing_during_work_hours_only()
    {
        await using var db = CreateDb();
        var mixing = new Habit { Id = 77, Name = "Production/Mixing", TracksTime = true };
        db.Habits.Add(mixing);
        db.OpenQuestions.Add(new OpenQuestion
        {
            Id = 501,
            QuestionKey = "slack:th:CTECH:501",
            Provider = "slack",
            Scope = "work",
            Kind = "question",
            Importance = "high",
            AttentionType = "investigate",
            EstimatedMinutes = 15,
            WhyMine = "Uninvestigated staging regression in #testing waiting on your check",
            Status = "open",
            ChannelName = "#testing",
            SenderName = "Sarah",
            Title = "Look into staging export timeout before release",
            Summary = "Sarah reported timeouts on staging export",
            SourceUrl = "https://team.slack.com/archives/CTEST/p501",
            AskedAt = DateTimeOffset.Parse("2026-12-15T11:30:00Z"),
            LastActivityAt = DateTimeOffset.Parse("2026-12-15T11:30:00Z"),
        });
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder().Build();
        var noNet = new OfflineSidecarHttpFactory();

        // Tuesday 14:00 (weekday work hours) — even when Production/Mixing had a morning AI pick and the OpenQuestion arrived mid-day!
        var workClock = new ClientClock(0) { UtcNow = new DateTime(2026, 12, 15, 14, 0, 0, DateTimeKind.Utc) };
        var workInputs = await PersonalDashboard.Api.DayPlanning.DayPlanReader.ReadAsync(db, noNet, config, workClock, null, default);
        var mixingCandidate = Assert.Single(workInputs.Candidates, c => c.Id == "habit-77");
        var savedMorningPlan = new PersonalDashboard.Api.DayPlanning.SavedPlan(workClock.Today)
        {
            Picks = [new("habit-77", 25, "Work on track mixdown.", "Afternoon")],
            Fingerprints = new Dictionary<string, string> { ["habit-77"] = PersonalDashboard.Api.DayPlanning.DayPlan.Stamp(mixingCandidate) }
        };

        var duringWorkView = PersonalDashboard.Api.DayPlanning.DayPlan.Build(workInputs, savedMorningPlan, workClock);
        Assert.NotNull(duringWorkView.Current);
        Assert.Equal("open_question", duringWorkView.Current!.Kind);
        Assert.Equal("Look into staging export timeout before release", duringWorkView.Current.Title);
        Assert.Contains("Production/Mixing", duringWorkView.Later.Select(x => x.Title));

        // Tuesday 19:00 (evening after work hours) — work question steps aside and Production/Mixing automatically leads!
        var eveningClock = new ClientClock(0) { UtcNow = new DateTime(2026, 12, 15, 19, 0, 0, DateTimeKind.Utc) };
        var eveningInputs = await PersonalDashboard.Api.DayPlanning.DayPlanReader.ReadAsync(db, noNet, config, eveningClock, null, default);
        var eveningSaved = savedMorningPlan with
        {
            Fingerprints = new Dictionary<string, string>
            {
                ["habit-77"] = PersonalDashboard.Api.DayPlanning.DayPlan.Stamp(eveningInputs.Candidates.Single(c => c.Id == "habit-77"))
            }
        };
        var afterWorkView = PersonalDashboard.Api.DayPlanning.DayPlan.Build(eveningInputs, eveningSaved, eveningClock);
        Assert.NotNull(afterWorkView.Current);
        Assert.Equal("habit", afterWorkView.Current!.Kind);
        Assert.Equal("Production/Mixing", afterWorkView.Current.Title);
    }

    [Fact]
    public async Task Cross_channel_Slack_reply_resolves_open_email_question_and_Flag_teaches_AI_without_muting_sender()
    {
        await using var db = CreateDb();
        var now = DateTimeOffset.Parse("2026-12-15T15:00:00Z");

        // 1. Open Work Email question from Sarah + FYI noise row
        var emailAsk = new OpenQuestion
        {
            QuestionKey = "work_gmail:th_900:m_1",
            Provider = "work_gmail",
            Scope = "work",
            Kind = "question",
            Importance = "high",
            Status = "open",
            ChannelName = "Staging rollout window",
            SenderName = "Sarah Chen",
            Title = "Confirm Thursday staging rollout window",
            Quote = "Can we confirm Thursday 3pm for the staging rollout window?",
            AskedAt = now.AddHours(-3),
            LastActivityAt = now.AddHours(-3),
        };
        var fyiNoise = new OpenQuestion
        {
            QuestionKey = "slack:th:COPS:901",
            Provider = "slack",
            Scope = "work",
            Kind = "question",
            Importance = "normal",
            Status = "open",
            ChannelName = "#ops",
            SenderName = "VendorDigest",
            Title = "Weekly cloud billing summary",
            AskedAt = now.AddHours(-2),
            LastActivityAt = now.AddHours(-2),
        };
        db.OpenQuestions.AddRange(emailAsk, fyiNoise);
        await db.SaveChangesAsync();

        // 2. Owner replies to Sarah in Slack! Cross-channel heuristic & reconciler must match & close the email question
        var slackReplies = new List<OwnerOutboundMessage>
        {
            new("slack", "Slack DM with Sarah Chen", now.AddHours(-1),
                "Hey Sarah, Thursday 3pm works great for the staging rollout window — confirmed!",
                "https://team.slack.com/archives/D_SARAH/p999")
        };

        var crossMatches = OpenQuestionClassifier.ReconcileCrossChannelHeuristic([emailAsk, fyiNoise], slackReplies);
        var resolvedEmail = Assert.Single(crossMatches);
        Assert.Equal(emailAsk.QuestionKey, resolvedEmail.QuestionKey);
        Assert.Equal("answered", resolvedEmail.NewStatus);
        Assert.Contains("Slack DM with Sarah Chen", resolvedEmail.Note);
        Assert.Equal("https://team.slack.com/archives/D_SARAH/p999", resolvedEmail.ReplyUrl);

        // If the Slack reply was only a placeholder ("Saw your email, let me check after lunch"), it becomes promised_followup!
        var placeholderSlack = new List<OwnerOutboundMessage>
        {
            new("slack", "Slack DM with Sarah Chen", now.AddMinutes(-30),
                "Hey Sarah, let me check on the staging rollout window and get back to you",
                "https://team.slack.com/archives/D_SARAH/p998")
        };
        var promisedMatch = Assert.Single(OpenQuestionClassifier.ReconcileCrossChannelHeuristic([emailAsk], placeholderSlack));
        Assert.Equal("promised_followup", promisedMatch.NewStatus);

        // 3. Test 1-tap FlagAsync learning + Forget rule + Brief/Promise general priority over all habits (Reading, Running, Guitar)
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()))
            .AddHttpClient()
            .BuildServiceProvider();
        var httpFactory = new OfflineSidecarHttpFactory();
        var workConns = new WorkConnections(services.GetRequiredService<IServiceScopeFactory>(), config, httpFactory);
        var syncSvc = new OpenQuestionSyncService(db, workConns, workConns, httpFactory, new WhatsAppSidecarClient(httpFactory, config), config);

        var flagged = await syncSvc.FlagAsync(fyiNoise.Id, new("custom_rule", null, "Ignore weekly cloud billing summary digests"), default);
        Assert.Equal("dismissed", flagged!.Status);

        var bundle = await syncSvc.ReadBundleAsync(now, default);
        var rule = Assert.Single(bundle.LearnedRules!);
        Assert.Contains("weekly cloud billing summary", rule.PatternSummary);
        Assert.Single(db.WorkBriefNotes, n => n.Scope == "ongoing" && n.Text.Contains("weekly cloud billing summary"));

        // Deleting the learned rule removes it cleanly
        Assert.True(await syncSvc.DeleteFeedbackAsync(rule.Id, default));
        Assert.Empty((await syncSvc.ReadBundleAsync(now, default)).LearnedRules!);

        // General work-over-habits check: a WorkPromise or WorkBrief request also outranks Reading & Running during work hours
        db.Habits.AddRange(
            new Habit { Id = 81, Name = "Reading", TracksTime = true },
            new Habit { Id = 82, Name = "Running", TracksTime = false });
        await db.SaveChangesAsync();

        var workDay = new DateOnly(2026, 12, 15);
        var briefWithPromise = new WorkBriefResult(workDay, null, [], [], [])
        {
            Promises = [new("p1", "item1", "Send architecture notes to Maya", "Maya sync", now.AddHours(-4), null)]
        };
        var workClock = new ClientClock(0) { UtcNow = new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc) };
        var planInputs = await PersonalDashboard.Api.DayPlanning.DayPlanReader.ReadAsync(db, httpFactory, config, workClock, briefWithPromise, default);
        var readingCand = planInputs.Candidates.Single(c => c.Id == "habit-81");
        var saved = new PersonalDashboard.Api.DayPlanning.SavedPlan(workDay)
        {
            Picks = [new("habit-81", 20, "Read a chapter.", "Morning")],
            Fingerprints = new Dictionary<string, string> { ["habit-81"] = PersonalDashboard.Api.DayPlanning.DayPlan.Stamp(readingCand) }
        };
        var view = PersonalDashboard.Api.DayPlanning.DayPlan.Build(planInputs, saved, workClock);
        // Both the open work email question AND the work promise rank ahead of Reading/Running during work hours!
        Assert.True(view.Current!.Kind is "open_question" or "promise");
    }

    [Fact]
    public async Task WhatsApp_ingest_sync_snooze_wakeup_and_Ghostie_live_tools_work_end_to_end()
    {
        await using var db = CreateDb();
        // SyncAsync reads the wall clock and filters the rolling inbox window.
        // Anchor the ingested messages to that same window on every test run.
        var now = DateTimeOffset.UtcNow;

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

    [Fact]
    public async Task Slack_thread_reply_Im_happy_closes_root_channel_question_and_OpenQuestions_supersedes_stale_WorkBrief_on_Focus()
    {
        var now = DateTimeOffset.Parse("2026-12-15T17:00:00Z");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WORK_SLACK_TEAM_ID"] = "TTEST",
            ["WORK_SLACK_USER_ID"] = "UOWNER",
        }).Build();

        const string askTs = "1765400000.000100";   // ~5 days before `now` (> 72h ago!)
        const string replyTs = "1765400600.000200"; // owner replied "I'm happy" in thread 10 min later
        const string neighborTs = "1765400900.000300"; // unrelated channel post right after

        // 1. Verify SlackFollowUpMatcher & WorkBriefSources root-channel thread hydration recognize "I'm happy" on "15 Jan or pushed back?"
        Assert.True(SlackFollowUpMatcher.Decide(
            "<@UOWNER> Should the Unisson accounts be ready by 15 Jan or pushed back?",
            "I'm happy",
            adjacent: true,
            threaded: true));

        using (var briefHttp = new HttpClient(new FakeSlackThreadReplyHandler(askTs, replyTs, neighborTs)))
        {
            var briefSources = new WorkBriefSources(briefHttp, config);
            var evidence = await briefSources.SlackAsync("slack-token", now.AddDays(-7), [], default, hydrateChannelThreadsThrough: now);
            var unisson = Assert.Single(evidence, e => e.Link.Url.Contains("COPS"));
            Assert.Single(unisson.VerifiedSlackReplies);
            Assert.DoesNotContain(unisson.DirectStatements, s => !s.IsOwner);
            Assert.Contains("You: I'm happy", unisson.Excerpt);
        }

        // 2. Verify OpenQuestionSlackSource (7-day from:<@owner> + in:<#COPS> hydration without neighbor thread_ts bleeding)
        using (var oqHttp = new HttpClient(new FakeSlackThreadReplyHandler(askTs, replyTs, neighborTs)))
        {
            var slackSource = new OpenQuestionSlackSource(oqHttp, config);
            var tracked = new HashSet<string>(StringComparer.Ordinal) { $"th:COPS:{askTs}" };
            var read = await slackSource.ReadSinceAsync("slack-token", now.AddHours(-3), now, fullSweep: false, tracked, default);

            var threadConv = Assert.Single(read.Conversations, c => c.ThreadId == $"th:COPS:{askTs}");
            Assert.Contains(threadConv.Turns, t => !t.IsOwner && t.Text.Contains("Unisson"));
            Assert.Contains(threadConv.Turns, t => t.IsOwner && t.Text.Contains("I'm happy"));
            // Unrelated channel neighbor must NOT have inherited the reply's thread_ts!
            Assert.DoesNotContain(threadConv.Turns, t => t.Text.Contains("Unrelated channel question"));

            var existingOpen = new OpenQuestion
            {
                Id = 77,
                QuestionKey = $"slack:th:COPS:{askTs}:{askTs}",
                Provider = "slack",
                Scope = "work",
                Status = "open",
                ThreadId = $"th:COPS:{askTs}",
                MessageId = askTs,
                SenderName = "Georgia",
                Title = "Decide whether the Unisson accounts should be ready by 15 Jan or pushed back",
                AskedAt = DateTimeOffset.FromUnixTimeSeconds(1765400000),
            };
            var existingLookup = new Dictionary<string, List<OpenQuestion>>(StringComparer.Ordinal)
            {
                [$"slack|th:COPS:{askTs}"] = [existingOpen]
            };

            var classified = OpenQuestionClassifier.ClassifyHeuristic(read.Conversations, existingLookup);
            Assert.DoesNotContain(classified.Detected, d => d.ThreadId == $"th:COPS:{askTs}");
            var closed = Assert.Single(classified.Updates, u => u.QuestionKey == existingOpen.QuestionKey);
            Assert.Equal("answered", closed.NewStatus);
        }

        // 3. Verify Today/Focus (DayPlanReader) & /brief (WorkBriefOpenQuestionBridge) suppress the frozen 08:00 WorkBrief item!
        await using var db = CreateDb();
        db.Habits.Add(new Habit { Id = 1, Name = "Production/Mixing", TracksTime = true, Cadence = "daily", TargetPerPeriod = 1 });
        db.QuestionSyncCursors.Add(new QuestionSyncCursor
        {
            Provider = "slack",
            WatermarkUtc = now,
            LastCheckedAt = now,
        });
        db.OpenQuestions.Add(new OpenQuestion
        {
            QuestionKey = $"slack:th:COPS:{askTs}:{askTs}",
            Provider = "slack",
            Scope = "work",
            Status = "answered",
            ThreadId = $"th:COPS:{askTs}",
            MessageId = askTs,
            SenderName = "Georgia",
            Title = "Decide whether the Unisson accounts should be ready by 15 Jan or pushed back",
            Summary = "Direct timing decision answered in thread.",
            SourceUrl = "https://team.slack.com/archives/COPS/p1765400000000100",
            AskedAt = now.AddDays(-5),
            LastActivityAt = now.AddDays(-5),
            ResolvedAt = now.AddMinutes(-5),
        });
        await db.SaveChangesAsync();

        var staleBriefItem = new BriefItem(
            "wb_unisson",
            "Decide whether the Unisson accounts should be ready by 15 Jan or pushed back",
            "Direct timing decision still open; Georgia asked if 15 Jan should hold or move.",
            [new("Slack · Georgia", "https://team.slack.com/archives/COPS/p1765400000000100")])
        {
            DirectRequestKind = "reply",
            RequestedBy = "Georgia",
        };
        var day = new DateOnly(2026, 12, 15);
        var staleBrief = new WorkBriefResult(day, staleBriefItem, [], [], [])
        {
            Promises = [new("prom1", "wb_other", "Send Q1 forecast spreadsheet", "Finance", now.AddHours(-4), null)]
        };

        // /brief filter removes the answered Slack item from the saved WorkBrief snapshot
        var filteredBrief = await WorkBriefOpenQuestionBridge.FilterResolvedAsync(staleBrief, db, default);
        Assert.Null(filteredBrief!.First);
        Assert.Empty(filteredBrief.Owe);

        // Today/Focus planner suppresses Slack brief-* items even if passed raw staleBrief because OpenQuestions owns Slack!
        var workClock = new ClientClock(0) { UtcNow = new DateTime(2026, 12, 15, 14, 0, 0, DateTimeKind.Utc) };
        var planInputs = await PersonalDashboard.Api.DayPlanning.DayPlanReader.ReadAsync(
            db, new OfflineSidecarHttpFactory(), config, workClock, staleBrief, default);
        Assert.DoesNotContain(planInputs.Candidates, c => c.Id == "brief-wb_unisson");
        Assert.Contains(planInputs.Candidates, c => c.Id == "promise-prom1" && c.WorkPriorityTier >= 1);
    }

    private sealed class FakeSlackThreadReplyHandler(string askTs, string replyTs, string neighborTs) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var uri = req.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/auth.test"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { ok = true, user_id = "UOWNER", user = "michael", team_id = "TTEST" })
                };
            }
            if (uri.AbsolutePath.EndsWith("/users.info"))
            {
                var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
                var uid = q.TryGetValue("user", out var u) ? u.ToString() : "";
                var name = uid == "UGEORGIA" ? "Georgia" : uid == "UOTHER" ? "Liam" : "Michael";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { ok = true, user = new { id = uid, real_name = name, name } })
                };
            }
            if (uri.AbsolutePath.EndsWith("/assistant.search.context"))
            {
                var body = await req.Content!.ReadFromJsonAsync<JsonElement>(ct);
                var query = body.GetProperty("query").GetString() ?? "";
                var isDm = body.GetProperty("channel_types")[0].GetString() == "im";
                var messages = new List<object>();
                if (!isDm && query == "<@UOWNER>")
                {
                    messages.Add(new
                    {
                        team_id = "TTEST",
                        channel_id = "COPS",
                        author_user_id = "UGEORGIA",
                        author_name = "Georgia",
                        content = "<@UOWNER> Should the Unisson accounts be ready by 15 Jan or pushed back?",
                        message_ts = askTs,
                        thread_ts = "",
                        permalink = $"https://team.slack.com/archives/COPS/p{askTs.Replace(".", "")}",
                        is_author_bot = false,
                        context_messages = new { after = Array.Empty<object>() }
                    });
                }
                else if (!isDm && query.StartsWith("from:<@UOWNER> in:<#COPS>", StringComparison.Ordinal))
                {
                    messages.Add(new
                    {
                        team_id = "TTEST",
                        channel_id = "COPS",
                        author_user_id = "UOWNER",
                        author_name = "Michael",
                        content = "I'm happy",
                        message_ts = replyTs,
                        thread_ts = askTs,
                        permalink = $"https://team.slack.com/archives/COPS/p{replyTs.Replace(".", "")}?thread_ts={askTs}&cid=COPS",
                        is_author_bot = false
                    });
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { ok = true, results = new { messages } })
                };
            }
            if (uri.AbsolutePath.EndsWith("/search.messages"))
            {
                var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
                var query = q.TryGetValue("query", out var qv) ? qv.ToString() : "";
                var matches = new List<object>();

                // Simulate delta sweep (sinceUtc = 3h ago): initial 3h queries miss the 5-day-old ask,
                // while 7-day `from:<@UOWNER>` AND `in:<#COPS>` hydration return the thread ask + owner's "I'm happy" reply!
                if (query.Contains("in:<#COPS>", StringComparison.Ordinal) && !query.Contains("from:", StringComparison.Ordinal))
                {
                    matches.Add(new
                    {
                        ts = askTs,
                        user = "UGEORGIA",
                        username = "Georgia",
                        text = "<@UOWNER> Should the Unisson accounts be ready by 15 Jan or pushed back?",
                        permalink = $"https://team.slack.com/archives/COPS/p{askTs.Replace(".", "")}",
                        channel = new { id = "COPS", name = "ops", is_im = false, is_mpim = false }
                    });
                }
                if (query.Contains("from:<@UOWNER>", StringComparison.Ordinal))
                {
                    matches.Add(new
                    {
                        ts = replyTs,
                        user = "UOWNER",
                        username = "michael",
                        text = "I'm happy",
                        permalink = $"https://team.slack.com/archives/COPS/p{replyTs.Replace(".", "")}?thread_ts={askTs}&cid=COPS",
                        channel = new { id = "COPS", name = "ops", is_im = false, is_mpim = false },
                        next = new
                        {
                            ts = neighborTs,
                            user = "UOTHER",
                            username = "Liam",
                            text = "Unrelated channel question for someone else?"
                        }
                    });
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        ok = true,
                        messages = new
                        {
                            paging = new { pages = 1 },
                            matches
                        }
                    })
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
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

    private sealed class FakeTwoModelOpenAiHandler : HttpMessageHandler
    {
        public List<JsonElement> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Requests.Add(body);
            var schemaName = body.GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString();

            object structuredContent = schemaName == "open_questions_stage1_sweep"
                ? new
                {
                    candidateConvIds = new[] { "c1" }, // drops c2 kitchen banter!
                    existingUpdates = Array.Empty<object>()
                }
                : new
                {
                    acceptedQuestions = new[]
                    {
                        new
                        {
                            convId = "c1",
                            messageId = "1",
                            kind = "alert",
                            attentionType = "investigate",
                            importance = "high",
                            estimatedMinutes = 20,
                            title = "Investigate 502 spike on checkout API",
                            summary = "Maya flagged 502 errors spiking on checkout API in #stability",
                            whyMine = "Unowned 502 spike in #stability with no teammate reply yet",
                            quote = "502 errors spiking on checkout API",
                            ownerStatus = "open",
                            ownerAckNote = ""
                        }
                    }
                };

            var envelope = new
            {
                choices = new[]
                {
                    new
                    {
                        finish_reason = "stop",
                        message = new
                        {
                            role = "assistant",
                            content = JsonSerializer.Serialize(structuredContent)
                        }
                    }
                }
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(envelope) };
        }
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
