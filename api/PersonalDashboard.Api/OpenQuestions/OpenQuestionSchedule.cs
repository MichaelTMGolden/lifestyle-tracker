using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.OpenQuestions;

/// <summary>
/// Runs the 07:30 Europe/Dublin full morning sweep (before log-on) plus lightweight
/// every-3-hour delta sweeps through 22:00 (default: 11:00, 14:00, 17:00, 20:00, 22:00).
/// </summary>
public sealed class OpenQuestionSchedule(
    IServiceScopeFactory scopes,
    IConfiguration config,
    ILogger<OpenQuestionSchedule> log) : BackgroundService
{
    public sealed record Checkpoint(TimeOnly LocalTime, bool FullSweep);

    public static IReadOnlyList<Checkpoint> ParseCheckpoints(IConfiguration? cfg)
    {
        var rawMorning = cfg?["OPEN_QUESTIONS_MORNING_TIME"]?.Trim();
        if (!TimeOnly.TryParseExact(rawMorning, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var morning))
            morning = new TimeOnly(7, 30);

        var rawDeltas = cfg?["OPEN_QUESTIONS_CHECKPOINTS"]?.Trim();
        var deltas = new List<TimeOnly>();
        if (!string.IsNullOrWhiteSpace(rawDeltas))
        {
            foreach (var token in rawDeltas.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TimeOnly.TryParseExact(token, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) && parsed != morning)
                    deltas.Add(parsed);
            }
        }
        if (deltas.Count == 0)
        {
            deltas.AddRange([
                new TimeOnly(11, 0),
                new TimeOnly(14, 0),
                new TimeOnly(17, 0),
                new TimeOnly(20, 0),
                new TimeOnly(22, 0),
            ]);
        }

        return deltas.Select(t => new Checkpoint(t, false))
            .Append(new Checkpoint(morning, true))
            .OrderBy(c => c.LocalTime)
            .ToList();
    }

    public static (DateTimeOffset NextUtc, Checkpoint Target) NextCheckpoint(DateTimeOffset nowUtc, IReadOnlyList<Checkpoint> checkpoints)
    {
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, WorkCalendar.Dublin);
        var today = DateOnly.FromDateTime(localNow.DateTime);

        for (int dayOffset = 0; dayOffset <= 1; dayOffset++)
        {
            var day = today.AddDays(dayOffset);
            foreach (var cp in checkpoints)
            {
                var candidateUtc = ToDublinUtc(day, cp.LocalTime);
                if (candidateUtc > nowUtc.AddSeconds(1))
                    return (candidateUtc, cp);
            }
        }

        var fallbackDay = today.AddDays(1);
        return (ToDublinUtc(fallbackDay, checkpoints[0].LocalTime), checkpoints[0]);
    }

    public static OpenQuestionScheduleInfoDto DescribeSchedule(IConfiguration? cfg, DateTimeOffset nowUtc)
    {
        var checkpoints = ParseCheckpoints(cfg);
        var morning = checkpoints.First(c => c.FullSweep);
        var deltas = checkpoints.Where(c => !c.FullSweep)
            .Select(c => c.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture))
            .ToArray();
        var (nextUtc, target) = NextCheckpoint(nowUtc, checkpoints);
        return new OpenQuestionScheduleInfoDto(
            WorkCalendar.Dublin.Id,
            morning.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            deltas,
            nextUtc,
            target.FullSweep);
    }

    private static DateTimeOffset ToDublinUtc(DateOnly day, TimeOnly time)
    {
        var unspecified = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (WorkCalendar.Dublin.IsInvalidTime(unspecified))
            unspecified = unspecified.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, WorkCalendar.Dublin), TimeSpan.Zero);
    }

    private async Task RunStartupCatchUpIfNeededAsync(CancellationToken ct)
    {
        try
        {
            // Give startup migrations & readiness probes a few seconds before checking whether an immediate delta reconciliation is helpful.
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;
            var latestCheck = await db.QuestionSyncCursors.AsNoTracking()
                .MaxAsync(c => (DateTimeOffset?)c.LastCheckedAt, ct);
            bool hasActiveOpen = await db.OpenQuestions.AsNoTracking()
                .AnyAsync(q => q.Status == "open" || q.Status == "promised_followup", ct);

            if (latestCheck == null || latestCheck < now.AddMinutes(-15) || (hasActiveOpen && latestCheck < now.AddMinutes(-2)))
            {
                var sync = scope.ServiceProvider.GetRequiredService<OpenQuestionSyncService>();
                await sync.SyncAsync(fullSweep: false, requestedProviders: null, ct);
                log.LogInformation("OpenQuestions startup catch-up delta sweep completed.");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("OpenQuestions startup catch-up skipped ({Type}).", ex.GetType().Name);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await RunStartupCatchUpIfNeededAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            var checkpoints = ParseCheckpoints(config);
            var (nextUtc, target) = NextCheckpoint(DateTimeOffset.UtcNow, checkpoints);
            var delay = nextUtc - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, ct);

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sync = scope.ServiceProvider.GetRequiredService<OpenQuestionSyncService>();
                await sync.SyncAsync(fullSweep: target.FullSweep, requestedProviders: null, ct);
                log.LogInformation("OpenQuestions {Kind} sweep completed at {Local} Dublin.",
                    target.FullSweep ? "full morning" : "3h delta", target.LocalTime);

                if (target.FullSweep)
                {
                    // Also prepare the full Daily Brief and Adaptive Day Plan at 07:30 before log-on!
                    try
                    {
                        await using var briefScope = scopes.CreateAsyncScope();
                        await briefScope.ServiceProvider.GetRequiredService<DailyBriefRefresh>()
                            .RefreshAsync(scheduled: false, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        log.LogWarning("Morning brief refresh during 07:30 sweep deferred ({Type}).", ex.GetType().Name);
                    }
                    try
                    {
                        await using var planScope = scopes.CreateAsyncScope();
                        await planScope.ServiceProvider.GetRequiredService<DayPlanService>().MorningAsync(ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        log.LogWarning("Morning day plan during 07:30 sweep deferred ({Type}).", ex.GetType().Name);
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Scheduled OpenQuestions check failed ({Type}).", ex.GetType().Name);
            }
        }
    }
}
