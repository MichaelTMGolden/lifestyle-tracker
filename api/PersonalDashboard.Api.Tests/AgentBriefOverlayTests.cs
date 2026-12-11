using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class AgentBriefOverlayTests
{
    private static readonly DateOnly Day = new(2026, 12, 12);
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly BriefSource Mail = new("Gmail · Request", "https://mail.google.com/mail/#all/abc");
    private static BriefItem Ask(string key, string title, string kind = "deliverable") =>
        new(key, title, "Requested in the message", [Mail]) { DirectRequestKind = kind };
    private static AgentLogEntry TaskRecord(string title, string? ticket, string status = "started", int daysAgo = 0) =>
        new(TaskId: Guid.NewGuid(), Title: title, Agent: "Codex", Status: status,
            Ticket: ticket, OccurredAt: Now.AddDays(-daysAgo));

    [Fact]
    public void Start_withholds_implementation_and_code_reviews_but_preserves_a_direct_reply_and_design_handoff()
    {
        var first = Ask("work", "Implement logging") with { TrackerReferences = ["BAE-12"] };
        var review = Ask("review", "Review PR on BAE-12", "reply") with { IsRequestedReview = true };
        var reply = Ask("mail", "Reply to the BAE-12 requester", "reply");
        var design = Ask("design", "Send the onboarding mockup for BAE-12");
        var twoTickets = Ask("multiple", "Investigate BAE-12 and BAE-14");
        var saved = new WorkBriefResult(Day, first, [review, reply, design, twoTickets], [], []);
        var claim = TaskRecord("Add structured logger", "BAE-12") with { Note = "Tests are next.", Actor = "Dashboard assistant" };
        var result = AgentBriefOverlay.Apply(saved, [claim], Day);
        Assert.Equal(reply, result.First);
        Assert.Equal([design], result.Owe);
        var log = Assert.Single(result.InProgress);
        Assert.Equal("Add structured logger", log.Title);
        Assert.Equal("BAE-12", log.AgentLog?.Ticket);
        Assert.Equal("Tests are next.", log.AgentLog?.Note);
        Assert.Equal("Dashboard assistant", log.AgentLog?.Actor);
        Assert.Empty(log.Sources);
        Assert.Same(first, saved.First);
        Assert.Empty(saved.InProgress);
    }

    [Fact]
    public void Finish_withholds_only_the_same_task_and_preserves_independent_tracker_state()
    {
        var first = Ask("work", "Start BAE-12: Add structured logger");
        var other = Ask("other", "Implement retry logic on BAE-12");
        var tracker = new BriefItem("pr", "Add structured logger", "open PR", [new("GitHub PR · team/app#5", "https://github.com/team/app/pull/5")]);
        var saved = new WorkBriefResult(Day, first, [other], [], []) { InProgress = [first, tracker] };
        var result = AgentBriefOverlay.Apply(saved, [TaskRecord("Add structured logger", "BAE-12", "finished")], Day);
        Assert.Equal(other, result.First);
        Assert.Equal(tracker, Assert.Single(result.InProgress));
        Assert.Equal("Add structured logger", Assert.Single(result.AgentFinished).Title);
    }

    [Fact]
    public void Ticketless_finishes_match_recent_exact_titles_without_hiding_future_occurrences()
    {
        var first = Ask("work", "Start drafting Q3 outline");
        var other = Ask("mail", "Update the Q3 outline with final numbers");
        var saved = new WorkBriefResult(Day, first, [other], [], []);
        var result = AgentBriefOverlay.Apply(saved, [TaskRecord("Drafting Q3 outline", null, "finished", 3)], Day);
        Assert.Equal(other, result.First);
        Assert.Single(result.AgentFinished);
        Assert.Empty(result.InProgress);
        var later = AgentBriefOverlay.Apply(saved, [TaskRecord("Drafting Q3 outline", null, "finished", 8)], Day);
        Assert.Equal(first, later.First);
        Assert.Empty(later.AgentFinished);
        var task = TaskRecord("Local planning", null);
        var justLog = AgentBriefOverlay.Apply(null, [task], Day);
        Assert.Equal(task.Title, Assert.Single(justLog.InProgress).Title);
        Assert.Null(justLog.RefreshedAt);
    }

    [Fact]
    public void Matching_tracker_retains_its_links_and_other_tickets_with_the_same_title_remain_actionable()
    {
        var link = new BriefSource("Jira · BAE-12 · In Progress", "https://example.atlassian.net/browse/BAE-12");
        var tracker = new BriefItem("jira", "Write test cases", "Jira places the issue in progress.", [link]);
        var other = Ask("other", "Write test cases") with { TrackerReferences = ["BAE-120"] };
        var saved = new WorkBriefResult(Day, other, [], [], []) { InProgress = [tracker] };
        var result = AgentBriefOverlay.Apply(saved, [TaskRecord("Write test cases", "BAE-12")], Day);
        Assert.Equal(other, result.First);
        var merged = Assert.Single(result.InProgress);
        Assert.Equal("Codex", merged.AgentLog?.Agent);
        Assert.Equal(link, Assert.Single(merged.Sources));
    }
}
