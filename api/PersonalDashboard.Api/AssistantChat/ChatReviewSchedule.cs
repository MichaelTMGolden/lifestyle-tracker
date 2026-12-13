using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal sealed record ChatReviewReport(DateTimeOffset ScheduledFor, DateTimeOffset From, DateTimeOffset To,
    DateTimeOffset CreatedAt, int Total, int Analyzed, bool Partial, ReviewFinding[] Findings);

internal sealed record ChatReviewView(DateTimeOffset NextRun, bool Enabled, string Status, object? Report,
    ChatReviewReport? ManualReport);

// Runs in the signed-in dashboard service independently of the health digest and daily brief.
// The same encrypted row coordinates deploys and holds the latest weekly and on-demand reports.
public sealed partial class ChatReviewSchedule(IServiceScopeFactory scopes, TimeProvider time, IHttpClientFactory clients,
    IConfiguration config, ILogger<ChatReviewSchedule> log) : BackgroundService
{
    private const int MaxTurns = 150;
    private const int MaxAttempts = 3;
    private static readonly SemaphoreSlim Writes = new(1, 1);
    private sealed record State(DateTimeOffset Due, int Attempts = 0, DateTimeOffset? RetryAt = null,
        Guid? Claim = null, ChatReviewReport? Report = null, bool Failed = false,
        string? ReportKey = null, ManualReview? Manual = null, ManualLease? Lease = null);
    private sealed record Sample(List<AuditItem> Items, int Total, string Key);

    private bool Enabled => !string.IsNullOrWhiteSpace(config["APP_PASSWORD"]) &&
        OpenAiDashboard.ApiKey(config) != null;

    private static DateTimeOffset Slot(DateOnly monday) =>
        TimeZoneInfo.ConvertTimeToUtc(monday.ToDateTime(new TimeOnly(9, 0)), WorkCalendar.Dublin);

    private static DateOnly Monday(DateTimeOffset instant)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, WorkCalendar.Dublin).DateTime);
        return date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
    }

    internal static DateTimeOffset Next(DateTimeOffset now)
    {
        var monday = Monday(now);
        return Slot(monday) > now ? Slot(monday) : Slot(monday.AddDays(7));
    }

    private static State Decode(ChatReviewState row)
    {
        if (SecretCrypto.Decrypt(row.Payload) is { } json && JsonSerializer.Deserialize<State>(json) is { } result)
            return result;
        throw new InvalidDataException("Could not decrypt review state.");
    }

    internal async Task<ChatReviewView> ViewAsync(AppDbContext db, bool summary, CancellationToken ct)
    {
        var row = await db.ChatReview.AsNoTracking().SingleOrDefaultAsync(r => r.Id == 1, ct);
        var state = row == null ? null : Decode(row);
        var report = state?.Report;
        var status = state?.Failed == true ? "failed" : state?.Attempts > 0 ? "retrying" :
            report == null ? "waiting" : "ready";
        object? visible = report;
        if (summary && report != null)
            visible = new { report.ScheduledFor, report.CreatedAt, report.Total, report.Analyzed,
                report.Partial, Count = report.Findings.Length };
        // Only advertise an active schedule once the worker has persisted a checkpoint.
        var now = time.GetUtcNow();
        return new(state?.Due > now ? state.Due : Next(now), Enabled && state != null, status, visible,
            summary ? null : state?.Manual?.Report);
    }

    // Commit a short lease before contacting the provider. No transaction spans a model call.
    // A restart can pick up an interrupted job, but a second instance cannot duplicate it.
    private async Task<State> UpdateAsync(DateTimeOffset now, Func<State, State> change, CancellationToken ct)
    {
        await Writes.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var tx = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
            if (tx != null)
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520918)", ct);
            var row = await db.ChatReview.SingleOrDefaultAsync(r => r.Id == 1, ct);
            var monday = Slot(Monday(now));
            // On first install, catch up only if the most recent review period has audit data.
            var previous = row != null ? Decode(row) :
                new State(monday <= now && await db.ChatAudit.AnyAsync(r => r.At <= monday &&
                    r.At > now - ChatAudit.Retention, ct) ? monday : Next(now));
            var changed = change(previous);
            if (row == null || changed != previous)
            {
                var payload = SecretCrypto.Encrypt(JsonSerializer.Serialize(changed));
                if (row == null) db.ChatReview.Add(new() { Id = 1, Payload = payload });
                else row.Payload = payload;
                await db.SaveChangesAsync(ct);
            }
            if (tx != null) await tx.CommitAsync(ct);
            return changed;
        }
        finally { Writes.Release(); }
    }

    private static State Claim(State state, DateTimeOffset now, Guid claim)
    {
        if (state.Due > now || state.RetryAt > now) return state;
        // If a server was down for more than a week, do not manufacture a report for expired data.
        var latestDue = Slot(Monday(Next(now)).AddDays(-7));
        if (state.Due < latestDue) state = state with { Due = latestDue, Attempts = 0 };
        if (state.Attempts >= MaxAttempts) return state with {
            Due = Next(now), Attempts = 0, RetryAt = null, Claim = null, Failed = true };
        return state with { Claim = claim, Attempts = state.Attempts + 1, Failed = false,
            RetryAt = now.AddMinutes(state.Attempts == 0 ? 10 : 30) };
    }

    private async Task<Sample> ReadSampleAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        var items = new List<AuditItem>();
        var total = 0;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = db.ChatAudit.AsNoTracking().Where(r => r.At > start && r.At <= end)
                .OrderByDescending(r => r.At).ThenByDescending(r => r.Id);
            await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
            {
                var turn = ChatAudit.ReadTurn(row);
                if (turn.Request.StartsWith("Audit verification test.", StringComparison.OrdinalIgnoreCase) ||
                    IsCommand(turn.Request)) continue;
                total++;
                if (items.Count < MaxTurns) items.Add(turn);
            }
        }
        // The text of a turn is immutable, but confirmation can change its outcome in place.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            items.Select(i => new { i.Id, i.Outcome, i.Confirmation })));
        return new(items, total, Convert.ToHexString(digest));
    }

    private async Task<ChatReviewReport> AnalyzeAsync(Sample sample, DateTimeOffset start, DateTimeOffset end,
        bool partial, ReviewFinding[]? existing, CancellationToken ct)
    {
        var findings = existing ?? await ChatReviewAi.AnalyzeAsync(clients, config, sample.Items, ct);
        return new(end, start, end, time.GetUtcNow(), sample.Total, sample.Items.Count,
            partial || sample.Total > sample.Items.Count, findings);
    }

    internal async Task<DateTimeOffset> RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (!Enabled) return Next(now);
        var claim = Guid.NewGuid();
        var state = await UpdateAsync(now, old => Claim(old, now, claim), ct);
        if (state.Claim != claim) return state.RetryAt ?? state.Due;
        ChatReviewReport? report = null;
        Sample? sample = null;
        try
        {
            var previous = Slot(Monday(state.Due).AddDays(-7));
            var cutoff = now - ChatAudit.Retention;
            var start = cutoff > previous ? cutoff : previous;
            var partial = state.Report?.ScheduledFor != previous || (start - previous) > TimeSpan.FromMinutes(1);
            sample = await ReadSampleAsync(start, state.Due, ct);
            // Monday still publishes the weekly period even if a manual run already covered it.
            var existing = state.Manual?.Key == sample.Key ? state.Manual.Report.Findings : null;
            report = await AnalyzeAsync(sample, start, state.Due, partial, existing, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Never log a private turn, prompt, completion or raw error.
            log.LogWarning("Weekly assistant review attempt {Attempt} failed ({Type}).",
                state.Attempts, ex.GetType().Name);
            if (state.Attempts < MaxAttempts) return state.RetryAt!.Value;
        }
        var saved = await UpdateAsync(now, old => old.Claim != claim ? old : old with {
            Due = Next(now), Attempts = 0, RetryAt = null, Claim = null, Failed = report == null,
            Report = report ?? old.Report, ReportKey = report == null ? old.ReportKey : sample!.Key,
            Manual = report == null || old.Manual?.Report.To > state.Due ? old.Manual : null
        }, ct);
        return saved.RetryAt ?? saved.Due;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            DateTimeOffset next;
            try { next = await RunOnceAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Could not check the assistant review schedule ({Type}).", ex.GetType().Name);
                next = time.GetUtcNow().AddMinutes(5);
            }
            var delay = next - time.GetUtcNow();
            await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.FromSeconds(1), time, ct);
        }
    }
}
