using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

/// <summary>
/// Shared Gmail reader for both Work Gmail (scope="work") and Personal Gmail (scope="personal").
/// Separates forwarded email chains from the sender's direct note, records explicit To: vs Cc:
/// recipient roles, and evaluates replies strictly within each exact threadId.
/// </summary>
internal sealed class OpenQuestionGmailSource(HttpClient client, IConfiguration config)
{
    private const string ApiBase = "https://gmail.googleapis.com/gmail/v1/users/me/";

    private static readonly Regex AutomatedSender = new(
        @"(?:^|[.+_-])(?:no-?reply|noreply|do-?not-?reply|mailer-daemon|postmaster|notifications?|automated|bounce|receipts?|billing)@",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex QuotedReplyTail = new(
        @"(\r?\nOn .{10,160} wrote:\r?\n|\r?\nFrom:\s+.+\r?\nSent:\s+.+\r?\nTo:\s+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ForwardedDivider = new(
        @"(\r?\n-{4,}\s*Forwarded message\s*-{4,}|\r?\nBegin forwarded message:\s*\r?\n|\r?\n-{3,}\s*Original Message\s*-{3,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ForwardSubjectPrefix = new(
        @"^\s*(?:fwd?|fw)\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FyiOnlyNote = new(
        @"^\s*(?:fyi\b|for info\b|for your information\b|forwarding\b|see below\b)[.!:,\s]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public sealed record ReadResult(
        List<CandidateConversation> Conversations,
        List<OwnerOutboundMessage> OwnerOutbound,
        DateTimeOffset MaxSeenUtc,
        int ThreadsExamined);

    public async Task<ReadResult> ReadSinceAsync(
        string accessToken,
        string providerKey,
        string scope,
        string accountEnvKey,
        DateTimeOffset sinceUtc,
        DateTimeOffset nowUtc,
        bool fullSweep,
        IReadOnlySet<string> trackedThreadIds,
        CancellationToken ct)
    {
        var configuredAccount = config[accountEnvKey]?.Trim();
        if (string.IsNullOrWhiteSpace(configuredAccount))
            throw new WorkConnectionException(503, $"{providerKey} account is not configured.");

        using var profileDoc = await GetGmailJsonAsync(accessToken, ApiBase + "profile?fields=emailAddress", ct);
        var actualEmail = Str(profileDoc.RootElement, "emailAddress");
        if (!string.Equals(actualEmail, configuredAccount, StringComparison.OrdinalIgnoreCase))
            throw new WorkConnectionException(409, $"Reconnect {providerKey} with {configuredAccount}.");

        int maxThreads = fullSweep ? (scope == "work" ? 50 : 35) : (scope == "work" ? 25 : 20);
        long afterUnix = Math.Max(0, sinceUtc.AddMinutes(-5).ToUnixTimeSeconds());
        var query = scope == "work"
            ? $"(in:inbox OR in:sent) -category:promotions -category:social after:{afterUnix}"
            : $"(in:inbox OR in:sent) -category:promotions -category:social -category:forums after:{afterUnix}";

        var threadIds = new List<string>();
        var seenThreads = new HashSet<string>(StringComparer.Ordinal);
        string? pageToken = null;

        while (threadIds.Count < maxThreads)
        {
            int batch = Math.Min(30, maxThreads - threadIds.Count);
            var qs = new Dictionary<string, string?>
            {
                ["q"] = query,
                ["maxResults"] = batch.ToString(CultureInfo.InvariantCulture),
                ["fields"] = "threads(id),nextPageToken"
            };
            if (!string.IsNullOrEmpty(pageToken)) qs["pageToken"] = pageToken;
            using var listDoc = await GetGmailJsonAsync(accessToken, QueryHelpers.AddQueryString(ApiBase + "threads", qs), ct);
            if (listDoc.RootElement.TryGetProperty("threads", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in arr.EnumerateArray())
                {
                    var id = Str(row, "id");
                    if (ValidHexId(id) && seenThreads.Add(id))
                        threadIds.Add(id);
                }
            }
            pageToken = Str(listDoc.RootElement, "nextPageToken");
            if (string.IsNullOrEmpty(pageToken)) break;
        }

        foreach (var openThread in trackedThreadIds.Take(12))
        {
            if (ValidHexId(openThread) && seenThreads.Add(openThread))
                threadIds.Add(openThread);
        }

        var maxSeen = sinceUtc;
        var conversations = new List<CandidateConversation>();
        var ownerOutbound = new List<OwnerOutboundMessage>();
        var outboundCutoff = nowUtc.AddHours(-72);

        foreach (var chunk in threadIds.Chunk(5))
        {
            var fetched = await Task.WhenAll(chunk.Select(id => ReadThreadSafeAsync(accessToken, configuredAccount, providerKey, scope, id, trackedThreadIds.Contains(id), outboundCutoff, ct)));
            foreach (var (conv, outboundTurns) in fetched)
            {
                if (outboundTurns is { Count: > 0 })
                    ownerOutbound.AddRange(outboundTurns);
                if (conv == null) continue;
                foreach (var turn in conv.Turns)
                    if (turn.SentAt > maxSeen && turn.SentAt <= nowUtc.AddMinutes(5))
                        maxSeen = turn.SentAt;
                conversations.Add(conv);
            }
        }

        return new ReadResult(conversations, ownerOutbound.OrderByDescending(o => o.SentAt).Take(30).ToList(), maxSeen, threadIds.Count);
    }

    private async Task<(CandidateConversation? Conversation, List<OwnerOutboundMessage> Outbound)> ReadThreadSafeAsync(
        string token,
        string ownerAccount,
        string providerKey,
        string scope,
        string threadId,
        bool isTracked,
        DateTimeOffset outboundCutoff,
        CancellationToken ct)
    {
        var outbound = new List<OwnerOutboundMessage>();
        try
        {
            var url = $"{ApiBase}threads/{threadId}?format=full";
            using var doc = await GetGmailJsonAsync(token, url, ct);
            if (!doc.RootElement.TryGetProperty("messages", out var msgsEl) || msgsEl.ValueKind != JsonValueKind.Array)
                return (null, outbound);

            var messages = msgsEl.EnumerateArray().ToArray();
            if (messages.Length == 0) return (null, outbound);

            var turns = new List<CandidateTurn>();
            string subject = "";
            bool anyDirectOrSmallGroup = false;
            var threadUrl = $"https://mail.google.com/mail/u/?authuser={Uri.EscapeDataString(ownerAccount)}#all/{threadId}";
            var ownerFirstName = ownerAccount.Split('@')[0].Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

            foreach (var msg in messages)
            {
                var msgId = Str(msg, "id");
                if (!long.TryParse(Str(msg, "internalDate"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var millis) || millis <= 0)
                    continue;
                var sentAt = DateTimeOffset.FromUnixTimeMilliseconds(millis);

                var labels = msg.TryGetProperty("labelIds", out var lbls) && lbls.ValueKind == JsonValueKind.Array
                    ? lbls.EnumerateArray().Select(l => l.GetString() ?? "").ToHashSet(StringComparer.Ordinal)
                    : [];
                if (labels.Overlaps(["SPAM", "TRASH", "DRAFT"])) continue;

                if (!msg.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                    continue;
                var headers = payload.TryGetProperty("headers", out var hdrs) && hdrs.ValueKind == JsonValueKind.Array
                    ? hdrs.EnumerateArray().ToLookup(h => Str(h, "name"), h => Str(h, "value").Trim(), StringComparer.OrdinalIgnoreCase)
                    : Enumerable.Empty<(string, string)>().ToLookup(x => x.Item1, x => x.Item2);

                var msgSubject = headers["Subject"].FirstOrDefault() ?? "";
                if (string.IsNullOrWhiteSpace(subject))
                    subject = string.IsNullOrWhiteSpace(msgSubject) ? "(No subject)" : msgSubject;

                var fromRaw = headers["From"].FirstOrDefault() ?? "";
                if (!TryParseFirstAddress(fromRaw, out var fromAddr, out var fromDisplay))
                    continue;

                bool isOwner = labels.Contains("SENT") ||
                               string.Equals(fromAddr, ownerAccount, StringComparison.OrdinalIgnoreCase);

                var toRecipients = ParseRecipientList(headers["To"], ownerAccount);
                var ccRecipients = ParseRecipientList(headers["Cc"], ownerAccount);
                bool ownerInTo = AddressesOwner(headers["To"], ownerAccount);
                bool ownerInCc = !ownerInTo && AddressesOwner(headers["Cc"], ownerAccount);

                if (!isOwner)
                {
                    bool hasListUnsub = headers["List-Unsubscribe"].Any(v => v.Length > 0);
                    var autoSubmitted = headers["Auto-Submitted"].FirstOrDefault() ?? "";
                    bool isAutoHeader = !string.IsNullOrEmpty(autoSubmitted) &&
                                        !string.Equals(autoSubmitted, "no", StringComparison.OrdinalIgnoreCase);
                    if ((hasListUnsub && AutomatedSender.IsMatch(fromAddr)) || isAutoHeader ||
                        fromAddr.EndsWith("@calendar.google.com", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (scope == "personal" && (hasListUnsub || AutomatedSender.IsMatch(fromAddr)))
                        continue;
                    if (scope == "work" && AutomatedSender.IsMatch(fromAddr) && !PriorityAlertSubject(subject))
                        continue;

                    int recipientCount = toRecipients.Count + ccRecipients.Count;
                    if (recipientCount <= 12 || ownerInTo)
                        anyDirectOrSmallGroup = true;
                }

                var rawBody = ExtractPlainBody(payload);
                if (string.IsNullOrWhiteSpace(rawBody))
                    rawBody = WebUtility.HtmlDecode(Str(msg, "snippet"));

                var (directBody, forwardedBody, isPureForward) = SplitForwardedAndReplyBody(rawBody, msgSubject);
                if (string.IsNullOrWhiteSpace(directBody) && string.IsNullOrWhiteSpace(forwardedBody))
                    continue;

                string recipientRole = isOwner
                    ? "OWNER_SENT_REPLY"
                    : ownerInTo && toRecipients.Count <= 1
                        ? "DIRECT_TO_YOU_ALONE"
                        : ownerInTo
                            ? $"GROUP_TO_INCLUDING_YOU (To: {string.Join(", ", toRecipients.Take(5))})"
                            : ownerInCc
                                ? $"CC_ONLY_NOT_IN_TO (To: {string.Join(", ", toRecipients.Take(5))})"
                                : $"NOT_IN_TO_OR_CC (To: {string.Join(", ", toRecipients.Take(5))})";

                bool mentionsOwnerByName = !string.IsNullOrWhiteSpace(ownerFirstName) && ownerFirstName.Length >= 3 &&
                    Regex.IsMatch(directBody, $@"\b{Regex.Escape(ownerFirstName)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

                bool directedToOtherOnly = !isOwner && !ownerInTo && !mentionsOwnerByName;

                var sb = new StringBuilder();
                if (turns.Count == 0 && !string.IsNullOrWhiteSpace(subject))
                    sb.AppendLine($"Subject: {subject}");

                if (!isOwner)
                {
                    sb.Append($"[EmailAddressing: Role={recipientRole}");
                    if (ccRecipients.Count > 0) sb.Append($" | Cc={string.Join(", ", ccRecipients.Take(4))}");
                    if (isPureForward) sb.Append(" | PURE_FORWARD_NO_DIRECT_ASK");
                    else if (!string.IsNullOrWhiteSpace(forwardedBody)) sb.Append(" | CONTAINS_FORWARDED_CHAIN");
                    sb.AppendLine("]");
                }

                if (!string.IsNullOrWhiteSpace(directBody))
                {
                    if (!string.IsNullOrWhiteSpace(forwardedBody) && !isOwner)
                        sb.AppendLine("Sender's direct message above forward:");
                    sb.AppendLine(directBody);
                }

                if (!string.IsNullOrWhiteSpace(forwardedBody))
                {
                    sb.AppendLine($"[FORWARDED MESSAGE BELOW — QUESTIONS INSIDE THIS FORWARD WERE NOT SENT TO YOU; ONLY ACT IF SENDER'S DIRECT MESSAGE ABOVE EXPLICITLY ASKS YOU TO ACT]:\n{Clip(forwardedBody, 500)}");
                }

                if (isOwner && sentAt >= outboundCutoff && !string.IsNullOrWhiteSpace(directBody))
                {
                    var recipientsLabel = toRecipients.Count > 0 ? string.Join(", ", toRecipients.Take(3)) : subject;
                    outbound.Add(new OwnerOutboundMessage(
                        providerKey,
                        $"Email to {recipientsLabel} (Subject: {Clip(subject, 70)})",
                        sentAt,
                        Clip(directBody, 450),
                        threadUrl));
                }

                turns.Add(new CandidateTurn(
                    msgId,
                    isOwner ? "You" : (string.IsNullOrWhiteSpace(fromDisplay) ? fromAddr : fromDisplay),
                    fromAddr,
                    isOwner,
                    sentAt,
                    Clip(sb.ToString().Trim(), 1600),
                    threadUrl,
                    RecipientRole: recipientRole,
                    IsPureForward: !isOwner && isPureForward,
                    DirectedToOtherOnly: directedToOtherOnly));
            }

            if (turns.Count == 0) return (null, outbound);
            var incoming = turns.Where(t => !t.IsOwner).ToList();
            if (incoming.Count == 0 && !isTracked) return (null, outbound);
            if (!anyDirectOrSmallGroup && !isTracked) return (null, outbound);
            if (!isTracked && incoming.All(t => t.IsPureForward || t.DirectedToOtherOnly))
                return (null, outbound);

            var selected = turns.Count <= 14
                ? turns
                : turns.Take(5).Concat(turns.Skip(turns.Count - 9)).DistinctBy(t => t.MessageId).ToList();

            bool isDirect = CountTotalParticipants(selected) <= 2 && incoming.Any(t => t.RecipientRole == "DIRECT_TO_YOU_ALONE");
            bool isPriority = scope == "work" && PriorityAlertSubject(subject);

            return (new CandidateConversation(
                providerKey,
                scope,
                threadId,
                Clip(subject, 110),
                isDirect,
                isPriority,
                threadUrl,
                selected), outbound);
        }
        catch (WorkConnectionException ex) when (ex.StatusCode == 404)
        {
            return (null, outbound);
        }
    }

    internal static (string DirectBody, string? ForwardedBody, bool IsPureForward) SplitForwardedAndReplyBody(string rawBody, string subject)
    {
        var text = StripQuotedTail(rawBody);
        bool subjectIsFwd = ForwardSubjectPrefix.IsMatch(subject);
        var fwdMatch = ForwardedDivider.Match(text);

        if (fwdMatch.Success)
        {
            var above = text[..fwdMatch.Index].Trim();
            var below = text[(fwdMatch.Index + fwdMatch.Length)..].Trim();
            bool pureFwd = string.IsNullOrWhiteSpace(above) || FyiOnlyNote.IsMatch(above);
            return (above, below.Length > 0 ? below : null, pureFwd);
        }

        if (subjectIsFwd)
        {
            // Some clients forward without dashed divider, starting directly with "From: ... Date: ... Subject: ..."
            var headerBlock = Regex.Match(text, @"(?:^|\n)From:\s+.+\n(?:Date|Sent):\s+.+\nSubject:\s+", RegexOptions.IgnoreCase);
            if (headerBlock.Success)
            {
                var above = text[..headerBlock.Index].Trim();
                var below = text[headerBlock.Index..].Trim();
                bool pureFwd = string.IsNullOrWhiteSpace(above) || FyiOnlyNote.IsMatch(above);
                return (above, below, pureFwd);
            }
        }

        return (text, null, false);
    }

    private static List<string> ParseRecipientList(IEnumerable<string> headerValues, string ownerAccount)
    {
        var list = new List<string>();
        foreach (var raw in headerValues.SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries)))
        {
            if (TryParseFirstAddress(raw, out var addr, out var display))
            {
                if (string.Equals(addr, ownerAccount, StringComparison.OrdinalIgnoreCase))
                    list.Add("YOU(Owner)");
                else
                    list.Add(string.IsNullOrWhiteSpace(display) ? addr : display);
            }
        }
        return list;
    }

    private static bool PriorityAlertSubject(string subject) =>
        Regex.IsMatch(subject, @"\b(?:alert|incident|outage|sev[12]|p[01]|production error|rollback)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static int CountTotalParticipants(List<CandidateTurn> turns) =>
        turns.Select(t => t.SenderId ?? t.SenderName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static bool AddressesOwner(IEnumerable<string> headers, string ownerAccount) =>
        headers.Any(h => h.Contains(ownerAccount, StringComparison.OrdinalIgnoreCase));

    private static bool TryParseFirstAddress(string raw, out string address, out string display)
    {
        address = "";
        display = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (MailAddress.TryCreate(raw.Trim(), out var parsed))
        {
            address = parsed.Address;
            display = parsed.DisplayName.Trim(' ', '"', '\'');
            return true;
        }
        var match = Regex.Match(raw, @"(?<name>[^<]*?)<(?<addr>[^>\s]+@[^>\s]+)>");
        if (match.Success)
        {
            address = match.Groups["addr"].Value.Trim();
            display = match.Groups["name"].Value.Trim(' ', '"', '\'');
            return true;
        }
        return false;
    }

    private static string ExtractPlainBody(JsonElement payload)
    {
        var mime = Str(payload, "mimeType");
        if (mime.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) &&
            payload.TryGetProperty("body", out var bodyObj) &&
            DecodeBase64Url(Str(bodyObj, "data")) is { Length: > 0 } plain)
        {
            return plain;
        }
        if (payload.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (Str(part, "mimeType").StartsWith("text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    var found = ExtractPlainBody(part);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }
            foreach (var part in parts.EnumerateArray())
            {
                var found = ExtractPlainBody(part);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        if (mime.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) &&
            payload.TryGetProperty("body", out var htmlBody) &&
            DecodeBase64Url(Str(htmlBody, "data")) is { Length: > 0 } html)
        {
            return StripHtml(html);
        }
        return "";
    }

    private static string? DecodeBase64Url(string data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            var padded = data.Replace('-', '+').Replace('_', '/');
            switch (padded.Length % 4)
            {
                case 2: padded += "=="; break;
                case 3: padded += "="; break;
            }
            return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        }
        catch { return null; }
    }

    private static string StripHtml(string html)
    {
        var noScripts = Regex.Replace(html, @"<(?:script|style)[^>]*>.*?</(?:script|style)>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var withBreaks = Regex.Replace(noScripts, @"<(?:br|p|div|li|tr)[^>]*>", "\n", RegexOptions.IgnoreCase);
        var plain = Regex.Replace(withBreaks, @"<[^>]+>", " ");
        return WebUtility.HtmlDecode(plain);
    }

    private static string StripQuotedTail(string body)
    {
        var text = body.Replace("\r\n", "\n");
        var match = QuotedReplyTail.Match(text);
        if (match.Success && match.Index > 20)
            text = text[..match.Index];
        var lines = text.Split('\n')
            .Where(l => !l.TrimStart().StartsWith('>'))
            .Select(l => l.TrimEnd());
        return Regex.Replace(string.Join("\n", lines).Trim(), @"\n{3,}", "\n\n");
    }

    private async Task<JsonDocument> GetGmailJsonAsync(string token, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await client.SendAsync(req, ct);
        if ((int)res.StatusCode == 429)
            throw new WorkConnectionException(429, "Gmail rate-limited this check.");
        if ((int)res.StatusCode is 401 or 403)
            throw new WorkConnectionException(409, "Reconnect Gmail in Settings → Connect.");
        if ((int)res.StatusCode == 404)
            throw new WorkConnectionException(404, "Thread not found.");
        if (!res.IsSuccessStatusCode)
            throw new WorkConnectionException(502, "Gmail could not be read.");
        return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private static bool ValidHexId(string id) =>
        id is { Length: > 0 and <= 64 } && id.All(char.IsAsciiHexDigit);

    private static string Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
