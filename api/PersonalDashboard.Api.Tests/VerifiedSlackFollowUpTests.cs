using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class VerifiedSlackFollowUpTests
{
    private static readonly QuestionPointer Ask = new("Slack", "TTEST:CROOM:", "1799010000.1", 1799010000.1m);
    private static readonly QuestionPointer Answer = new("Slack", "TTEST:CROOM:", "1799210000.2", 1799210000.2m);
    private const string QuestionUrl = "https://example.slack.com/archives/CROOM/p1799010000100000";
    private static readonly BriefItem Question = new("ask", "Choose comments or a call", "Ana asked how you want to contribute.",
        [new("Slack message", QuestionUrl)]) { RequestedBy = "Ana", IsTrackedQuestion = true };
    private static WorkBriefResult Brief(DateTimeOffset now) => new(DateOnly.FromDateTime(now.UtcDateTime), null, [], [], []);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verified_reply_survives_reload_and_expires_on_refresh(bool seenInRecentContext)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = Answer.AskedOn.AddHours(1);
        var inbox = await WorkQuestionInbox.LoadAsync(db, now, default);
        var evidence = BriefEvidence.Create("Slack", QuestionUrl, "Transient private content", Question.Sources[0]) with {
            DirectStatements = [new("Ana", "A transient question", false, Question.Key) { Pointer = Ask }]
        };
        inbox.Observe([evidence]);
        inbox.Apply(Brief(now) with { First = Question });
        var proof = new Dictionary<string, QuestionPointer> { [Question.Key] = Answer };
        if (seenInRecentContext) inbox.Observe([evidence with { VerifiedSlackReplies = proof }]);
        else inbox.Received("Slack", inbox.Request("Slack"), new([], [Question.Key], null, []) { ReplyPointers = proof });
        await inbox.SaveAsync(db, default);
        await db.SaveChangesAsync();
        var refreshed = (await WorkQuestionInbox.LoadAsync(db, now.AddDays(1), default)).Apply(Brief(now) with { First = Question });
        Assert.Null(refreshed.First);
        var result = Assert.Single(refreshed.VerifiedSlackFollowUps);
        Assert.Equal(Question.Title, result.Question);
        Assert.Equal(QuestionUrl, result.QuestionUrl);
        Assert.Equal("https://example.slack.com/archives/CROOM/p1799210000200000", result.ReplyUrl);
        Assert.Equal(Answer.AskedOn, result.RepliedAt);
        var afterExpiry = await WorkQuestionInbox.LoadAsync(db, now.AddDays(92), default);
        Assert.Empty(afterExpiry.Apply(Brief(now.AddDays(92))).VerifiedSlackFollowUps);
    }

    [Fact]
    public async Task Legacy_duplicate_reply_is_rechecked_then_reserved_only_for_its_verified_question()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var now = Answer.AskedOn.AddHours(1);
        var entry = new WorkQuestionInbox.Entry(Question, Ask, Ask.AskedOn);
        var correct = VerifiedSlackFollowUp.From(entry, Answer)!;
        var other = correct with { Question = "Send a draft to Pat", RequestedBy = "Pat",
            QuestionUrl = QuestionUrl.Replace("1799010000100000", "1799009999123456") + "?thread_ts=1799009998.000001&cid=CROOM",
            AskedAt = DateTimeOffset.FromUnixTimeMilliseconds(1799009999123) };
        var legacy = new WorkQuestionInbox.ProviderState {
            Answered = new() { [Question.Key] = now, ["draft"] = now },
            Replies = new() { [Question.Key] = correct, ["draft"] = other }
        };
        db.AppSecrets.Add(new AppSecret { Key = "daily-brief.questions.v1.slack", Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(legacy)) });
        await db.SaveChangesAsync();
        var inbox = await WorkQuestionInbox.LoadAsync(db, now, default);
        var restored = inbox.Request("Slack", "TTEST");
        Assert.Equal(2, restored.Open.Count);
        Assert.Empty(restored.ReservedReplies);
        Assert.Equal("TTEST:CROOM:1799009998.000001", restored.Open.Single(w => w.Key == "draft").Pointer.ConversationId);
        Assert.Empty(inbox.Apply(Brief(now)).VerifiedSlackFollowUps);
        inbox.Received("Slack", restored, new([], [Question.Key], null, []) { ReplyPointers = new() { [Question.Key] = Answer } });
        var recheck = inbox.Request("Slack", "TTEST");
        Assert.Equal(Question.Key, Assert.Single(recheck.ReservedReplies).Value);
        // A later search cannot re-use the matched message to retire the older request.
        inbox.Received("Slack", recheck, new([], ["draft"], null, []) { ReplyPointers = new() { ["draft"] = Answer } });
        var saved = inbox.Apply(Brief(now));
        Assert.Equal("draft", saved.First?.Key);
        Assert.Equal(correct.QuestionUrl, Assert.Single(saved.VerifiedSlackFollowUps).QuestionUrl);
    }

    [Fact]
    public void Mismatched_source_coordinates_cannot_supply_a_reply_link()
    {
        var entry = new WorkQuestionInbox.Entry(Question, Ask, Ask.AskedOn);
        Assert.Null(VerifiedSlackFollowUp.From(entry, Answer with { ConversationId = "TTEST:COTHER:" }));
        Assert.Null(VerifiedSlackFollowUp.From(entry, Answer with { ConversationId = "TOTHER:CROOM:" }));
        Assert.Null(VerifiedSlackFollowUp.From(entry, Answer with { MessageId = "1843210123.0" }));
        Assert.Null(VerifiedSlackFollowUp.From(entry, Ask));
        Assert.Null(VerifiedSlackFollowUp.From(entry with { Item = Question with {
            Sources = [new("Slack message", QuestionUrl.Replace("example.slack.com", "example.net"))] } }, Answer));
    }

    [Theory]
    [InlineData("Do you want to send comments versus joining?", "Yes will add my comments directly.", true, true)]
    [InlineData("Do you want to send comments versus joining?", "Yes", true, false)]
    [InlineData("What was the release date?", "I will check the release date.", true, false)]
    [InlineData("When can you send the draft?", "Tomorrow.", true, true)]
    [InlineData("Can you share your comments?", "Yes, I will add comments about an unrelated proposal.", true, false)]
    [InlineData("Can you share your comments?", "Yes", false, false)]
    public void Only_attributable_answers_take_the_shortcut(string ask, string answer, bool adjacent, bool expected) =>
        Assert.Equal(expected, SlackFollowUpMatcher.Decide(ask, answer, adjacent, false));
}
