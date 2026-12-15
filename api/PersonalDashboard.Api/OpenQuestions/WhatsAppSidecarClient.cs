using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.OpenQuestions;

public sealed record WhatsAppSidecarStatus(
    bool Configured,
    bool Reachable,
    bool Connected,
    bool LoggedIn,
    string? Account,
    string? PushName,
    string PairingState,
    string? QrDataUrl,
    string? PairCode,
    long BufferedCount,
    DateTimeOffset? LastMessageAt,
    string? LastError);

/// <summary>
/// Client for the local/in-container whatsmeow Go sidecar (default http://127.0.0.1:8002)
/// plus Postgres buffer reader for messages arriving from either the sidecar or /api/ingest/whatsapp.
/// </summary>
public sealed class WhatsAppSidecarClient(IHttpClientFactory clients, IConfiguration config)
{
    private string BaseUrl => (config["WHATSAPP_SIDECAR_URL"]?.Trim() is { Length: > 0 } u ? u : "http://127.0.0.1:8002").TrimEnd('/');
    private string? SidecarToken => config["SIDECAR_TOKEN"]?.Trim();

    public async Task<WhatsAppSidecarStatus> GetStatusAsync(AppDbContext db, CancellationToken ct)
    {
        var dbBuffered = await db.WhatsAppBufferedMessages.CountAsync(ct);
        var dbLast = await db.WhatsAppBufferedMessages.MaxAsync(m => (DateTimeOffset?)m.SentAt, ct);
        try
        {
            using var res = await SendAsync(HttpMethod.Get, "/status", null, TimeSpan.FromSeconds(5), ct);
            if (!res.IsSuccessStatusCode)
                return OfflineStatus(dbBuffered, dbLast, $"Sidecar returned HTTP {(int)res.StatusCode}.");
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return ParseStatus(doc.RootElement, dbBuffered, dbLast);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return OfflineStatus(dbBuffered, dbLast, ex is TaskCanceledException ? "WhatsApp sidecar timed out." : null);
        }
    }

