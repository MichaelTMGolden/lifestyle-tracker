using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Push;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Owner reminder settings for commitment reviews. Every field starts unset; nothing is sent
/// until the owner turns reminders on, consents and picks a channel and timing in the app.
/// </summary>
public sealed record CommitmentReminderSettings(
    bool Consented = false,
    string? Channel = null,
    int? LeadMinutes = null,
    int? QuietStartMinutes = null,
    int? QuietEndMinutes = null)
{
    public bool Ready => Consented && Channel == "push" && LeadMinutes is >= 0 and <= 1440;
}

/// <summary>How a reminder leaves the server. Production uses Web Push; tests use a fake.</summary>
public interface ICommitmentNotifier
{
    /// <summary>True when at least one device accepted it.</summary>
    Task<bool> SendAsync(AppDbContext db, PushSender.Note note, CancellationToken ct);
}

public sealed class PushCommitmentNotifier(PushSender push) : ICommitmentNotifier
{
    public async Task<bool> SendAsync(AppDbContext db, PushSender.Note note, CancellationToken ct) => await push.SendAsync(db, note, ct) > 0;
}

/// <summary>
/// One reminder per commitment review and revision. Consent, the agreed channel, due time,
/// zone, quiet hours, completion and parking are all checked at send time. There is no
/// fallback channel and no catch-up burst: a review whose window passed is skipped, and the
/// in-app review stays open whatever happens to the delivery.
/// </summary>
public static class CommitmentReminders
{
    public const string SettingsKey = "practisehub.v2.reminders";
    /// <summary>A reminder is only sent within this long of its scheduled moment.</summary>
    public static readonly TimeSpan SendWindow = TimeSpan.FromMinutes(30);
    public const string NeutralTitle = "Practice check-in";
    public const string NeutralBody = "A practice review is ready when you are.";

