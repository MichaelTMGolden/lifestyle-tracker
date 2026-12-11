using System.Globalization;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatPlanningWindow
{
    internal sealed record WorkCoverage(IReadOnlyList<WorkMeeting> Meetings, string? Notice);

    // Work calendars are queried by Dublin date. A travelling user's remaining day can straddle two.
    internal static async Task<WorkCoverage> ReadWorkAsync(ClientClock clock,
        Func<DateOnly, CancellationToken, Task<WorkCalendarDay>> readDay, CancellationToken ct)
    {
        static DateOnly DublinDate(DateTimeOffset utc) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, WorkCalendar.Dublin).DateTime);
        var first = DublinDate(clock.UtcNow);
        var last = DublinDate(clock.TodayEndUtc.AddTicks(-1));
        var meetings = new Dictionary<string, WorkMeeting>(StringComparer.Ordinal);
        var daysRead = 0;
        var partial = false;
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            try
            {
                var result = await readDay(day, ct);
                daysRead++;
                partial |= result.IsPartial;
                foreach (var meeting in result.Meetings) meetings.TryAdd(meeting.Id, meeting);
            }
            catch (Exception ex) when (ex is WorkConnectionException or IOException || WorkBriefSources.IsReadFailure(ex, ct))
            {
                ct.ThrowIfCancellationRequested();
                partial = true;
            }
        }
        var notice = daysRead == 0 ? "Work calendar unavailable."
            : partial ? "Only part of the work calendar could be checked." : null;
        return new(meetings.Values.ToArray(), notice);
    }

    private sealed record Slot(string Source, string Title, string Kind, DateTimeOffset Start, DateTimeOffset? End,
        bool Protected = false, bool Tentative = false, bool AllDay = false);

    internal static object Build(ClientClock clock, IReadOnlyList<ScheduleBlock> routine,
        IReadOnlyList<PersonalBriefEvent> personal, DateTimeOffset? personalSyncedAt, string? personalNotice,
        bool personalTruncated, WorkCoverage work)
    {
        var now = new DateTimeOffset(clock.UtcNow);
        var endOfDay = clock.TodayEndUtc;
        var slots = new List<Slot>();
        foreach (var item in personal.Where(e => !e.AllDay && e.EndsAt >= e.StartsAt))
            slots.Add(new("personal calendar", item.Title, "appointment", item.StartsAt,
                item.EndsAt == item.StartsAt ? null : item.EndsAt));
        foreach (var item in work.Meetings.Where(m => m.Busy))
        {
            if (MeetingInstant(item.Start, item.AllDay) is not { } start) continue;
            var end = MeetingInstant(item.End, item.AllDay);
            if (end <= start) continue;
            slots.Add(new("work calendar", item.Title, "meeting", start, end, Tentative: item.Tentative, AllDay: item.AllDay));
        }

        // Use Today's calendar precedence, including routine blocks resuming after appointments and
        // an omitted routine duration lasting until the next routine or midnight.
        var appointments = slots.Where(s => s.End.HasValue)
            .Select(s => new CalendarEvent { Title = s.Title, StartsAt = s.Start, EndsAt = s.End!.Value });
        var timeline = DayAgenda.Build(routine, appointments, clock.TodayStartUtc);
        foreach (var item in timeline.Where(a => a.Source == "routine"))
        {
            var start = clock.TodayStartUtc.AddMinutes(item.StartMinutes);
            var original = routine.Where(b => b.StartMinutes <= item.StartMinutes && b.Activity == item.Activity
                && b.Category.ToString() == item.Category).MaxBy(b => b.StartMinutes);
            slots.Add(new("routine", item.Activity, item.Category, start, start.AddMinutes(item.DurationMinutes), original?.Protected == true));
        }

        var active = slots.Where(s => s.Start <= now && s.End > now).ToList();
        var calendarNow = active.Where(s => s.Source != "routine").ToList();
        var possibleNow = slots.Where(s => s.Start <= now && s.End == null).ToList();
        var upcoming = slots.Where(s => s.Start > now && s.Start < endOfDay)
            .OrderBy(s => s.Start).ThenBy(s => s.Source == "routine").ToList();
        var current = calendarNow.Count > 0 ? calendarNow : active;
        var boundary = upcoming.Select(s => s.Start).Concat(current.Select(s => s.End!.Value))
            .Append(endOfDay).Min();
        int untilBoundary = (int)Math.Floor((boundary - now).TotalMinutes);

        var limitations = new List<string>();
        if (work.Notice != null) limitations.Add(work.Notice);
        if (personalNotice != null) limitations.Add(personalNotice);
        else if (!personalSyncedAt.HasValue) limitations.Add("Personal calendar sync time is unknown.");
        else if (personalSyncedAt < clock.TodayStartUtc) limitations.Add("Personal calendar was last synced before today.");
        if (personalTruncated) limitations.Add("Personal calendar results are incomplete.");
        if (possibleNow.Count > 0) limitations.Add("A calendar entry that has started has no recorded end.");

        string Local(DateTimeOffset time) => time.UtcDateTime.AddMinutes(-clock.OffsetMinutes)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        object Describe(Slot s) => new {
            s.Source, title = ChatDashboardArea.Clip(s.Title), category = s.Kind, allocation = Allocation(s), s.Protected,
            startLocal = Local(s.Start), endLocal = s.End is { } end ? Local(end) : null, s.Tentative, s.AllDay
        };
        return new {
            current = current.OrderByDescending(s => s.Protected).ThenByDescending(s => s.Start).Take(8).Select(Describe),
            possiblyStillInProgress = possibleNow.Take(4).Select(Describe),
            upcoming = upcoming.Take(6).Select(Describe),
            nextBoundaryLocal = Local(boundary), minutesUntilNextKnownBoundary = untilBoundary,
            unallocatedMinutesOnCalendarsAndRoutine = current.Count == 0 && limitations.Count == 0 ? (int?)untilBoundary : null,
            allDayPersonalItems = personal.Where(e => e.AllDay).Take(6).Select(e => ChatDashboardArea.Clip(e.Title)),
            personalCalendarSyncedAt = personalSyncedAt, limitations
        };
    }

    private static string Allocation(Slot s)
    {
        if (s.Source != "routine") return "calendar commitment";
        if (s.Title.Equals(RoutineRest.Label, StringComparison.OrdinalIgnoreCase)) return "recovery";
        if (s.Kind == "Work" || s.Title.Equals("Work", StringComparison.OrdinalIgnoreCase)) return "work within this block";
        if (s.Protected) return "protected routine";
        if (s.Kind is "Meal" or "Sleep") return "meal or rest";
        if (s.Title.Trim().ToLowerInvariant() is "free" or "free time" or "flex time" or "flexible time" or "open time")
            return "flexible time";
        return "scheduled activity";
    }

    // A work all-day date uses Dublin midnight; timed events already carry their UTC offset.
    private static DateTimeOffset? MeetingInstant(string? text, bool allDay)
    {
        if (allDay)
            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin) : null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant)
            ? instant : null;
    }
}
