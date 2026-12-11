using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.WorkBrief;

public sealed record WorkTrackedLink(string Id, string Title, string Url, DateTimeOffset CreatedAt);
internal sealed record TrackedLocation(string Url, string Identity, string DefaultTitle, bool IsSlack);

internal static class WorkTrackedLinks
{
    private const string OpenPrefix = "tracked-link.open.v1.";
    private const string RequestPrefix = "tracked-link.request.v1.";
    internal const int MaxTitle = 300;

    internal static TrackedLocation? Location(string text)
    {
        if (text.Length > 2048 || text.Any(char.IsControl) || text.Contains('\\') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.IsDefaultPort || url.UserInfo.Length != 0 || url.HostNameType != UriHostNameType.Dns ||
            !url.IdnHost.Contains('.') || url.IdnHost.EndsWith('.')) return null;
        if (!url.IdnHost.EndsWith(".slack.com", StringComparison.OrdinalIgnoreCase) && url.IdnHost != "slack.com")
            return new(url.AbsoluteUri, url.AbsoluteUri, $"Link to {url.IdnHost}", false);
        if (!Regex.IsMatch(url.IdnHost, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.slack\.com\z")) return null;
        var path = Regex.Match(url.AbsolutePath, @"\A/archives/(?<room>[CDG][A-Z0-9]+)/p(?<sec>[0-9]{10})(?<frac>[0-9]{6})/?\z");
        if (!path.Success) return null;
        var room = path.Groups["room"].Value;
        var ts = path.Groups["sec"].Value + "." + path.Groups["frac"].Value;
        var identity = $"https://{url.IdnHost}/archives/{room}/p{ts.Replace(".", "")}";
        var canonical = identity;
        if (QueryHelpers.ParseQuery(url.Query).TryGetValue("thread_ts", out var thread))
        {
            if (thread.Count != 1 || !Regex.IsMatch(thread.ToString(), @"\A[0-9]{10}\.[0-9]{6}\z") ||
                string.CompareOrdinal(thread.ToString(), ts) > 0) return null;
            canonical += $"?thread_ts={thread}&cid={room}";
        }
        return new(canonical, identity, $"Slack message in {url.IdnHost.Split('.')[0]}", true);
    }

    private static WorkTrackedLink Decode(string value) =>
        JsonSerializer.Deserialize<WorkTrackedLink>(SecretCrypto.Decrypt(value) ??
            throw new InvalidOperationException("The saved link could not be read.")) ??
            throw new InvalidOperationException("The saved link is incomplete.");

    internal static async Task<List<WorkTrackedLink>> OpenAsync(AppDbContext db, CancellationToken ct)
    {
        var values = await db.AppSecrets.AsNoTracking().Where(s => s.Key.StartsWith(OpenPrefix)).Select(s => s.Value).ToListAsync(ct);
        return values.Select(Decode).OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id).ToList();
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static async Task<(bool Ok, string Message)> SaveAsync(TrackedLocation location, string? title,
        Guid requestId, AppDbContext db, CancellationToken ct)
    {
        title = string.IsNullOrWhiteSpace(title) ? location.DefaultTitle : title.Trim();
        if (title.Length > MaxTitle || title.Any(char.IsControl) || requestId == Guid.Empty)
            return (false, $"Use a short description of up to {MaxTitle} characters.");
        var identity = Hash(location.Identity);
        var fingerprint = Hash(JsonSerializer.Serialize(new { identity, title }));
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await WorkQuestionCompletion.LockAsync(db, ct);
        var receiptKey = RequestPrefix + requestId.ToString("N");
        if (await db.AppSecrets.FindAsync([receiptKey], ct) is { } receipt)
            return receipt.Value == fingerprint ? (true, "That tracking request was already saved.")
                : (false, "That request was already used for a different link or description. Send the new request again.");
        var key = OpenPrefix + identity;
        var row = await db.AppSecrets.FindAsync([key], ct);
        string reply;
        if (row == null)
        {
            // A new instance ID stops a stale completion from closing a re-tracked link.
            var link = new WorkTrackedLink(identity + "." + Guid.NewGuid().ToString("N"), title, location.Url, DateTimeOffset.UtcNow);
            db.AppSecrets.Add(new AppSecret { Key = key, Value = SecretCrypto.Encrypt(JsonSerializer.Serialize(link)) });
            reply = $"Saved “{title}” in Tracked links in your daily brief.";
        }
        else reply = $"“{Decode(row.Value).Title}” is already in Tracked links.";
        db.AppSecrets.Add(new AppSecret { Key = receiptKey, Value = fingerprint });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return (true, reply);
    }

    internal static async Task<IResult> CompleteAsync(string id, AppDbContext db, CancellationToken ct)
    {
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{64}\.[0-9a-f]{32}\z")) return Results.BadRequest(new { error = "Choose a tracked link." });
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        await WorkQuestionCompletion.LockAsync(db, ct);
        var row = await db.AppSecrets.FindAsync([OpenPrefix + id[..64]], ct);
        if (row != null && Decode(row.Value).Id == id)
        {
            db.AppSecrets.Remove(row);
            await db.SaveChangesAsync(ct);
        }
        if (tx != null) await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
