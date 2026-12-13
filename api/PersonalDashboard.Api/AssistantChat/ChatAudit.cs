using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.AssistantChat;

// Only this projection can reach storage. The UI resends history on every request.
// Never persist that history, retrieved tool data, inbox rows, or actionable previews.
internal sealed record AuditTurn(string Request, string Reply, string Outcome, string Scope,
    Guid? ConversationId, string? Action, DateTimeOffset? ConfirmedAt = null, string? Confirmation = null);
internal sealed record AuditItem(string Id, DateTimeOffset At, string Request, string Reply, string Outcome,
    string Scope, Guid? ConversationId, string? Action, DateTimeOffset? ConfirmedAt, string? Confirmation);
internal sealed record AuditPage(List<AuditItem> Items, string? Next);

internal sealed class ChatAudit(IServiceScopeFactory scopes, TimeProvider time, ILogger<ChatAudit> log)
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    // Cover common pasted credentials. If the detector identifies one, suppress the whole
    // message to avoid leaking the rest of a multiline secret or a quoted value.
    private static readonly Regex Credentials = new(
        @"(?:sk-|xox[baprs]-|github_pat_|gh[pousr]_|AIza|AKIA|ya29\.)[\w.-]{8,}|\bbearer\s+\S+|-----BEGIN [\w ]*PRIVATE KEY|\b(?:[\w-]*[_-])?(?:password|passphrase|passcode|secret|token|api[_ -]?key|authorization|cookie|pd_auth)\b[""']?\s*(?:[:=]|is\s+)\s*\S+|[\w-]{16,}\.[\w-]{16,}\.[\w-]{12,}|[\w=-]{42,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static string Clean(string text) => Credentials.IsMatch(text)
        ? "[Hidden because this message may contain a credential]" : text;
    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static string Protect(AuditTurn turn) => SecretCrypto.Encrypt(JsonSerializer.Serialize(turn));
    private static AuditTurn? Open(ChatAuditRow row)
    {
        if (SecretCrypto.Decrypt(row.Payload) is not string json) return null;
        try { return JsonSerializer.Deserialize<AuditTurn>(json); }
        catch (JsonException) { return null; }
    }

    // Use a clean DbContext even when the action threw with pending changes. An audit failure
    // must not turn a successfully applied action into a retry, or log request/response data.
    private async Task RecordAsync(Func<AppDbContext, CancellationToken, Task> work)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await work(db, timeout.Token);
        }
        catch (Exception ex)
        {
            log.LogWarning("Could not save dashboard chat audit entry ({ErrorType}).", ex.GetType().Name);
        }
    }

    internal Task CaptureAsync(ChatRequest input, ChatReply? response, string? error = null)
    {
        if (input.Messages is not { Count: > 0 and <= 41 } messages ||
            messages[^1] is not { Role: "user", Content: { Length: > 0 and <= 4000 } text } ||
            string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;
        return RecordAsync(async (db, ct) =>
        {
            var outcome = response switch
            {
                null => "failed",
                { AppliedKind: not null } => "applied",
                { Action: not null } => "preview",
                { Unsupported: true } => "unsupported",
                _ => "replied"
            };
            var scope = input.OweItemKey != null ? "you-owe" : input.FocusGoal != null ? "focus" : "chat";
            var turn = new AuditTurn(Clean(text), Clean(response?.Reply ?? error ?? "No reply was returned."),
                outcome, scope, input.ConversationId, response?.AppliedKind ?? response?.Action?.Kind);
            db.ChatAudit.Add(new() {
                At = time.GetUtcNow(), Payload = Protect(turn),
                PreviewDigest = response?.Action is { } preview ? Digest(preview.Token) : null
            });
            await db.SaveChangesAsync(ct);
        });
    }

    internal Task ConfirmAsync(string? token, bool applied)
    {
        if (token is not { Length: > 0 and <= 90000 }) return Task.CompletedTask;
        return RecordAsync(async (db, ct) =>
        {
            var hash = Digest(token);
            var now = time.GetUtcNow();
            var cutoff = now - Retention;
            var row = await db.ChatAudit.SingleOrDefaultAsync(r => r.PreviewDigest == hash && r.At > cutoff, ct);
            if (row == null || Open(row) is not { } turn || turn.Confirmation == "applied") return;
            var state = applied ? "applied" : "failed";
            row.Payload = Protect(turn with { Outcome = state, ConfirmedAt = now, Confirmation = state });
            // Confirmations do not restart the retention period.
            if (applied) row.PreviewDigest = null;
            await db.SaveChangesAsync(ct);
        });
    }

    internal static AuditItem ReadTurn(ChatAuditRow row)
    {
        var turn = Open(row) ?? throw new InvalidDataException("Chat audit entry could not be opened.");
        return new(row.Id.ToString(CultureInfo.InvariantCulture), row.At, turn.Request, turn.Reply,
            turn.Outcome, turn.Scope, turn.ConversationId, turn.Action, turn.ConfirmedAt, turn.Confirmation);
    }

    internal async Task<AuditPage> ReadAsync(AppDbContext db, long? before, int limit, CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - Retention;
        var rows = db.ChatAudit.AsNoTracking().Where(r => r.At > cutoff);
        if (before is { } cursor) rows = rows.Where(r => r.Id < cursor);
        var page = await rows.OrderByDescending(r => r.Id).Take(limit + 1).ToListAsync(ct);
        var items = page.Take(limit).Select(ReadTurn).ToList();
        return new(items, page.Count > limit ? items[^1].Id : null);
    }

    internal async Task PruneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cutoff = time.GetUtcNow() - Retention;
        var expired = db.ChatAudit.Where(r => r.At <= cutoff);
        if (db.Database.IsRelational()) await expired.ExecuteDeleteAsync(ct);
        else
        {
            db.ChatAudit.RemoveRange(await expired.ToListAsync(ct));
            await db.SaveChangesAsync(ct);
        }
    }
}

// Expire on startup and while the dashboard is idle, independent of the daily brief.
internal sealed class ChatAuditCleanup(ChatAudit audit, ILogger<ChatAuditCleanup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try { await audit.PruneAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Chat audit cleanup will retry ({ErrorType}).", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
