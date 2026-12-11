using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class WorkQuestionInboxTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-11T08:00:00Z");
    private static readonly DateTimeOffset Asked = Now.AddDays(-82);
    private static readonly QuestionPointer Pointer = new("Gmail", "ab12", "fa01", Asked.ToUnixTimeMilliseconds());
    private static readonly BriefEvidence Evidence = BriefEvidence.Create("Gmail", "ab12:fa01", "Transient private message text",
        new("Gmail thread", "https://mail.google.com/mail/u/0/#all/ab12")) with {
            DirectStatements = [new("Alex", "Could you choose the design?", false, "question-1") { Pointer = Pointer }]
        };
    private static readonly BriefItem Question = new("question-1", "Choose a design", "Alex needs a decision.", [Evidence.Link]) {
        IsTrackedQuestion = true, AskedAt = Asked, RequestedBy = "Alex", DirectRequestKind = "decision"
    };
    private static WorkBriefResult Brief(DateTimeOffset now, BriefItem? first = null) =>
        new(DateOnly.FromDateTime(now.UtcDateTime), first, [], [], []);

    [Fact]
    public async Task Verified_question_survives_restart_rollover_missing_results_and_the_discovery_cutoff()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using (var db = new AppDbContext(options))
        {
            var inbox = await WorkQuestionInbox.LoadAsync(db, Now, default);
            var req = inbox.Request("Gmail");
            Assert.Equal(Now.AddDays(-90), req.Oldest);
            inbox.Received("Gmail", req, new([Evidence], [], "page-2", []));
            inbox.Observe([Evidence]);
            inbox.AcceptPages();
            Assert.Equal(Question, inbox.Apply(Brief(Now, Question)).First);
            await inbox.SaveAsync(db, default);
            await db.SaveChangesAsync();
            var row = Assert.Single(await db.AppSecrets.ToListAsync());
            Assert.DoesNotContain("Alex", row.Value);
            Assert.DoesNotContain("Transient private", PersonalDashboard.Api.Integrations.SecretCrypto.Decrypt(row.Value));
        }
        await using var reopened = new AppDbContext(options);
        var later = Now.AddDays(40);
        var saved = await WorkQuestionInbox.LoadAsync(reopened, later, default);
        var gmail = saved.Request("Gmail");
        Assert.Equal("page-2", gmail.Cursor);
        Assert.Equal(Pointer, Assert.Single(gmail.Open).Pointer);
        saved.Received("Gmail", gmail, new([], [], "page-3", ["Provider returned partial results."]));
        var stale = saved.Apply(Brief(later));
        Assert.Equal(Question.Key, stale.First?.Key);
        Assert.Contains("Provider returned partial results.", stale.Warnings);
        // A failed model pass leaves the discovery page available to retry.
        await saved.SaveAsync(reopened, default);
        await reopened.SaveChangesAsync();
        var retry = await WorkQuestionInbox.LoadAsync(reopened, later, default);
        Assert.Equal("page-2", retry.Request("Gmail").Cursor);
        retry.Received("Gmail", retry.Request("Gmail"), new([], [Question.Key], "page-3", []));
        retry.Observe([Evidence]);
        Assert.Null(retry.Apply(Brief(later, Question)).First);
        await retry.SaveAsync(reopened, default);
        await reopened.SaveChangesAsync();
        var tomorrow = await WorkQuestionInbox.LoadAsync(reopened, later.AddDays(1), default);
        Assert.Empty(tomorrow.Request("Gmail").Open);
        Assert.Null(tomorrow.Apply(Brief(later, Question)).First);
    }

    [Fact]
    public async Task Disconnect_clears_only_the_selected_provider_history()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var inbox = await WorkQuestionInbox.LoadAsync(db, Now, default);
        foreach (var provider in new[] { "Gmail", "Slack" })
            inbox.Received(provider, inbox.Request(provider), new([], [], "next", []));
        inbox.AcceptPages();
        await inbox.SaveAsync(db, default);
        await db.SaveChangesAsync();
        await WorkQuestionInbox.ClearAsync(db, "gmail", default);
        await db.SaveChangesAsync();
        var after = await WorkQuestionInbox.LoadAsync(db, Now, default);
        Assert.Null(after.Request("Gmail").Cursor);
        Assert.Equal("next", after.Request("Slack").Cursor);
    }
}
