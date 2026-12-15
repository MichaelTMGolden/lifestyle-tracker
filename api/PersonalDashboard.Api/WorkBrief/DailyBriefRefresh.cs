using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.OpenQuestions;

namespace PersonalDashboard.Api.WorkBrief;

public sealed class DailyBriefRefresh(AppDbContext db, WorkBriefGenerator generator, IConfiguration config,
    IHostApplicationLifetime lifetime, IHttpClientFactory clients, OpenQuestionSyncService? openQuestions = null)
{
    // The single owner's previous snapshot is replaced. AppSecrets is excluded from data exports.
    internal const string StorageKey = "daily-brief.latest.v1";
    internal const long LockId = 71520913;
    private static readonly SemaphoreSlim Generation = new(1, 1);
    internal static bool InProgress => Generation.CurrentCount == 0;
    internal sealed record Snapshot(WorkBriefResult Brief, string? Fingerprint);

    internal Task<Snapshot?> LatestAsync(CancellationToken ct) => ReadSnapshotAsync(db, ct);

    internal static async Task<Snapshot?> ReadSnapshotAsync(AppDbContext db, CancellationToken ct)
    {
        var stored = await db.AppSecrets.AsNoTracking().Where(s => s.Key == StorageKey)
            .Select(s => s.Value).SingleOrDefaultAsync(ct);
        if (stored == null || SecretCrypto.Decrypt(stored) is not string json) return null;
        return JsonSerializer.Deserialize<Snapshot>(json);
    }

    public async Task<WorkBriefResult> RefreshAsync(bool scheduled, CancellationToken ct)
    {
        if (!await Generation.WaitAsync(0, ct)) throw AlreadyRunning();
        try
        {
            // Once accepted, finishing the refresh and saving it should survive a browser disconnect.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;
            await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(token) : null;
            if (db.Database.IsNpgsql())
            {
                var acquired = await db.Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_xact_lock({LockId}) AS \"Value\"").SingleAsync(token);
                if (!acquired) throw AlreadyRunning();
            }

            var now = DateTimeOffset.UtcNow;
            var previous = await LatestAsync(token);
            if (scheduled && previous != null && DailyBriefSchedule.MorningCovered(now, previous.Brief))
                return previous.Brief;

            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, WorkCalendar.Dublin).DateTime);
            var feedback = await WorkBriefEndpoints.ActiveFeedback(db, day).ToListAsync(token);
            var inbox = await WorkQuestionInbox.LoadAsync(db, now, token);
            var prior = previous?.Brief.Day == day ? previous : null;
            WorkBriefResult brief;
            string? fingerprint;
            try
            {
                (brief, fingerprint) = await generator.GenerateOrReuseAsync(feedback, prior?.Brief,
                    prior?.Fingerprint, inbox, token);
                brief = brief with { WorkRefreshedAt = DateTimeOffset.UtcNow };
            }
            catch (WorkBriefException e)
            {
                fingerprint = null;
                var warning = $"Work could not be refreshed. {e.Message}";
                if (prior?.Brief.WorkRefreshedAt is { } lastWork)
                {
                    var local = TimeZoneInfo.ConvertTime(lastWork, WorkCalendar.Dublin);
                    brief = prior.Brief with { Warnings = [
                        $"{warning} Showing work from {local:HH:mm} Dublin time.",
                        .. prior.Brief.Warnings.Where(w => !w.StartsWith("Work could not be refreshed.", StringComparison.Ordinal))
                    ] };
                    brief = await BriefActionStatus.RecheckAsync(brief, clients, config, token);
                }
                else brief = new(day, null, [], [], [warning]);
                brief = brief with { WorkCalendar = e.WorkCalendar ?? BriefWorkCalendar.AfterFailedRead(day, prior?.Brief.WorkCalendar) };
            }

            await inbox.PrepareAsync(brief, token);
            brief = inbox.Apply(brief, feedback);
            await inbox.SaveAsync(db, token);
            var personal = await PersonalBrief.ReadAsync(db, config, brief.Day, token, clients);
            brief = brief with { Personal = personal, RefreshedAt = DateTimeOffset.UtcNow };
            var encrypted = SecretCrypto.Encrypt(JsonSerializer.Serialize(new Snapshot(brief, fingerprint)));
            var row = await db.AppSecrets.FindAsync([StorageKey], token);
            if (row == null) db.AppSecrets.Add(new AppSecret { Key = StorageKey, Value = encrypted });
            else row.Value = encrypted;
            await WorkOweItems.PruneAsync(now, db, token);
            await db.SaveChangesAsync(token);
            if (tx != null) await tx.CommitAsync(token);
            if (openQuestions != null)
            {
                try { await openQuestions.SyncAsync(fullSweep: false, requestedProviders: null, token); }
                catch (Exception) when (!token.IsCancellationRequested) { }
            }
            return brief;
        }
        finally { Generation.Release(); }
    }

    private static WorkBriefException AlreadyRunning() => new("A daily brief is already being refreshed.", 409);
}
