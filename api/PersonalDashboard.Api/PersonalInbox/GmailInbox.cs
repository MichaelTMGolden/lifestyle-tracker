using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.PersonalInbox;

public sealed record InboxEntry(string Id, string Subject, string Sender, DateTimeOffset ReceivedAt,
    string Url, string Stamp, int Count = 1);
public sealed record InboxScan(List<InboxEntry> Items, int Checked, bool More, int Unavailable);
public sealed record ArchiveTarget(string Id, string Stamp);
public sealed record ArchiveResult(int Archived, int Skipped, int Failed);

public sealed class GmailInbox(IHttpClientFactory clients, IWorkTokenSource tokens, IConfiguration config)
{
    private const string Base = "https://gmail.googleapis.com/gmail/v1/users/me/";
    private const string Metadata = "?format=metadata&fields=id,threadId,historyId,internalDate,labelIds,payload(headers)" +
        "&metadataHeaders=From&metadataHeaders=Subject&metadataHeaders=List-Unsubscribe&metadataHeaders=References&metadataHeaders=In-Reply-To";
    private const int PageSize = 30;
    public const int PreviewLimit = 15;

    private static readonly Regex Protected = new(
        @"\b(?:re|fw|fwd|receipts?|invoices?|orders?|purchases?|paid|payments?|refunds?|returns?|charges?|transactions?|billing|bills?|" +
        @"bank(?:ing)?|statement|credit|debit|card|balances?|accounts?|tax|payroll|payslip|insurance|policy|legal|contract|documents?|" +
        @"deliver(?:y|ed)|shipping|shipment|dispatch(?:ed)?|tracking|book(?:ing|ed)|reservation|flight|boarding|itinerary|tickets?|" +
        @"appointment|medical|health|doctor|pharmacy|prescription|results?|meeting|invitation|invite|deadline|due|action required|" +
        @"confirm(?:ed|ation)?|security|login|sign.in|alert|password|verify|verification|passcode|code|renewal|trial|cancell?ation)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record Mail(InboxEntry Entry, HashSet<string> Labels, bool MailingList, bool Reply);

    public async Task<InboxScan> ReviewAsync(string kind, int days, DateTimeOffset now, CancellationToken ct)
    {
        ValidateDays(days);
        var cutoff = now.AddDays(-days);
        var query = kind switch
        {
            "cleanup" => $"in:inbox category:promotions is:read -is:starred -is:important -has:attachment -category:purchases -category:reservations before:{cutoff.ToUnixTimeSeconds()}",
            "important" => $"in:inbox is:unread {{is:important is:starred}} after:{cutoff.ToUnixTimeSeconds()}",
            "subscriptions" => $"in:inbox category:promotions after:{cutoff.ToUnixTimeSeconds()}",
            _ => throw new WorkConnectionException(400, "Choose an inbox review.")
        };

        using var client = clients.CreateClient("WorkBriefHttp");
        var account = await AuthorizeAsync(client, ct);
        var path = $"messages?q={Uri.EscapeDataString(query)}&maxResults={PageSize}&fields=messages(id),nextPageToken";
        var seen = new HashSet<string>();
        var rows = new List<Mail>();
        var missing = 0;
        var next = "";
        for (var page = 0; page < 2; page++)
        {
            var list = await ReadAsync(client, page == 0 ? path : path + "&pageToken=" + Uri.EscapeDataString(next), ct);
            next = list.Str("nextPageToken");
            var ids = list.Array("messages").Select(row => row.Str("id")).Take(PageSize).Where(seen.Add);
            foreach (var group in ids.Chunk(4))
            {
                var results = await Task.WhenAll(group.Select(ReadOneAsync));
                foreach (var mail in results)
                {
                    if (mail == null) missing++;
                    else if (mail.Entry.ReceivedAt <= now && mail.Labels.Contains("INBOX") &&
                        !mail.Labels.Overlaps(["TRASH", "SPAM", "DRAFT", "SENT"])) rows.Add(mail);
                }
            }
            if (kind != "cleanup" || next.Length == 0 || rows.Any(mail => CanArchive(mail, cutoff))) break;
        }

        IEnumerable<InboxEntry> candidates = kind switch
        {
            "cleanup" => rows.Where(mail => CanArchive(mail, cutoff)).Select(mail => mail.Entry),
            "important" => rows.Where(mail => mail.Entry.ReceivedAt >= cutoff && mail.Labels.Contains("UNREAD") &&
                mail.Labels.Overlaps(["IMPORTANT", "STARRED"])).Select(mail => mail.Entry),
            _ => rows.Where(mail => mail.MailingList && mail.Entry.ReceivedAt >= cutoff && mail.Labels.Contains("CATEGORY_PROMOTIONS"))
                .GroupBy(mail => mail.Entry.Sender, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).OrderByDescending(group => group.Count())
                .Select(group => group.MaxBy(mail => mail.Entry.ReceivedAt)!.Entry with { Subject = "", Count = group.Count() })
        };
        var items = candidates.ToList();
        return new(items.Take(PreviewLimit).ToList(), seen.Count - missing,
            next.Length > 0 || items.Count > PreviewLimit, missing);

        async Task<Mail?> ReadOneAsync(string id)
        {
            if (!ValidId(id)) return null;
            try { return await ReadMailAsync(client, account, id, ct); }
            catch (WorkConnectionException ex) when (ex.StatusCode is 404 or 503) { return null; }
        }
    }

    public async Task<ArchiveResult> ArchiveAsync(IReadOnlyList<ArchiveTarget> targets, int days,
        DateTimeOffset now, CancellationToken ct)
    {
        ValidateDays(days);
        if (targets.Count is < 1 or > PreviewLimit || targets.Any(t => !ValidId(t.Id) || string.IsNullOrEmpty(t.Stamp)) ||
            targets.Select(t => t.Id).Distinct().Count() != targets.Count)
            throw new WorkConnectionException(400, "Choose messages from a current cleanup preview.");
        using var client = clients.CreateClient("WorkBriefHttp");
        var account = await AuthorizeAsync(client, ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        int archived = 0, skipped = 0, failed = 0;

        // Gmail writes are per message. Re-check just before each write. An interrupted or
        // repeated action cannot pick up new mail or archive a message the owner restored.
        foreach (var target in targets)
        {
            try
            {
                var mail = await ReadMailAsync(client, account, target.Id, limit.Token);
                if (mail == null || mail.Entry.Stamp != target.Stamp || !CanArchive(mail, now.AddDays(-days)))
                {
                    skipped++;
                    continue;
                }
                using var response = await client.PostAsJsonAsync(Base + $"messages/{target.Id}/modify?fields=id,labelIds",
                    new { removeLabelIds = new[] { "INBOX" } }, limit.Token);
                CheckStatus(response);
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(limit.Token);
                if (result.Str("id") == target.Id && result.TryGetProperty("labelIds", out var labels) &&
                    labels.ValueKind == JsonValueKind.Array && !labels.EnumerateArray().Any(label => label.GetString() == "INBOX"))
                    archived++;
                else failed++;
            }
            catch (WorkConnectionException ex) when (ex.StatusCode == 404) { skipped++; }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return new(archived, skipped, targets.Count - archived - skipped);
            }
            catch (WorkConnectionException ex) when (ex.StatusCode is 409 or 429)
            {
                if (archived + skipped + failed == 0) throw;
                return new(archived, skipped, targets.Count - archived - skipped);
            }
            catch (Exception ex) when (ex is WorkConnectionException || WorkBriefSources.IsReadFailure(ex, ct)) { failed++; }
        }
        return new(archived, skipped, failed);
    }

    private static bool ValidId(string id) => id is { Length: > 0 and <= 64 } && id.All(char.IsAsciiHexDigit);

    private static void ValidateDays(int days)
    {
        if (days is < 1 or > 3650) throw new WorkConnectionException(400, "Choose a period between 1 and 3,650 days.");
    }

    private static bool CanArchive(Mail mail, DateTimeOffset cutoff) =>
        mail.Entry.ReceivedAt < cutoff && mail.Labels.SetEquals(["INBOX", "CATEGORY_PROMOTIONS"]) &&
        mail.MailingList && !mail.Reply && mail.Entry.Stamp.Length > 0 &&
        !mail.Entry.Subject.Contains("=?") && !Protected.IsMatch(mail.Entry.Subject) && !Protected.IsMatch(mail.Entry.Sender);

    private async Task<string> AuthorizeAsync(HttpClient client, CancellationToken ct)
    {
        var account = config["PERSONAL_GOOGLE_ACCOUNT"]?.Trim();
        if (string.IsNullOrEmpty(account) || string.Equals(account, config["WORK_GMAIL_ACCOUNT"]?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new WorkConnectionException(503, "Configure a separate personal Google account in Settings → Connect.");
        var token = await tokens.GetAccessTokenAsync("personal-gmail", ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.Timeout = TimeSpan.FromSeconds(12);
        var profile = await ReadAsync(client, "profile?fields=emailAddress", ct);
        if (!string.Equals(profile.Str("emailAddress"), account, StringComparison.OrdinalIgnoreCase))
            throw Reconnect();
        return account;
    }

    private static async Task<Mail?> ReadMailAsync(HttpClient client, string account, string id, CancellationToken ct)
    {
        var message = await ReadAsync(client, $"messages/{id}" + Metadata, ct);
        var thread = message.Str("threadId");
        if (message.Str("id") != id || !ValidId(thread) || !long.TryParse(message.Str("internalDate"), out var millis) ||
            millis is < 1 or > 253402300799999 || !message.TryGetProperty("payload", out var payload)) return null;
        var headers = payload.Array("headers").ToLookup(h => h.Str("name"), h => h.Str("value").Trim(), StringComparer.OrdinalIgnoreCase);
        var from = headers["From"].ToArray();
        var subjects = headers["Subject"].ToArray();
        if (from.Length != 1 || !MailAddress.TryCreate(from[0], out var sender) ||
            subjects.Length != 1 || subjects[0].Length is 0 or > 500 || subjects[0].Any(char.IsControl)) return null;

        var labels = message.Array("labelIds").Select(label => label.ValueKind == JsonValueKind.String ? label.GetString()! : "")
            .ToHashSet(StringComparer.Ordinal);
        var history = message.Str("historyId");
        var stamp = history.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { account, id, history, thread, millis, from, subjects, labels = labels.Order(StringComparer.Ordinal) })));
        var url = $"https://mail.google.com/mail/u/?authuser={Uri.EscapeDataString(account)}#all/{thread}";
        var entry = new InboxEntry(id, subjects[0], sender.Address, DateTimeOffset.FromUnixTimeMilliseconds(millis), url, stamp);
        return new(entry, labels, headers["List-Unsubscribe"].Any(value => value.Length > 0),
            headers.Contains("In-Reply-To") || headers.Contains("References"));
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync(Base + path, ct);
            CheckStatus(response);
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        catch (Exception ex) when (WorkBriefSources.IsReadFailure(ex, ct))
        {
            throw new WorkConnectionException(503, "Personal Gmail could not be checked. Try again shortly.");
        }
    }

    private static void CheckStatus(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Reconnect(),
            HttpStatusCode.NotFound => new WorkConnectionException(404, "This message is no longer available."),
            HttpStatusCode.TooManyRequests => new WorkConnectionException(429, "Personal Gmail is busy. Try again shortly."),
            _ => new WorkConnectionException(503, "Personal Gmail could not be checked. Try again shortly.")
        };
    }

    private static WorkConnectionException Reconnect() =>
        new(409, "Reconnect Personal Gmail in Settings → Connect.");
}
