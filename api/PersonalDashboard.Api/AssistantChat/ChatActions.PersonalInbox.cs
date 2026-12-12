using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.PersonalInbox;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

public sealed record InboxPanel(bool Connect, List<InboxRow> Rows);
public sealed record InboxRow(string Title, string Subtitle, string Url);

internal sealed record InboxRequest(string Kind, int Days)
{
    // Match the whole current instruction. A saved preference, a quoted email or an example
    // inside a discussion must never cause a mailbox lookup.
    public static InboxRequest? Parse(string message)
    {
        if (message.Length > 300) return null;
        var text = Regex.Replace(message.Trim().ToLowerInvariant().Replace('’', '\''), @"\s+", " ");
        text = Regex.Replace(text, @"^(?:(?:can|could|would|will) you )?(?:please )?", "");
        text = Regex.Replace(text, @"(?:,? please)?[.!?]*$", "");
        const string inbox = @"(?:my |the )?(?:personal )?(?:e-?mails?|gmail|mail|inbox|mailbox)(?: inbox| account)?";
        const string review = @"(?:show(?: me)?|list|check(?: for)?|find(?: me)?|review)";
        if (Regex.IsMatch(text, @"^(?:clean ?up|tidy(?: up)?|declutter|organize|organise) " + inbox + @"(?: for me)?$"))
            return new("cleanup", 30);

        var promotions = Regex.Match(text,
            @"^(?:archive|clean ?up|clear out|preview|review) (?:my |the |all )?(?:old )?(?:personal )?" +
            @"(?:promotions|promotional (?:e-?mails?|messages|mail)|promo (?:e-?mails?|messages))" +
            @"(?: (?:from|in) " + inbox + @")?(?: (?:older than|over) (?<days>[0-9]{1,5}) days?(?: old)?)?$");
        if (promotions.Success)
            return new("cleanup", promotions.Groups["days"].Success
                ? int.Parse(promotions.Groups["days"].Value, CultureInfo.InvariantCulture) : 30);

        if (Regex.IsMatch(text, "^" + review +
            @" (?:me )?(?:my |the |any )?(?:personal )?(?:email |gmail |mailing list )?(?:subscriptions|newsletters|mailing lists)" +
            @"(?: (?:i should|i could|to) unsubscribe(?: from)?)?(?: (?:in|from) " + inbox + @")?$") ||
            Regex.IsMatch(text, @"^what (?:newsletters|subscriptions|mailing lists) should i unsubscribe from$"))
            return new("subscriptions", 90);

        if (Regex.IsMatch(text, "^" + review +
            @" (?:any |my |the )?(?:unread )?important (?:unread )?(?:personal )?(?:e-?mails?|messages|mail)" +
            @"(?: (?:i've |i have |i |i may have |i might have )?missed)?(?: (?:in|from) " + inbox + @")?$") ||
            Regex.IsMatch(text, @"^(?:what important (?:personal )?emails (?:have i missed|did i miss)|(?:have i|did i) miss(?:ed)? any important (?:personal )?emails?)$"))
            return new("important", 30);
        return null;
    }
}

public sealed partial class ChatActions
{
    // Only the explicit personal inbox flow can create this action. It is not a model tool.
    const string PersonalArchive = "personal_gmail_archive";
    sealed record ArchivePlan(int Days, ArchiveTarget[] Targets);
    sealed record ArchiveReceipt(int[] Selected, string Message);

