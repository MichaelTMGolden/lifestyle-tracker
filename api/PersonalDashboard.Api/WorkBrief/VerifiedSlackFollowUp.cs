using System.Globalization;
using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

// Keep the existing planning summary and native message locations. Source text stays in memory.
public sealed record VerifiedSlackFollowUp(string Question, string? RequestedBy, DateTimeOffset AskedAt,
    DateTimeOffset RepliedAt, string QuestionUrl, string ReplyUrl)
{
    internal static VerifiedSlackFollowUp? From(WorkQuestionInbox.Entry entry, QuestionPointer reply)
    {
        var ask = entry.Pointer;
        var room = ask.ConversationId.Split(':');
        var responseRoom = reply.ConversationId.Split(':');
        if (ask.Provider != "Slack" || reply.Provider != "Slack" || room.Length != 3 || responseRoom.Length != 3 ||
            room[0] != responseRoom[0] || room[1] != responseRoom[1] || !Regex.IsMatch(room[1], @"^[CDG][A-Z0-9]+$") ||
            reply.AskedAt <= ask.AskedAt || reply.AskedAt >= 253402300800m ||
            !decimal.TryParse(reply.MessageId, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var stamp) ||
            stamp != reply.AskedAt) return null;

        var questionUrl = entry.Item.Sources.FirstOrDefault()?.Url;
        if (!Uri.TryCreate(questionUrl, UriKind.Absolute, out var url) || url.Scheme != "https" || !url.IsDefaultPort ||
            url.UserInfo.Length != 0 || !url.IdnHost.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase) ||
            url.AbsolutePath != $"/archives/{room[1]}/p{SlackId(ask.AskedAt)}") return null;
        var replyUrl = $"{url.GetLeftPart(UriPartial.Authority)}/archives/{room[1]}/p{SlackId(stamp)}";
        return new(entry.Item.Title, entry.Item.RequestedBy, ask.AskedOn, reply.AskedOn, questionUrl, replyUrl);
    }

    private static string SlackId(decimal time) =>
        time.ToString("0.000000", CultureInfo.InvariantCulture).Replace(".", "");
}
