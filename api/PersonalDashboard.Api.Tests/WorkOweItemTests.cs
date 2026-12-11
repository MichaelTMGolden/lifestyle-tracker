using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class WorkOweItemTests
{
    private static AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static readonly DateTimeOffset Checked = DateTimeOffset.UtcNow.AddMinutes(-20);
    private static BriefItem Ask(string id, string url = "https://mail.google.com/mail/u/0/#all/abcd") =>
        new(BriefEvidence.KeyFor("question", id), "Reply to Maya about Thursday",
            "Maya asked whether you can attend the review.", [new("Original question", url)]) {
            IsTrackedQuestion = true, DirectRequestKind = "reply", RequestedBy = "Maya", AskedAt = Checked.AddDays(-4)
        };
    private static WorkBriefResult Brief(BriefItem? first, params BriefItem[] other) =>
        new(WorkBriefGenerator.Today, first, [.. other], [], []) { WorkRefreshedAt = Checked };
    private static async Task SaveBrief(AppDbContext db, WorkBriefResult brief)
    {
        var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(brief, null)));
        var row = await db.AppSecrets.FindAsync(DailyBriefRefresh.StorageKey);
        if (row == null) db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync();
    }

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;
    private static WorkPromise Promise(IResult result) => Assert.IsType<WorkPromise>(((IValueHttpResult)result).Value);

    [Fact]
    public async Task Selection_and_completions_are_bound_to_the_actual_item_with_separate_promise_lifetimes()
    {
        await using var db = Db();
        var first = Ask("first"); var other = Ask("other");
        await SaveBrief(db, Brief(first, other) with { Warnings = ["The next refresh will retry this batch."] });
        var selected = await WorkOweItems.ReadAsync(first.Key, db, default);
        Assert.Equal("open", selected!.Status);
        Assert.Equal("Maya", selected.RequestedBy);
        Assert.Equal(Checked, selected.BriefCheckedAt);
        Assert.Equal(first.Sources, selected.Sources);
        Assert.NotNull(selected.CheckNote);
        Assert.Equal(204, Status(await WorkOweItems.HandleAsync(first.Key, db, default)));
        Assert.Equal(other.Key, (await WorkQuestionCompletion.FilterAsync(Brief(first, other), db, default))!.First!.Key);
        // The global refresh has since replaced the brief. The selected question still supports
        // tracking two independent things the owner said they would do.
        await SaveBrief(db, Brief(other));
        Assert.Equal("handled", (await WorkOweItems.ReadAsync(first.Key, db, default))!.Status);
        var request = new TrackWorkPromise("Send the comments", Guid.NewGuid());
        var promise = Promise(await WorkOweItems.TrackAsync(first.Key, request, db, default));
        var second = Promise(await WorkOweItems.TrackAsync(first.Key, new("Share the minutes"), db, default));
        Assert.Equal(2, (await WorkOweItems.OpenPromisesAsync(db, default)).Count);
        Assert.Equal(promise, Promise(await WorkOweItems.TrackAsync(first.Key, request, db, default)));
        Assert.Equal(promise, Promise(await WorkOweItems.TrackAsync(first.Key, new("send  the comments"), db, default)));
        Assert.Equal(409, Status(await WorkOweItems.TrackAsync(other.Key, request, db, default)));
        Assert.Equal(409, Status(await WorkOweItems.TrackAsync(first.Key, request with { Title = "Different action" }, db, default)));
        Assert.Equal(204, Status(await WorkOweItems.CompletePromiseAsync(promise.Id, db, default)));
        Assert.Equal(204, Status(await WorkOweItems.CompletePromiseAsync(promise.Id, db, default)));
        Assert.NotNull(Promise(await WorkOweItems.TrackAsync(first.Key, request, db, default)).CompletedAt);
        Assert.Equal(second, Assert.Single(await WorkOweItems.OpenPromisesAsync(db, default)));
        var renewed = Promise(await WorkOweItems.TrackAsync(first.Key, request with { RequestId = Guid.NewGuid() }, db, default));
        Assert.NotEqual(promise.Id, renewed.Id);
        Assert.NotNull(Promise(await WorkOweItems.TrackAsync(first.Key, request, db, default)).CompletedAt);
        Assert.Equal("handled", (await WorkOweItems.ReadAsync(first.Key, db, default))!.Status);
        Assert.Empty(await db.TodoItems.ToListAsync());
        Assert.DoesNotContain(await db.AppSecrets.Select(r => r.Value).ToListAsync(), v => v.Contains("comments", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_promise_can_be_completed_while_its_original_is_still_open_and_undo_restores_the_original()
    {
        await using var db = Db();
        var ask = Ask("open");
        await SaveBrief(db, Brief(ask));
        var promise = Promise(await WorkOweItems.TrackAsync(ask.Key, new("Send highlights"), db, default));
        await WorkOweItems.CompletePromiseAsync(promise.Id, db, default);
        Assert.Equal("open", (await WorkOweItems.ReadAsync(ask.Key, db, default))!.Status);
        await WorkOweItems.HandleAsync(ask.Key, db, default);
        await WorkQuestionCompletion.UndoAsync(ask.Key, db, default);
        Assert.Equal("open", (await WorkOweItems.ReadAsync(ask.Key, db, default))!.Status);
        Assert.Empty(await WorkOweItems.OpenPromisesAsync(db, default));
        await SaveBrief(db, Brief(null));
        Assert.Equal("off_brief", (await WorkOweItems.ReadAsync(ask.Key, db, default))!.Status);
    }

    [Fact]
    public async Task Verified_Slack_answer_keeps_the_reply_link_and_can_receive_a_separate_promise_after_refresh()
    {
        await using var db = Db();
        const string question = "https://work.slack.com/archives/C123/p1764583200000001";
        const string reply = "https://work.slack.com/archives/C123/p1764584100000002";
        var ask = Ask("slack-answered", question);
        var verified = new VerifiedSlackFollowUp(ask.Title, ask.RequestedBy, Checked.AddDays(-4), Checked.AddDays(-2), question, reply);
        var provider = new WorkQuestionInbox.ProviderState { Replies = new() { [ask.Key] = verified } };
        db.AppSecrets.Add(new() { Key = "daily-brief.questions.v1.slack", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(provider)) });
        await SaveBrief(db, Brief(null) with { VerifiedSlackFollowUps = [verified] });
        var detail = await WorkOweItems.ReadAsync(ask.Key, db, default);
        Assert.Equal("answered", detail!.Status);
        Assert.Equal(new WorkOweReply(verified.RepliedAt, reply), detail.Reply);
        Assert.Equal(question, Assert.Single(detail.Sources).Url);
        var promise = Promise(await WorkOweItems.TrackAsync(ask.Key, new("Deliver the agenda"), db, default));
        Assert.Equal(promise, Assert.Single(await WorkOweItems.OpenPromisesAsync(db, default)));
        Assert.Equal("answered", (await WorkOweItems.ReadAsync(ask.Key, db, default))!.Status);
        Assert.False(await WorkQuestionCompletion.IsDoneAsync(ask.Key, db, default));
    }

    [Fact]
    public async Task Tracker_status_and_regular_brief_ticks_are_respected_from_item_chat()
    {
        await using var db = Db();
        var assignment = Ask("jira", "https://team.atlassian.net/browse/TEST-42") with {
            Title = "Design the dashboard", RequestedBy = "Jira assignment", DirectRequestKind = "deliverable",
            TrackerReferences = ["TEST-42"], IsTrackedQuestion = false
        };
        var question = Ask("other");
        await SaveBrief(db, Brief(question, assignment));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["WORK_JIRA_SITE"] = "team.atlassian.net", ["WORK_JIRA_PROJECTS"] = "TEST",
            ["WORK_JIRA_CLOUD_ID"] = Guid.NewGuid().ToString(), ["WORK_JIRA_EMAIL"] = "owner@example.test", ["WORK_JIRA_TOKEN"] = "test"
        }).Build();
        var clients = new JiraInProgress();
        Assert.Null(await WorkOweItems.ReadAsync(assignment.Key, db, default, clients, config));
        Assert.Equal(404, Status(await WorkOweItems.HandleAsync(assignment.Key, db, default, clients, config)));
        Assert.Equal(404, Status(await WorkOweItems.TrackAsync(assignment.Key, new("Send plans"), db, default, clients, config)));
        Assert.Equal(204, Status(await WorkQuestionCompletion.MarkItemDoneAsync(question.Key, db, default)));
        await SaveBrief(db, Brief(null));
        Assert.Equal("handled", (await WorkOweItems.ReadAsync(question.Key, db, default, clients, config))!.Status);
        Assert.Equal(200, Status(await WorkOweItems.TrackAsync(question.Key, new("Send plans"), db, default, clients, config)));
    }

    private sealed class JiraInProgress : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Contains("/issue/TEST-42", req.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                Content = new StringContent("""{"key":"TEST-42","fields":{"summary":"Design the dashboard","status":{"name":"In Progress","statusCategory":{"key":"indeterminate"}}}}""")
            });
        }
    }

    [Fact]
    public async Task Stale_and_waiting_items_cannot_be_handled_as_open_asks_and_disconnect_purges_only_that_source()
    {
        await using var db = Db();
        var gmail = Ask("gmail"); var slack = Ask("slack", "https://work.slack.com/archives/D1/p2");
        var waiting = Ask("waiting");
        await SaveBrief(db, Brief(gmail, slack) with { Waiting = [waiting] });
        Assert.Null(await WorkOweItems.ReadAsync(waiting.Key, db, default));
        Assert.Equal(404, Status(await WorkOweItems.HandleAsync(waiting.Key, db, default)));
        Assert.Equal(404, Status(await WorkOweItems.TrackAsync(waiting.Key, new("Send it"), db, default)));
        Assert.Equal(400, Status(await WorkOweItems.TrackAsync(gmail.Key, new(""), db, default)));
        var request = new TrackWorkPromise("Follow up with design", Guid.NewGuid());
        await WorkOweItems.TrackAsync(gmail.Key, request, db, default);
        var keep = Promise(await WorkOweItems.TrackAsync(slack.Key, new("Send notes"), db, default));
        await SaveBrief(db, Brief(null));
        Assert.Equal(404, Status(await WorkOweItems.HandleAsync(gmail.Key, db, default)));
        await WorkQuestionInbox.ClearAsync(db, "gmail", default);
        await db.SaveChangesAsync();
        Assert.Null(await WorkOweItems.ReadAsync(gmail.Key, db, default));
        Assert.Equal(keep, Assert.Single(await WorkOweItems.OpenPromisesAsync(db, default)));
        Assert.DoesNotContain(await db.AppSecrets.Select(s => s.Key).ToListAsync(), s => s.EndsWith(request.RequestId!.Value.ToString("N")));
        await WorkOweItems.PruneAsync(DateTimeOffset.UtcNow.AddDays(100), db, default);
        await db.SaveChangesAsync();
        Assert.Equal(keep, Assert.Single(await WorkOweItems.OpenPromisesAsync(db, default)));
    }
}
