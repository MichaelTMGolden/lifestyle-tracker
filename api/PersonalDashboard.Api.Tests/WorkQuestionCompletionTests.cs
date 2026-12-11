using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class WorkQuestionCompletionTests
{
    private static AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static BriefItem Ask(string id, string url) => new(BriefEvidence.KeyFor("question", id),
        "Reply to Maya about the layout", "Maya asked you to decide.", [new("Message", url)]) {
        IsTrackedQuestion = true, DirectRequestKind = "decision", RequestedBy = "Maya"
    };

    private static async Task SaveBrief(AppDbContext db, WorkBriefResult brief)
    {
        var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null)));
        var snapshot = await db.AppSecrets.FindAsync(DailyBriefRefresh.StorageKey);
        if (snapshot == null) db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = value });
        else snapshot.Value = value;
        await db.SaveChangesAsync();
    }

    private static async Task<int?> Complete(string key, AppDbContext db) =>
        ((IStatusCodeHttpResult)await WorkQuestionCompletion.MarkDoneAsync(key, db, default)).StatusCode;

    private static async Task<int?> Tick(string key, AppDbContext db) =>
        ((IStatusCodeHttpResult)await WorkQuestionCompletion.MarkItemDoneAsync(key, db, default)).StatusCode;

    [Fact]
    public async Task Ticks_handle_owner_work_and_waiting_locally_and_leave_agent_progress_visible()
    {
        await using var db = Db();
        var lead = Ask("assignment", "https://example.atlassian.net/browse/TEST-7") with {
            Title = "Design the dashboard", RequestedBy = "Jira assignment", DirectRequestKind = "deliverable",
            TrackerReferences = ["TEST-7"], IsTrackedQuestion = false
        };
        var promise = Ask("promise", "https://mail.google.com/mail/u/0/#all/abcd") with {
            IsTrackedQuestion = false, RequestedBy = "You", DirectRequestKind = "deliverable"
        };
        var waiting = Ask("awaiting", "https://example.slack.com/archives/D1/p2") with {
            IsTrackedQuestion = false, RequestedBy = null, DirectRequestKind = null
        };
        var agent = waiting with { Key = BriefEvidence.KeyFor("Gmail", "underway") };
        var snapshot = new WorkBriefResult(WorkBriefGenerator.Today, lead, [promise], [waiting], []) { InProgress = [agent] };
        await SaveBrief(db, snapshot);
        Assert.Equal(404, await Tick(agent.Key, db));
        Assert.Equal(204, await Tick(lead.Key, db));
        Assert.Equal(204, await Tick(lead.Key, db));
        Assert.Equal(204, await Tick(promise.Key, db));
        Assert.Equal(204, await Tick(waiting.Key, db));
        var next = snapshot with { Day = snapshot.Day.AddDays(1) };
        var visible = await WorkQuestionCompletion.FilterAsync(next, db, default);
        Assert.Null(visible!.First);
        Assert.Empty(visible.Owe);
        Assert.Empty(visible.Waiting);
        Assert.Equal(agent, Assert.Single(visible.InProgress));
        await WorkQuestionCompletion.UndoAsync(lead.Key, db, default);
        await WorkQuestionCompletion.UndoAsync(lead.Key, db, default);
        Assert.Equal(lead, (await WorkQuestionCompletion.FilterAsync(next, db, default))!.First);
    }

    [Fact]
    public async Task Legacy_waiting_tick_survives_upgrade_and_only_covers_messages_in_the_original_snapshot()
    {
        await using var db = Db();
        var read = DateTimeOffset.UtcNow;
        var old = Ask("thread", "https://mail.google.com/mail/u/0/#all/abcd") with { IsTrackedQuestion = false };
        var brief = new WorkBriefResult(WorkBriefGenerator.Today, null, [], [old], []) { WorkRefreshedAt = read };
        await SaveBrief(db, brief);
        await Tick(old.Key, db);
        var same = old with { Key = BriefEvidence.KeyFor("waiting", "msg1"), WaitingMessage = new(old.Key, read.AddDays(-1)) };
        var followup = same with { Key = BriefEvidence.KeyFor("waiting", "msg2"), WaitingMessage = new(old.Key, read.AddMinutes(1)) };
        var visible = await WorkQuestionCompletion.FilterAsync(brief with { Waiting = [same, followup] }, db, default);
        Assert.Equal(followup, Assert.Single(visible!.Waiting));
    }

    [Fact]
    public async Task Repeated_completion_survives_stale_snapshots_without_muting_the_next_question_in_the_thread()
    {
        await using var db = Db();
        const string mail = "https://mail.google.com/mail/u/0/#all/abcd";
        var old = Ask("old-message", mail);
        var followup = Ask("new-message", mail);
        var snapshot = new WorkBriefResult(WorkBriefGenerator.Today, old, [], [], []);
        await SaveBrief(db, snapshot);

        Assert.Equal(204, await Complete(old.Key, db));
        await SaveBrief(db, snapshot with { First = followup });
        Assert.Equal(204, await Complete(old.Key, db));
        Assert.Equal([old.Key], await WorkQuestionCompletion.DoneAsync(db, default));
        await SaveBrief(db, snapshot with { Owe = [followup] });
        var visible = await WorkBriefEndpoints.ReadLatestAsync(db, new NoNetwork(), new ConfigurationBuilder().Build(), default);
        Assert.Equal(followup.Key, visible!.First!.Key);
        Assert.Empty(visible.Owe);
    }

    [Fact]
    public async Task Chat_search_finds_the_leading_question_in_you_owe_by_requester_and_shows_it_once_in_all()
    {
        await using var db = Db();
        var mail = Ask("chat", "https://mail.google.com/mail/u/0/#all/abcd") with { RequestedBy = "Taylor" };
        await SaveBrief(db, new WorkBriefResult(WorkBriefGenerator.Today, mail, [], [], []));
        async Task<int> Count(string section)
        {
            var args = JsonSerializer.SerializeToElement(new { section, query = "taylor", offset = 0 });
            var result = await ChatWorkItems.ReadAsync(db, new NoNetwork(), new ConfigurationBuilder().Build(), args, default);
            return JsonSerializer.SerializeToElement(result).GetProperty("totalMatches").GetInt32();
        }
        Assert.Equal(1, await Count("owe"));
        Assert.Equal(1, await Count("all"));
        await Complete(mail.Key, db);
        Assert.Equal(0, await Count("owe"));
        Assert.Equal(0, await Count("all"));
    }

    [Fact]
    public async Task Only_known_questions_can_be_marked_and_disconnecting_a_provider_removes_only_its_marks()
    {
        await using var db = Db();
        var mail = Ask("mail", "https://mail.google.com/mail/u/0/#all/abcd");
        var slack = Ask("slack", "https://work.slack.com/archives/D1/p2");
        var other = mail with { Key = BriefEvidence.KeyFor("work", "other"), IsTrackedQuestion = false };
        await SaveBrief(db, new WorkBriefResult(WorkBriefGenerator.Today, mail, [slack, other], [], []));
        Assert.Equal(400, await Complete("invalid", db));
        Assert.Equal(404, await Complete(other.Key, db));
        Assert.Equal(404, await Complete(BriefEvidence.KeyFor("work", "unknown"), db));
        Assert.Equal(204, await Complete(slack.Key, db));
        Assert.Equal(204, await Complete(mail.Key, db));
        await WorkQuestionCompletion.ClearAsync(db, "gmail", default);
        await db.SaveChangesAsync();
        Assert.Equal([slack.Key], await WorkQuestionCompletion.DoneAsync(db, default));
    }

    private sealed class NoNetwork : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new RejectRequests());
        private sealed class RejectRequests : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
                throw new InvalidOperationException("Reading completion state should not contact a provider.");
        }
    }
}
