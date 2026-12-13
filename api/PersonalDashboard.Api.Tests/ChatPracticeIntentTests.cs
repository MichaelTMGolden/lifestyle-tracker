using PersonalDashboard.Api.AssistantChat;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatPracticeIntentTests
{
    [Theory]
    [InlineData("actually that was 30 minutes", 30)]
    [InlineData("Actually, it was only thirty minutes.", 30)]
    [InlineData("ACTUALLY, 30", 30)]
    [InlineData("Actually I did 15 mins", 15)]
    [InlineData("I meant twenty-five minutes", 25)]
    [InlineData("make that 30 instead", 30)]
    [InlineData("30 minutes instead", 30)]
    [InlineData("Can you please change that to 25m?", 25)]
    [InlineData("Correct my last log to  12 min, please.", 12)]
    [InlineData("It should have been 0 minutes", 0)]
    [InlineData("Make it 1441 minutes.", 1441)]
    public void Corrections_return_the_replacement_for_validation(string text, int minutes) =>
        Assert.Equal(minutes, ChatActions.ParsePracticeEdit(text)?.Minutes);

    [Theory]
    [InlineData("undo that")]
    [InlineData("Undo")]
    [InlineData("Actually, undo it!")]
    [InlineData("Please undo my last practice log.")]
    [InlineData("Could you undo the last thing I logged?")]
    [InlineData("Undo what I just logged, please")]
    public void Undo_is_distinct_from_a_zero_minute_correction(string text) =>
        Assert.Equal(new ChatActions.PracticeEdit(Minutes: null), ChatActions.ParsePracticeEdit(text));

    [Theory]
    [InlineData("What happens if I say undo that?")]
    [InlineData("undo that?")]
    [InlineData("undo that?!")]
    [InlineData("“undo that”")]
    [InlineData("don't undo that")]
    [InlineData("undo my last task")]
    [InlineData("undo that if possible")]
    [InlineData("undo that and add 10 to guitar")]
    [InlineData("undo that\nlog 10 minutes")]
    [InlineData("actually that was 30 minutes ago")]
    [InlineData("actually that was 30 minutes?")]
    [InlineData("Actually it was 30%")]
    [InlineData("Actually it was 30 minutes more")]
    [InlineData("Make that -20 min")]
    [InlineData("change that by 20 minutes")]
    [InlineData("Make that 20 minutes for writing")]
    [InlineData("30 minutes")]
    [InlineData("I did 30 minutes")]
    [InlineData("Add 30 to writing")]
    public void Other_requests_or_uncertain_intent_do_not_edit(string text) =>
        Assert.Null(ChatActions.ParsePracticeEdit(text));
}
