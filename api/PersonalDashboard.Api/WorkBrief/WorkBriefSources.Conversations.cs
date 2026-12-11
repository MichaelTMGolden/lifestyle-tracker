using System.Net.Mail;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed record BriefConversation(string Audience, string LatestAuthor, bool OwnerReplied, bool LatestAfterOwner,
    bool AutomatedOnly, bool Partial)
{
    [JsonIgnore] public string? WaitingMessageKey { get; init; }
    [JsonIgnore] public decimal WaitingMessageTime { get; init; }
}
internal sealed record BriefDirectStatement(string Actor, string Text, bool IsOwner, [property: JsonIgnore] string Key)
{
    [JsonIgnore] public QuestionPointer? Pointer { get; init; }
}

internal sealed partial class WorkBriefSources
{
    private sealed record MessageTurn(decimal Time, string Actor, string Text, bool IsOwner, bool Automated, string Audience, bool Directed, string Key)
    {
        public QuestionPointer? Pointer { get; init; }
        public QuestionPointer? SlackReplyPointer { get; init; }
    }

    private static BriefConversation ConversationFacts(List<MessageTurn> turns, bool partial)
    {
        var last = turns[^1];
        var ownerAt = turns.FindLastIndex(t => t.IsOwner && !t.Automated);
        var lastIncoming = turns.LastOrDefault(t => !t.IsOwner && !t.Automated);
        var waiting = turns.LastOrDefault(t => !t.IsOwner && !t.Automated && DirectRequestEvidence.IsCommitment(t.Text))
            ?? lastIncoming;
        return new(lastIncoming?.Audience ?? last.Audience,
            last.Automated ? "automated" : last.IsOwner ? "owner" : last.Actor.Length > 0 ? "other" : "unknown",
            ownerAt > 0 && turns.Take(ownerAt).Any(t => !t.IsOwner && !t.Automated),
            !last.IsOwner && !last.Automated && ownerAt >= 0, turns.All(t => t.Automated), partial) {
            WaitingMessageKey = waiting?.Key, WaitingMessageTime = waiting?.Time ?? 0
        };
    }

    private static IReadOnlyList<BriefDirectStatement> EligibleStatements(List<MessageTurn> turns)
    {
        var human = turns.Where(t => !t.Automated && t.Actor.Length > 0 && t.Text.Length > 0).ToArray();
        var ownerAt = Array.FindLastIndex(human, t => t.IsOwner);
        // The last outbound turn can still contain an unfulfilled promise. Incoming requests before a
        // later owner response cannot, on their own, establish that a reply is outstanding.
        var outbound = human.Take(ownerAt + 1).Reverse().TakeWhile(t => t.IsOwner).Take(2).Reverse();
        return outbound.Concat(human.Skip(ownerAt + 1).Where(t => t.Directed).TakeLast(3))
            .Select(t => new BriefDirectStatement(t.Actor, Clip(t.Text, 1000), t.IsOwner, t.Key) { Pointer = t.Pointer }).ToArray();
    }

    private static MailAddress[] Addresses(string value)
    {
        var list = new MailAddressCollection();
        if (string.IsNullOrWhiteSpace(value)) return [];
        try { list.Add(value); return list.ToArray(); }
        catch (FormatException) { return []; }
    }

    private static string SenderName(string header)
    {
        var sender = Addresses(header).FirstOrDefault();
        return Clip(sender == null ? header : sender.DisplayName.Length > 0 ? sender.DisplayName : sender.Address, 130);
    }

    private static bool AutomatedMail(Func<string, string> header)
    {
        var auto = header("Auto-Submitted").Split(';')[0].Trim();
        if (auto.Length > 0 && !auto.Equals("no", StringComparison.OrdinalIgnoreCase)) return true;
        if (header("X-GitHub-Reason").Length > 0 || header("X-Jira-FingerPrint").Length > 0 ||
            header("Precedence").Trim().Equals("bulk", StringComparison.OrdinalIgnoreCase)) return true;
        var sender = Addresses(header("From")).FirstOrDefault();
        return sender != null && Regex.IsMatch(sender.User,
            @"(?:^|[+._-])(?:no[._-]?reply|do[._-]?not[._-]?reply|notifications?|alerting|alerts|mailer-daemon|postmaster)(?:[+._-].*)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string MailAudience(Func<string, string> header, string account, bool owner)
    {
        var to = Addresses(header("To"));
        var cc = Addresses(header("Cc"));
        bool IsOwner(MailAddress a) => a.Address.Equals(account, StringComparison.OrdinalIgnoreCase);
        if (owner) return to.Length == 1 && cc.Length == 0 ? "direct" : to.Length > 0 ? "group" : "unknown";
        if (to.Any(IsOwner)) return to.Length == 1 ? "direct" : "group";
        if (cc.Any(IsOwner)) return "copied";
        return to.Length > 0 ? "group" : "unknown";
    }

    private static bool AddressesOwnerByName(string text, string account)
    {
        var name = account.Split('@')[0].Split('.', '-', '_')[0];
        return name.Length >= 3 && name.All(char.IsLetter) &&
            Regex.IsMatch(text, @"^(?:(?:hi|hey|dear|hello)\s+)?" + Regex.Escape(name) + @"\s*[,:\u2014-]",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