    internal async Task<ChatReply> ReviewPersonalInboxAsync(InboxRequest request, ClientClock clock, CancellationToken ct)
    {
        if (request.Days is < 1 or > 3650) return new("Choose an age between 1 and 3,650 days for promotions.");
        if (personalGmail == null) return ConnectPersonalGmail();
        InboxScan scan;
        try
        {
            scan = await personalGmail.ReviewAsync(request.Kind, request.Days, clock.UtcNow, ct);
        }
        catch (WorkConnectionException e)
        {
            return e.StatusCode == 409 ? ConnectPersonalGmail() : new(MailFailure(e.StatusCode));
        }

        string coverage = $"Checked {scan.Checked} matching {(scan.Checked == 1 ? "message" : "messages")}.";
        if (scan.Unavailable > 0) coverage += $" Couldn’t check {scan.Unavailable}.";
        if (scan.More) coverage += " This is a partial list.";
        var rows = new List<InboxRow>();
        foreach (var item in scan.Items)
        {
            var date = item.ReceivedAt.UtcDateTime.AddMinutes(-clock.OffsetMinutes).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            rows.Add(request.Kind == "subscriptions"
                ? new(item.Sender, $"{item.Count} messages · Latest {date}", item.Url)
                : new(item.Subject, $"{item.Sender} · {date}", item.Url));
        }

        var panel = new InboxPanel(false, rows);
        if (request.Kind == "important")
            return new((rows.Count == 0 ? "No matches in this check. " : "") +
                $"Unread personal emails marked important or starred in the last {request.Days} days. {coverage}", PersonalInbox: panel);
        if (request.Kind == "subscriptions")
            return new((rows.Count == 0 ? "No repeat senders found in this check. " : "") +
                $"Repeat senders in your personal Promotions inbox over the last {request.Days} days. Open a message in Gmail to review or unsubscribe. {coverage}", PersonalInbox: panel);

        var age = request.Days == 1 ? "1 day" : $"{request.Days} days";
        if (rows.Count == 0)
            return new($"I found no eligible read promotions older than {age} in this check. {coverage}", PersonalInbox: panel);

        var plan = new ArchivePlan(request.Days, scan.Items.Select(item => new ArchiveTarget(item.Id, item.Stamp)).ToArray());
        var proposal = new Proposal(Guid.NewGuid(), PersonalArchive, clock.Today, clock.UtcNow, Archive: plan);
        var preview = Preview(proposal, "Archive selected promotions",
            ["Archived messages are still in Gmail’s All Mail. You can move them back to the inbox."],
            "Archive selected");
        return new($"Personal Gmail · Read promotions older than {age}. {coverage} Untick any you want to keep in your inbox.",
            preview, PersonalInbox: panel);
    }

    static ChatReply ConnectPersonalGmail() => new(
        "Connect your personal Gmail to review older promotions, find recurring senders and check important unread mail. You choose which messages to archive.",
        PersonalInbox: new(true, []));

    static string MailFailure(int status) => status switch
    {
        409 => "Reconnect Personal Gmail in Settings → Connect, then ask for a new preview.",
        429 => "Gmail has paused requests. Try again in a few minutes.",
        _ => "I couldn’t reach your personal Gmail. Check its connection in Settings → Connect and try again."
    };

    async Task<IResult> ConfirmPersonalArchiveAsync(Proposal proposal, int[]? selected, ClientClock clock, CancellationToken ct)
    {
        if (proposal.Archive is not { } archive || selected == null || selected.Length == 0 ||
            selected.Length > archive.Targets.Length || selected.Distinct().Count() != selected.Length ||
            selected.Any(i => i < 0 || i >= archive.Targets.Length))
            throw new ChatException("Select the promotions you want to archive from this preview.", 400);

        // A replay of this preview returns the original counts, even if a message was subsequently
        // put back in the inbox. Each preview has a fresh random ID and its own transaction lock.
        var receiptKey = "personal-archive.v1." + proposal.Id.ToString("N");
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
        {
            var key = BitConverter.ToInt32(proposal.Id.ToByteArray());
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(71520924, {key})", ct);
        }
        var indices = selected.Order().ToArray();
        if (await db.AppSecrets.FindAsync([receiptKey], ct) is { } receipt)
        {
            var previous = JsonSerializer.Deserialize<ArchiveReceipt>(receipt.Value);
            if (previous == null || !previous.Selected.SequenceEqual(indices))
                throw new ChatException("That preview was already used. Ask for a new inbox review.", 409);
            return Results.Ok(new { previous.Message });
        }
        if (clock.Today != proposal.Day || clock.UtcNow - proposal.CreatedUtc > TimeSpan.FromMinutes(15))
            throw new ChatException("This inbox preview expired. Ask for a new one.", 409);
        if (personalGmail == null) throw new ChatException(MailFailure(409), 409);

        ArchiveResult result;
        try
        {
            var targets = indices.Select(i => archive.Targets[i]).ToArray();
            result = await personalGmail.ArchiveAsync(targets, archive.Days, clock.UtcNow, ct);
        }
        catch (WorkConnectionException e)
        {
            throw new ChatException(MailFailure(e.StatusCode), e.StatusCode);
        }
        string message = $"Archived {result.Archived} of {indices.Length} selected in personal Gmail.";
        if (result.Skipped > 0) message += $" Skipped {result.Skipped} that changed or no longer qualified.";
        if (result.Failed > 0) message += $" Gmail couldn’t confirm {result.Failed}. Check your inbox before trying again.";
        db.AppSecrets.Add(new AppSecret { Key = receiptKey, Value = JsonSerializer.Serialize(new ArchiveReceipt(indices, message)) });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return Results.Ok(new { message });
    }
}
