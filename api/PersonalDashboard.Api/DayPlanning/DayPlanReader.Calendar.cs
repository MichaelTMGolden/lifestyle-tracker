using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.DayPlanning;

internal static partial class DayPlanReader
{
    // At most one day per dashboard host. A changed grant or account cannot reuse
    // the previous connection's meetings. No bearer token is kept in this cache.
    private sealed class CalendarCache
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal (DateOnly Day, int Offset, string Account, string Grant) Key;
        internal DateTimeOffset CheckedAt;
        internal ChatPlanningWindow.WorkCoverage? Last;
    }

    private static readonly ConditionalWeakTable<IConfiguration, CalendarCache> Calendars = new();

    private static async Task<ChatPlanningWindow.WorkCoverage> MeetingsAsync(IConfiguration config, ClientClock clock,
        IHttpClientFactory clients, IWorkTokenSource? tokens, CancellationToken ct)
    {
        if (tokens == null) return new([], "Work calendar unavailable.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var token = await tokens.GetAccessTokenAsync("calendar", limit.Token);
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
            var key = (clock.Today, clock.OffsetMinutes, WorkCalendar.SharedId(config) ?? "primary", fingerprint);
            var cache = Calendars.GetOrCreateValue(config);
            await cache.Gate.WaitAsync(limit.Token);
            try
            {
                var age = DateTimeOffset.UtcNow - cache.CheckedAt;
                if (cache.Key == key && cache.Last != null && age < TimeSpan.FromMinutes(2)) return cache.Last;
                using var client = clients.CreateClient("WorkBriefHttp");
                var result = await ChatPlanningWindow.ReadWorkAsync(clock, (day, tokenCt) =>
                    WorkCalendar.ReadDayAsync(client, token, day, tokenCt, config), limit.Token);
                if (cache.Key == key && cache.Last != null && age < TimeSpan.FromMinutes(30)
                    && result.Notice != null && result.Meetings.Count == 0)
                    return cache.Last with { Notice = "Using recently saved work meetings. Calendar refresh failed." };
                cache.Key = key;
                cache.Last = result;
                cache.CheckedAt = DateTimeOffset.UtcNow;
                return result;
            }
            finally { cache.Gate.Release(); }
        }
        catch (Exception ex) when (ex is WorkConnectionException or IOException || WorkBriefSources.IsReadFailure(ex, ct))
        {
            return new([], "Work calendar unavailable.");
        }
    }

    private static async Task<(IReadOnlyList<PlanEvent>, string?)> CalendarAsync(AppDbContext db,
        IHttpClientFactory clients, IConfiguration config, ClientClock clock, WorkBriefResult? brief,
        IWorkTokenSource? tokens, ChatPlanningWindow.WorkCoverage? workMeetings, CancellationToken ct)
    {
        var day = clock.Today;
        var events = new List<PlanEvent>();
        var warnings = new HashSet<string>();
        void Add(string title, DateTimeOffset start, DateTimeOffset? end, string source)
        {
            if (start >= clock.TodayEndUtc || end <= clock.TodayStartUtc) return;
            if (end == null || end <= start)
            {
                warnings.Add("An event has no confirmed end time.");
                end = start;
            }
            events.Add(new(Clip(title), start, end.Value, source));
        }

        // Match chat's choice of the saved sync or the morning brief's newer direct feed.
        var (personal, syncedAt, notice) = await PersonalBrief.CalendarAsync(db, config, day, ct, null, clock);
        var sameDay = clock.TodayStartUtc == TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin)
            && clock.TodayEndUtc == TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin);
        if (sameDay && brief?.Day == day && brief.Personal is { CalendarSyncedAt: { } latest } saved
            && (syncedAt == null || latest > syncedAt) && notice != PersonalBrief.NoCalendar)
        {
            personal = saved.Calendar;
            syncedAt = latest;
            notice = saved.CalendarNotice;
            if (saved.Truncated.Contains("calendar")) warnings.Add("Personal calendar results are incomplete.");
        }
        if (notice != null) warnings.Add(notice);
        else if (syncedAt == null || syncedAt < clock.TodayStartUtc) warnings.Add("Personal calendar may be out of date.");
        if (personal.Count > 16) warnings.Add("Personal calendar results may be incomplete.");
        foreach (var e in personal.Where(e => !e.AllDay))
            Add(e.Title, e.StartsAt, e.EndsAt, "personal");

        var work = workMeetings ?? await MeetingsAsync(config, clock, clients, tokens, ct);
        if (work.Notice != null) warnings.Add(work.Notice);
        foreach (var meeting in work.Meetings.Where(m => m.Busy))
            if (Instant(meeting.Start, meeting.AllDay) is { } start)
                Add(meeting.Title, start, Instant(meeting.End, meeting.AllDay), "work");

        if (work.Notice != null && brief?.WorkCalendar != null)
            foreach (var meeting in brief.WorkCalendar.Meetings.Where(m => m.StartsAt >= clock.TodayStartUtc))
                if (!events.Any(e => e.Source == "work" && e.StartsAt == meeting.StartsAt && e.Title == meeting.Title))
                    Add(meeting.Title, meeting.StartsAt, meeting.EndsAt, "work");

        // An ordinary template entry is a preference, not a calendar constraint.
        // Its start may still end an open-ended protected block immediately before it.
        var routine = await ApiEndpoints.ReadDayRoutineAsync(db, day);
        var protectedBlocks = await GhostProtection.ResolveAsync(db, routine, ct);
        for (var i = 0; i < routine.Count; i++)
        {
            var block = routine[i];
            if (!protectedBlocks.Contains(block)) continue;
            var until = block.DurationMinutes is { } duration ? block.StartMinutes + duration
                : i + 1 < routine.Count ? routine[i + 1].StartMinutes : 1440;
            if (until <= block.StartMinutes) continue;
            Add(block.Activity, clock.ScheduleInstant(day, block.StartMinutes),
                clock.ScheduleInstant(day, until, end: true), "protected");
        }
        var calendar = events.DistinctBy(e => (e.Title, e.StartsAt, e.EndsAt)).OrderBy(e => e.StartsAt).ToArray();
        return (calendar, warnings.Count > 0 ? string.Join(" ", warnings) : null);
    }

    private static DateTimeOffset? Instant(string? value, bool allDay)
    {
        if (allDay)
            return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin) : null;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant)
            ? instant : null;
    }
}
