namespace PersonalDashboard.Api.WorkBrief;

public sealed class DailyBriefSchedule(IServiceScopeFactory scopes, ILogger<DailyBriefSchedule> log) : BackgroundService
{
    private static DateTimeOffset Morning(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(8, 0)), WorkCalendar.Dublin);

    internal static DateTimeOffset NextMorning(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, WorkCalendar.Dublin).DateTime);
        var morning = Morning(day);
        return now < morning ? morning : Morning(day.AddDays(1));
    }

    internal static bool MorningCovered(DateTimeOffset now, WorkBriefResult brief)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, WorkCalendar.Dublin).DateTime);
        return brief.Day == day && brief.RefreshedAt >= Morning(day);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        DateOnly? failedDay = null;
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            var wake = NextMorning(now);
            var localNow = TimeZoneInfo.ConvertTime(now, WorkCalendar.Dublin);
            if (localNow.Hour >= 8)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var refresh = scope.ServiceProvider.GetRequiredService<DailyBriefRefresh>();
                    await refresh.RefreshAsync(scheduled: true, ct);
                    log.LogInformation("The daily brief is ready for {Date}.", localNow.Date);
                    // The morning brief is already committed. A planning failure must never
                    // discard it or re-run expensive source collection.
                    try
                    {
                        await using var planner = scopes.CreateAsyncScope();
                        await planner.ServiceProvider.GetRequiredService<DayPlanning.DayPlanService>().MorningAsync(ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        log.LogWarning("Day planning failed ({ErrorType}). Today can catch up on opening.", ex.GetType().Name);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    var today = DateOnly.FromDateTime(localNow.DateTime);
                    if (failedDay != today) { failures = 0; failedDay = today; }
                    // Bound automatic retries on infrastructure errors, including a failed DB write
                    // after the provider has already billed for a successful model response.
                    if (ex is WorkBriefException { StatusCode: 409 } || ++failures < 3)
                    {
                        var retry = DateTimeOffset.UtcNow.AddMinutes(10);
                        if (retry < wake) wake = retry;
                    }
                    log.LogWarning("Morning brief could not finish ({ErrorType}). Next check at {Utc}.", ex.GetType().Name, wake);
                }
            }
            var delay = wake - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        }
    }
}
