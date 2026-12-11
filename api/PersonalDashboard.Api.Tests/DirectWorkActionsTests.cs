using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class DirectWorkActionsTests
{
    [Theory]
    [InlineData("Check the open queue", "Would you review my PR?", true)]
    [InlineData("Investigate the production Cloud Run error alerts", "Please investigate the alerts.", true)]
    [InlineData("Review the PR", "Take a look", true)]
    [InlineData("Take a look", "Can you review https://github.com/acme/app/pull/42?", true)]
    [InlineData("Check the change", "Please review my code changes", true)]
    [InlineData("Choose the layout for the PR review screen", "Which layout should we use for the PR review screen?", false)]
    [InlineData("Reply about alert wording", "Can you check the alert wording on the mockup?", false)]
    [InlineData("Review the proposed design", "Could you review the attached design?", false)]
    public void Separates_automated_work_from_a_distinct_human_question(string title, string quotedAsk, bool excluded) =>
        Assert.Equal(excluded, DirectWorkActions.IsExcludedTask(title, quotedAsk));

    [Theory]
    [InlineData("The agent is working on the draft now.", false)]
    [InlineData("I sent the designs this morning.", false)]
    [InlineData("Update on the release: the agents are finishing the migration.", false)]
    [InlineData("Heads up, draft is ready to preview.", false)]
    [InlineData("No need to reply, we've finished this.", false)]
    [InlineData("Let me know if you have any questions.", false)]
    [InlineData("Can you send the mockup before Friday?", true)]
    [InlineData("Which layout do you prefer?", true)]
    [InlineData("Please confirm the launch date by tomorrow.", true)]
    [InlineData("We need your input on the layout.", true)]
    public void Incoming_status_and_courtesy_cannot_establish_an_obligation(string sentence, bool expected) =>
        Assert.Equal(expected, DirectWorkActions.IsIncomingRequest(sentence));

    [Theory]
    [InlineData("reply", "Implement BAE-123", false)]
    [InlineData("decision", "Fix the production integration", false)]
    [InlineData("reply", "Reply to Maya with the approved date", true)]
    [InlineData("decision", "Choose the navigation layout", true)]
    [InlineData("decision", "Give Maya feedback on the proposed design", true)]
    [InlineData("decision", "Which layout should we ship?", true)]
    [InlineData("reply", "Check whether the Aviato tech discussion needs a follow-up", false)]
    [InlineData("deliverable", "Send Maya the supplier schedule", true)]
    public void Distinct_human_obligation_depends_on_the_actual_task_as_well_as_its_kind(string kind, string title, bool expected)
    {
        var item = new BriefItem("work", title, "", []) { DirectRequestKind = kind };
        Assert.Equal(expected, DirectWorkActions.IsIndependent(item));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Cached_legacy_rows_require_source_proof_and_preserve_ongoing_awareness(int dayOffset)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var mail = new BriefSource("Gmail · Request", "https://mail.google.com/mail/u/0/#all/abc");
        var old = new BriefItem("old", "Check whether a follow-up is needed", "Previously suggested", [mail]);
        var direct = new BriefItem("decision", "Decide on the menu labels", "Requested in Slack",
            [new("Slack DM", "https://work.slack.com/archives/D1/p2")]) { DirectRequestKind = "decision" };
        var alert = new BriefItem("alert", "Investigate the production alerts", "Notification", [mail])
            { DirectRequestKind = "deliverable" };
        var review = new BriefItem("review", "Review PR", "Review requested", [mail]) { IsRequestedReview = true };
        var tracker = new BriefItem("active", "Implement sign in", "Underway",
            [new("GitHub PR", "https://github.com/acme/app/pull/7")]);
        var snapshot = new WorkBriefResult(WorkBriefGenerator.Today.AddDays(dayOffset), old, [review, alert, direct], [], [])
            { InProgress = [tracker] };
        db.AppSecrets.Add(new() { Key = DailyBriefRefresh.StorageKey, Value = SecretCrypto.Encrypt(
            JsonSerializer.Serialize(new DailyBriefRefresh.Snapshot(snapshot, null))) });
        await db.SaveChangesAsync();

        var result = await WorkBriefEndpoints.ReadLatestAsync(db, new NoNetwork(), new ConfigurationBuilder().Build(), default);
        Assert.Equal(direct.Key, result!.First?.Key);
        Assert.Empty(result.Owe);
        Assert.Equal(tracker.Title, Assert.Single(result.InProgress).Title);
    }

    private sealed class NoNetwork : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected network read");
    }

    [Fact]
    public void Only_an_explicit_assigned_design_deliverable_is_eligible_from_Jira_alone()
    {
        var link = new BriefSource("Jira · BAE-123 · To Do", "https://example.atlassian.net/browse/BAE-123");
        var design = new BriefItem("design", "Draft onboarding wireframes", "Assigned to you", [link])
            { RequestedBy = "Jira assignment", DirectRequestKind = "deliverable", TrackerReferences = ["BAE-123"] };
        var open = new WorkBriefResult(WorkBriefGenerator.Today, design, [
            design with { Key = "maintenance", Title = "Implement token cache" },
            design with { Key = "other", RequestedBy = null },
            design with { Key = "different-ticket", TrackerReferences = ["BAE-321"] }
        ], [], []);
        var result = DirectWorkActions.Filter(open);
        Assert.Equal(design, result.First);
        Assert.Empty(result.Owe);
        Assert.False(DirectWorkActions.IsIndependent(design));
    }

    [Theory]
    [InlineData("Design system navigation is broken", false)]
    [InlineData("Update checkout code to implement the approved design", false)]
    [InlineData("Deploy and merge the new checkout design", false)]
    [InlineData("Design the onboarding flow", true)]
    [InlineData("Create checkout wireframes", true)]
    public void Design_assignments_require_making_an_artifact(string title, bool expected) =>
        Assert.Equal(expected, DirectWorkActions.IsDesignDeliverable(title));
}