    public static async Task<CommitmentReminderSettings> SettingsAsync(AppDbContext db, CancellationToken ct = default)
    {
        var raw = await db.AppSecrets.AsNoTracking().Where(s => s.Key == SettingsKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (raw is null) return new();
        try { return JsonSerializer.Deserialize<CommitmentReminderSettings>(raw, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static string? Validate(CommitmentReminderSettings s)
    {
        if (s.Channel is not (null or "push")) return "channel: push, or none";
        if (s.LeadMinutes is < 0 or > 1440) return "leadMinutes: 0-1440";
        if (s.QuietStartMinutes is < 0 or >= 1440 || s.QuietEndMinutes is < 0 or >= 1440) return "quiet hours: minutes after midnight";
        if ((s.QuietStartMinutes is null) != (s.QuietEndMinutes is null)) return "quiet hours: set both or neither";
        return null;
    }

    public static async Task SaveSettingsAsync(AppDbContext db, CommitmentReminderSettings s, CancellationToken ct = default)
    {
        var row = await db.AppSecrets.FirstOrDefaultAsync(x => x.Key == SettingsKey, ct);
        var json = JsonSerializer.Serialize(s, JsonSerializerOptions.Web);
        if (row is null) db.AppSecrets.Add(new AppSecret { Key = SettingsKey, Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
    }

    static bool InQuietHours(CommitmentReminderSettings s, DateTimeOffset utcNow, string timeZone)
    {
        if (s.QuietStartMinutes is not int start || s.QuietEndMinutes is not int end) return false;
        var local = ReminderPolicy.LocalNow(utcNow.UtcDateTime, timeZone, 0);
        var minute = local.Hour * 60 + local.Minute;
        return start <= end ? minute >= start && minute < end : minute >= start || minute < end;
    }

    /// <summary>One pass. Returns how many reminders were handed to the notifier.</summary>
    public static async Task<int> RunOnceAsync(AppDbContext db, ICommitmentNotifier notifier, DateTimeOffset utcNow, CancellationToken ct = default)
    {
        var settings = await SettingsAsync(db, ct);
        if (!settings.Ready) return 0;
        var lead = TimeSpan.FromMinutes(settings.LeadMinutes!.Value);
        var latestDue = utcNow + lead;
        var due = await db.PracticeCommitments
            .Where(c => (c.State == "agreed" || c.State == "deferred") && c.Channel == settings.Channel && c.DueUtc <= latestDue)
            .ToListAsync(ct);
        var parked = await db.PracticeParks.AnyAsync(p => p.Scope == "commitments" && p.State == "parked", ct);
        var sent = 0;
        foreach (var c in due)
        {
            if (await db.PracticeReminderDeliveries.AnyAsync(d => d.CommitmentId == c.Id && d.CommitmentRevision == c.Revision, ct)) continue;
            var review = await db.PracticeReviews.AsNoTracking().FirstOrDefaultAsync(r => r.Id == c.ReviewId, ct);
            if (review is not { State: "open" }) continue;
            var scheduledFor = c.DueUtc - lead;
            var delivery = new PracticeReminderDelivery
            {
                OwnerId = c.OwnerId, CommitmentId = c.Id, CommitmentRevision = c.Revision, ReviewId = c.ReviewId, Channel = settings.Channel!,
                ScheduledFor = scheduledFor,
            };
            string? skip = parked ? "parked" : utcNow - scheduledFor > SendWindow ? "window_passed" : null;
            if (skip is null && InQuietHours(settings, utcNow, c.TimeZone)) continue; // try again after quiet hours, inside the window
            if (skip is not null)
            {
                delivery.State = "skipped";
                delivery.Reason = skip;
                db.PracticeReminderDeliveries.Add(delivery);
                await SaveOnceAsync(db, ct);
                continue;
            }
            db.PracticeReminderDeliveries.Add(delivery);
            if (!await SaveOnceAsync(db, ct)) continue; // another pass claimed it
            bool ok;
            try { ok = await notifier.SendAsync(db, new PushSender.Note(NeutralTitle, NeutralBody, "/", "pd-review-" + c.ReviewId.ToString("N")[..12]), ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { ok = false; }
            if (ok) { delivery.State = "submitted"; delivery.SubmittedAt = utcNow; sent++; }
            else { delivery.State = "failed"; delivery.FailedAt = utcNow; delivery.Reason = "not_delivered"; }
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }

    static async Task<bool> SaveOnceAsync(AppDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException)
        {
            foreach (var e in db.ChangeTracker.Entries<PracticeReminderDelivery>().Where(e => e.State == EntityState.Added).ToList()) e.State = EntityState.Detached;
            return false;
        }
    }

    /// <summary>The owner opened the reminder.</summary>
    public static async Task<bool> AcknowledgeAsync(AppDbContext db, Guid reviewId, DateTimeOffset now, CancellationToken ct = default)
    {
        var d = await db.PracticeReminderDeliveries.Where(x => x.ReviewId == reviewId).OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (d is null) return false;
        d.AcknowledgedAt ??= now;
        if (d.State == "submitted") d.State = "acknowledged";
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The review was answered (the commitment was resolved, deferred or revised).</summary>
    internal static async Task MarkAnsweredAsync(AppDbContext db, Guid reviewId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var d in await db.PracticeReminderDeliveries.Where(x => x.ReviewId == reviewId && x.AnsweredAt == null).ToListAsync(ct))
        {
            d.AnsweredAt = now;
            if (d.State is "submitted" or "acknowledged") d.State = "answered";
        }
    }
}

/// <summary>Runs the commitment reminder pass once a minute. A no-op until the owner sets reminders up.</summary>
public sealed class CommitmentReminderService(IServiceScopeFactory scopes, ILogger<CommitmentReminderService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), ct); } catch { return; }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await CommitmentReminders.RunOnceAsync(db, scope.ServiceProvider.GetRequiredService<ICommitmentNotifier>(), DateTimeOffset.UtcNow, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Commitment reminder pass failed."); }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }
}