    public async Task<WhatsAppSidecarStatus> StartQrPairingAsync(AppDbContext db, CancellationToken ct)
    {
        var dbBuffered = await db.WhatsAppBufferedMessages.CountAsync(ct);
        var dbLast = await db.WhatsAppBufferedMessages.MaxAsync(m => (DateTimeOffset?)m.SentAt, ct);
        using var res = await SendAsync(HttpMethod.Post, "/pair/start", null, TimeSpan.FromSeconds(12), ct);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = Str(doc.RootElement, "error");
            return OfflineStatus(dbBuffered, dbLast, err.Length > 0 ? err : "Could not start WhatsApp QR pairing.");
        }
        return ParseStatus(doc.RootElement, dbBuffered, dbLast);
    }

    public async Task<WhatsAppSidecarStatus> PairByPhoneAsync(string phone, AppDbContext db, CancellationToken ct)
    {
        var dbBuffered = await db.WhatsAppBufferedMessages.CountAsync(ct);
        var dbLast = await db.WhatsAppBufferedMessages.MaxAsync(m => (DateTimeOffset?)m.SentAt, ct);
        using var res = await SendAsync(HttpMethod.Post, "/pair/phone", new { phone }, TimeSpan.FromSeconds(12), ct);
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = Str(doc.RootElement, "error");
            return OfflineStatus(dbBuffered, dbLast, err.Length > 0 ? err : "Could not generate WhatsApp pairing code.");
        }
        return ParseStatus(doc.RootElement, dbBuffered, dbLast);
    }

    public async Task<WhatsAppSidecarStatus> DisconnectAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            using var res = await SendAsync(HttpMethod.Post, "/disconnect", null, TimeSpan.FromSeconds(10), ct);
        }
        catch { /* still clear local buffered messages if sidecar is offline */ }

        if (db.Database.IsRelational())
            await db.WhatsAppBufferedMessages.ExecuteDeleteAsync(ct);
        else
        {
            db.WhatsAppBufferedMessages.RemoveRange(await db.WhatsAppBufferedMessages.ToListAsync(ct));
            await db.SaveChangesAsync(ct);
        }
        return await GetStatusAsync(db, ct);
    }

    /// <summary>
    /// Pulls any newly streamed messages from the whatsmeow sidecar into WhatsAppBufferedMessages.
    /// Safe no-op if the sidecar isn't running or paired yet.
    /// </summary>
    public async Task<(int Pulled, string? NextSeq)> DrainSidecarBufferAsync(
        AppDbContext db,
        string? afterSeqToken,
        CancellationToken ct)
    {
        long afterSeq = long.TryParse(afterSeqToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        int totalInserted = 0;
        long latestSeq = afterSeq;

        for (int page = 0; page < 4; page++)
        {
            HttpResponseMessage res;
            try
            {
                res = await SendAsync(HttpMethod.Get, $"/messages?after_seq={latestSeq}&limit=250", null, TimeSpan.FromSeconds(8), ct);
            }
            catch
            {
                break;
            }

            using (res)
            {
                if (!res.IsSuccessStatusCode) break;
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var root = doc.RootElement;
                if (root.TryGetProperty("nextSeq", out var seqEl) && seqEl.TryGetInt64(out var nSeq) && nSeq > latestSeq)
                    latestSeq = nSeq;

                if (!root.TryGetProperty("messages", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    break;

                var batch = new List<WhatsAppIngestMessageInput>();
                foreach (var item in arr.EnumerateArray())
                {
                    DateTimeOffset? sentAt = DateTimeOffset.TryParse(Str(item, "sentAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
                        ? dt : null;
                    batch.Add(new WhatsAppIngestMessageInput(
                        Str(item, "externalId"),
                        Str(item, "chatJid"),
                        Str(item, "chatName"),
                        Str(item, "senderJid"),
                        Str(item, "senderName"),
                        Bool(item, "isFromMe"),
                        Bool(item, "isGroup"),
                        Str(item, "quotedMessageId"),
                        Str(item, "text"),
                        sentAt));
                }
                if (batch.Count == 0) break;

                totalInserted += await StoreBatchAsync(db, batch, ct);
                bool hasMore = Bool(root, "hasMore");
                if (!hasMore) break;
            }
        }

        return (totalInserted, latestSeq.ToString(CultureInfo.InvariantCulture));
    }

    public static async Task<int> StoreBatchAsync(
        AppDbContext db,
        IReadOnlyList<WhatsAppIngestMessageInput> messages,
        CancellationToken ct)
    {
        if (messages.Count == 0) return 0;
        var valid = messages
            .Where(m => !string.IsNullOrWhiteSpace(m.ExternalId) && !string.IsNullOrWhiteSpace(m.ChatJid) && !string.IsNullOrWhiteSpace(m.Text))
            .DistinctBy(m => m.ExternalId!.Trim(), StringComparer.Ordinal)
            .Take(500)
            .ToList();
        if (valid.Count == 0) return 0;

        var extIds = valid.Select(v => Clip(v.ExternalId!.Trim(), 160)).ToList();
        var existing = await db.WhatsAppBufferedMessages.AsNoTracking()
            .Where(x => extIds.Contains(x.ExternalId))
            .Select(x => x.ExternalId)
            .ToHashSetAsync(StringComparer.Ordinal, ct);

        var now = DateTimeOffset.UtcNow;
        int added = 0;
        foreach (var m in valid)
        {
            var extId = Clip(m.ExternalId!.Trim(), 160);
            if (existing.Contains(extId)) continue;
            db.WhatsAppBufferedMessages.Add(new WhatsAppBufferedMessage
            {
                ExternalId = extId,
                ChatJid = Clip(m.ChatJid!.Trim(), 160),
                ChatName = Clip(string.IsNullOrWhiteSpace(m.ChatName) ? m.ChatJid!.Trim() : m.ChatName.Trim(), 160),
                SenderJid = Clip(string.IsNullOrWhiteSpace(m.SenderJid) ? m.ChatJid!.Trim() : m.SenderJid.Trim(), 160),
                SenderName = Clip(m.IsFromMe ? "You" : (string.IsNullOrWhiteSpace(m.SenderName) ? "Contact" : m.SenderName.Trim()), 160),
                IsFromMe = m.IsFromMe,
                IsGroup = m.IsGroup,
                QuotedMessageId = string.IsNullOrWhiteSpace(m.QuotedMessageId) ? null : Clip(m.QuotedMessageId.Trim(), 160),
                Text = Clip(m.Text!.Trim(), 4000),
                SentAt = m.SentAt ?? now,
                ReceivedAt = now,
                Processed = false,
            });
            added++;
        }
        if (added > 0) await db.SaveChangesAsync(ct);
        return added;
    }

    internal static async Task<(List<CandidateConversation> Conversations, List<long> ProcessedIds, DateTimeOffset MaxSeenUtc)> ReadPendingConversationsAsync(
        AppDbContext db,
        DateTimeOffset sinceUtc,
        bool fullSweep,
        IReadOnlySet<string> trackedThreadIds,
        CancellationToken ct)
    {
        // On a delta sweep, grab chats with unprocessed messages; on a full sweep, inspect chats active since sinceUtc.
        var activeChats = fullSweep
            ? await db.WhatsAppBufferedMessages.AsNoTracking()
                .Where(m => m.SentAt >= sinceUtc || !m.Processed)
                .Select(m => m.ChatJid)
                .Distinct()
                .Take(60)
                .ToListAsync(ct)
            : await db.WhatsAppBufferedMessages.AsNoTracking()
                .Where(m => !m.Processed)
                .Select(m => m.ChatJid)
                .Distinct()
                .Take(40)
                .ToListAsync(ct);

        foreach (var tracked in trackedThreadIds)
            if (!activeChats.Contains(tracked))
                activeChats.Add(tracked);

        if (activeChats.Count == 0)
            return ([], [], sinceUtc);

        var contextFloor = DateTimeOffset.UtcNow.AddDays(-7);
        var rows = await db.WhatsAppBufferedMessages.AsNoTracking()
            .Where(m => activeChats.Contains(m.ChatJid) && m.SentAt >= contextFloor)
            .OrderBy(m => m.SentAt)
            .ThenBy(m => m.Id)
            .ToListAsync(ct);

        var processedIds = rows.Where(r => !r.Processed).Select(r => r.Id).ToList();
        var maxSeen = rows.Count == 0 ? sinceUtc : rows.Max(r => r.SentAt);
        var conversations = new List<CandidateConversation>();

        foreach (var group in rows.GroupBy(r => r.ChatJid, StringComparer.Ordinal))
        {
            var chatRows = group.ToList();
            if (chatRows.Count == 0) continue;
            bool isGroup = chatRows[^1].IsGroup;
            var chatName = chatRows.LastOrDefault(r => !string.IsNullOrWhiteSpace(r.ChatName))?.ChatName ?? group.Key;
            bool tracked = trackedThreadIds.Contains(group.Key);
            bool hasIncoming = chatRows.Any(r => !r.IsFromMe);
            if (!hasIncoming && !tracked) continue;

            // Keep opening context + most recent 14 turns so multi-bubble WhatsApp asks stay intact.
            var selected = chatRows.Count <= 18
                ? chatRows
                : chatRows.Take(5).Concat(chatRows.Skip(chatRows.Count - 13)).DistinctBy(r => r.Id).ToList();

            var phoneDigits = ExtractPhoneDigits(group.Key);
            var deepLink = !isGroup && phoneDigits.Length >= 8
                ? $"https://wa.me/{phoneDigits}"
                : "https://web.whatsapp.com/";

            var turns = selected.Select(r => new CandidateTurn(
                r.ExternalId,
                r.IsFromMe ? "You" : r.SenderName,
                r.SenderJid,
                r.IsFromMe,
                r.SentAt,
                Clip(r.Text, 1200),
                deepLink)).ToList();

            conversations.Add(new CandidateConversation(
                "whatsapp",
                "personal",
                group.Key,
                isGroup ? $"Group · {chatName}" : chatName,
                !isGroup,
                !isGroup,
                deepLink,
                turns));
        }

        return (conversations, processedIds, maxSeen);
    }

    internal static async Task<List<OwnerOutboundMessage>> ReadRecentOutboundAsync(
        AppDbContext db,
        DateTimeOffset sinceUtc,
        CancellationToken ct)
    {
        var sent = await db.WhatsAppBufferedMessages.AsNoTracking()
            .Where(m => m.IsFromMe && m.SentAt >= sinceUtc)
            .OrderByDescending(m => m.SentAt)
            .Take(30)
            .ToListAsync(ct);

        return sent.Select(m => new OwnerOutboundMessage(
            "whatsapp",
            $"WhatsApp chat with {m.ChatName}",
            m.SentAt,
            Clip(m.Text, 450),
            "https://web.whatsapp.com/")).ToList();
    }

    private static string ExtractPhoneDigits(string jid)
    {
        int at = jid.IndexOf('@');
        var user = at > 0 ? jid[..at] : jid;
        return user.All(char.IsAsciiDigit) ? user : "";
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, TimeSpan timeout, CancellationToken ct)
    {
        var http = clients.CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(method, BaseUrl + path);
        if (!string.IsNullOrEmpty(SidecarToken))
            req.Headers.TryAddWithoutValidation("X-Sidecar-Token", SidecarToken);
        if (body != null)
            req.Content = JsonContent.Create(body);
        return await http.SendAsync(req, cts.Token);
    }

    private static WhatsAppSidecarStatus ParseStatus(JsonElement root, long dbBuffered, DateTimeOffset? dbLast)
    {
        long sidecarBuf = root.TryGetProperty("bufferedCount", out var bc) && bc.TryGetInt64(out var n) ? n : 0;
        DateTimeOffset? lastMsg = DateTimeOffset.TryParse(Str(root, "lastMessageAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt)
            ? dt : dbLast;
        if (dbLast.HasValue && (!lastMsg.HasValue || dbLast > lastMsg))
            lastMsg = dbLast;

        return new WhatsAppSidecarStatus(
            Configured: true,
            Reachable: true,
            Connected: Bool(root, "connected"),
            LoggedIn: Bool(root, "loggedIn"),
            Account: NullIfEmpty(Str(root, "account")),
            PushName: NullIfEmpty(Str(root, "pushName")),
            PairingState: NullIfEmpty(Str(root, "pairingState")) ?? "idle",
            QrDataUrl: NullIfEmpty(Str(root, "qrDataUrl")),
            PairCode: NullIfEmpty(Str(root, "pairCode")),
            BufferedCount: Math.Max(sidecarBuf, dbBuffered),
            LastMessageAt: lastMsg,
            LastError: NullIfEmpty(Str(root, "lastError")));
    }

    private static WhatsAppSidecarStatus OfflineStatus(long dbBuffered, DateTimeOffset? dbLast, string? error) => new(
        Configured: dbBuffered > 0,
        Reachable: false,
        Connected: false,
        LoggedIn: false,
        Account: null,
        PushName: null,
        PairingState: "offline",
        QrDataUrl: null,
        PairCode: null,
        BufferedCount: dbBuffered,
        LastMessageAt: dbLast,
        LastError: error);

    private static string Str(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False && v.GetBoolean();

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Clip(string text, int max) =>
        text.Length <= max ? text : text[..max];
}
