using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed partial class WorkBriefSources
{
    private const int GmailQuestionPageSize = 8;
    private const int GmailQuestionEvidenceLimit = 8;
    private sealed record GmailQuestionRemainder(string[] Threads, string? NextPage, decimal AskedAt, string Key);
    private sealed record GmailQuestionWindow(long Start, long End, string? Page, bool Complete, GmailQuestionRemainder? Remainder = null);

    [GeneratedRegex(@"(?:^|[.!?]\s+)(?:never\s?mind(?: (?:my|that|the) (?:request|question))?|(?:please )?(?:disregard|ignore|withdraw) (?:my|that|the)(?: (?:earlier|last|previous|original))? (?:request|question)|(?:all sorted|I(?:['’]ve| have) (?:found the answer|figured it out|sorted it)|I (?:found the answer|figured it out|sorted it)|no longer need (?:this|that|your (?:help|input|answer))))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GmailWithdrawal();

    internal async Task<QuestionHistoryRead> GmailQuestionsAsync(string token, QuestionHistoryRequest request, CancellationToken ct)
    {
        var old = DecodeGmailWindow(request.Cursor);
        var now = request.Now.ToUnixTimeSeconds();
        var oldest = request.Oldest.ToUnixTimeSeconds();
        // Start on day eight so the first refresh actually examines older mail. Once this initial
        // range is consumed, also sweep the intervening recent traffic, including archived messages.
        var initialEnd = request.Now.AddDays(-7).ToUnixTimeSeconds();
        var window = old switch {
            null => new GmailQuestionWindow(oldest, initialEnd > oldest ? initialEnd : now, null, false),
            { Complete: true } => new GmailQuestionWindow(Math.Max(old.End, oldest), now, null, false),
            _ => old
        };
        var evidence = new List<BriefEvidence>();
        var answered = new List<string>();
        var warnings = new List<string>();
        var next = request.Cursor;
        var discoveryIds = new HashSet<string>(StringComparer.Ordinal);
        string? nextPage = null;
        bool listed = false;
        if (window.Remainder is { } remainder)
        {
            discoveryIds.UnionWith(remainder.Threads);
            nextPage = remainder.NextPage;
            listed = true;
        }
        else if (window.Start < window.End)
        {
            try
            {
                (string[] ids, string? page) batch;
                try { batch = await GmailQuestionIdsAsync(token, window, ct); }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest && window.Page != null)
                {
                    // Google can expire page tokens. Replay the frozen range; message identity makes replay safe.
                    window = window with { Page = null };
                    batch = await GmailQuestionIdsAsync(token, window, ct);
                }
                discoveryIds.UnionWith(batch.ids);
                nextPage = batch.page;
                listed = true;
            }
            catch (Exception ex) when (IsReadFailure(ex, ct))
            {
                warnings.Add("The older Gmail question search could not be checked.");
            }
        }

        var watched = request.Open.Where(w => w.Pointer.Provider == "Gmail" && ValidGmailThreadId(w.Pointer.ConversationId))
            .ToLookup(w => w.Pointer.ConversationId, StringComparer.Ordinal);
        var account = config["WORK_GMAIL_ACCOUNT"]!;
        bool discoveryFailed = false, watchFailed = false;
        var scanned = 0;
        foreach (var group in discoveryIds.Concat(watched.Select(g => g.Key)).Distinct().Chunk(4))
        {
            var reads = await Task.WhenAll(group.Select(async id => {
                bool discover = discoveryIds.Contains(id);
                var open = watched[id].ToArray();
                var found = new List<BriefEvidence>();
                var replies = new List<string>();
                try
                {
                    using var thread = await FetchMailThreadAsync(token, id, metadataOnly: !discover, ct);
                    if (thread == null) return (found, replies, pageFailed: false, threadMissing: open.Length > 0, scanned: false);
                    ReadGmailQuestions(account, id, ThreadMessages(thread), discover ? window : null, open, found, replies);
                    return (found, replies, pageFailed: false, threadMissing: false, scanned: discover);
                }
                catch (Exception ex) when (IsReadFailure(ex, ct))
                {
                    return (found: new List<BriefEvidence>(), replies: new List<string>(), pageFailed: discover, threadMissing: open.Length > 0, scanned: false);
                }
            }));
            foreach (var read in reads)
            {
                evidence.AddRange(read.found);
                answered.AddRange(read.replies);
                discoveryFailed |= read.pageFailed;
                watchFailed |= read.threadMissing;
                if (read.scanned) scanned++;
            }
        }
        if (watchFailed) warnings.Add("Some saved Gmail questions could not be rechecked and remain open.");
        if (discoveryFailed) warnings.Add("Some older Gmail threads could not be checked. This search page will be retried.");
        // A single busy thread can contain more asks than the model should see on one refresh.
        // Remember the actual IDs on this page and resume after the last offered message. A reply
        // arriving between refreshes can remove a candidate without moving past the next one.
        var after = window.Remainder;
        var remaining = evidence.Select(e => (Item: e, Time: e.DirectStatements[0].Pointer!.AskedAt))
            .Where(s => after == null || s.Time < after.AskedAt ||
                s.Time == after.AskedAt && string.CompareOrdinal(s.Item.Key, after.Key) > 0)
            .OrderByDescending(s => s.Time).ThenBy(s => s.Item.Key, StringComparer.Ordinal).ToList();
        var offered = remaining.Take(GmailQuestionEvidenceLimit).ToList();
        if (listed && !discoveryFailed)
        {
            window = remaining.Count > offered.Count
                ? window with { Remainder = new([.. discoveryIds], nextPage, offered[^1].Time, offered[^1].Item.Key) }
                : window with { Page = nextPage, Complete = nextPage == null, Remainder = null };
            next = JsonSerializer.Serialize(window);
        }
        else if (window.Start < window.End) next = JsonSerializer.Serialize(window);
        return new(offered.Select(s => s.Item).ToList(), answered, next, warnings) { Scanned = listed ? scanned : null };
    }

    private async Task<(string[] Ids, string? Page)> GmailQuestionIdsAsync(string token, GmailQuestionWindow window, CancellationToken ct)
    {
        var query = $"after:{window.Start - 1} before:{window.End} {{to:me cc:me}} -in:trash -in:spam -in:drafts " +
            "-category:promotions -category:social -from:notifications@github.com -from:noreply";
        var url = QueryHelpers.AddQueryString(Gmail, new Dictionary<string, string?> {
            ["q"] = query, ["maxResults"] = GmailQuestionPageSize.ToString(), ["fields"] = "nextPageToken,threads(id)", ["pageToken"] = window.Page
        });
        using var req = Authorized(HttpMethod.Get, url, token);
        using var result = await FetchAsync(req, ct);
        var ids = result.RootElement.Array("threads").Select(t => t.Str("id")).Where(ValidGmailThreadId)
            .Distinct().Take(GmailQuestionPageSize).ToArray();
        var page = result.RootElement.Str("nextPageToken");
        return (ids, page.Length == 0 ? null : page);
    }

    private static GmailQuestionWindow? DecodeGmailWindow(string? cursor)
    {
        if (cursor == null) return null;
        try { return JsonSerializer.Deserialize<GmailQuestionWindow>(cursor); }
        catch (JsonException) { return null; }
    }

    private static bool ValidGmailThreadId(string id) => id.Length is > 0 and <= 64 && id.All(char.IsAsciiHexDigit);

    private static void ReadGmailQuestions(string account, string id, JsonElement[] messages, GmailQuestionWindow? window,
        QuestionWatch[] open, List<BriefEvidence> evidence, List<string> answered)
    {
        var watches = open.ToLookup(w => w.Pointer.MessageId);
        var sentTo = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var repliedTo = new Dictionary<string, long>(StringComparer.Ordinal);
        var withdrawn = new HashSet<string>(StringComparer.Ordinal);
        var withdrewPrevious = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var laterText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Scan newest first so one pass can check every asker in a multiparty conversation. An owner
        // email to somebody else (including a forward), draft or automated response cannot answer the ask.
        foreach (var message in messages.Reverse())
        {
            var time = ParseLong(message.Str("internalDate"));
            if (time <= 0) continue;
            string Header(string name) => MailHeader(message, name);
            if (AutomatedMail(Header)) continue;
            if (message.Array("labelIds").Any(l => l.GetString() == "SENT"))
            {
                foreach (var header in new[] { "To", "Cc", "Bcc" })
                    foreach (var recipient in Addresses(Header(header)))
                        sentTo.TryAdd(recipient.Address, time);
                foreach (var rfcId in Header("In-Reply-To").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    if (rfcId.StartsWith('<') && rfcId.EndsWith('>')) repliedTo.TryAdd(rfcId, time);
                continue;
            }
            var from = Addresses(Header("From")).FirstOrDefault();
            if (from == null || from.Address.Equals(account, StringComparison.OrdinalIgnoreCase)) continue;
            var messageId = message.Str("id");
            if (sentTo.GetValueOrDefault(from.Address) > time || repliedTo.GetValueOrDefault(Header("Message-ID").Trim()) > time)
            {
                answered.AddRange(watches[messageId].Where(w => w.Pointer.AskedAt == time).Select(w => w.Key));
                continue;
            }
            if (window == null || time < window.Start * 1000) continue;
            var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var turn = MailTurn(account, id, message, hints, out var subject);
            if (turn.Pointer == null || turn.Text.Length == 0) continue;
            var later = laterText.GetValueOrDefault(from.Address);
            laterText[from.Address] = Clip(turn.Text, 240);
            bool canceled = withdrawn.Contains(Header("Message-ID").Trim());
            bool isAsk = DirectWorkActions.IsIncomingRequest(turn.Text);
            if (isAsk) canceled |= withdrewPrevious.Remove(from.Address);
            if (GmailWithdrawal().IsMatch(turn.Text))
            {
                var referenced = Header("In-Reply-To").Trim();
                if (referenced.StartsWith('<') && referenced.EndsWith('>')) withdrawn.Add(referenced);
                else withdrewPrevious.Add(from.Address);
            }
            if (canceled || !isAsk || time >= window.End * 1000) continue;
            // Only an eligible ask and its nearest later context from the same person are offered.
            var statements = EligibleStatements([turn]);
            var excerpt = $"{subject}\n{turn.Actor}: {turn.Text}";
            if (later != null) excerpt += $"\nLater from {turn.Actor}: {later}";
            evidence.Add(BriefEvidence.Create("Gmail", $"{id}:{messageId}", excerpt, MailLink(account, id, subject))
                with { DirectStatements = statements, Conversation = ConversationFacts([turn], true), TrackerHints = string.Join('\n', hints) });
        }
    }
}
