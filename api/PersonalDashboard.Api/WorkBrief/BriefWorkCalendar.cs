using System.Globalization;

namespace PersonalDashboard.Api.WorkBrief;

public sealed record BriefWorkMeeting(string Title, DateTimeOffset StartsAt, bool Tentative)
{
    public DateTimeOffset? EndsAt { get; init; }
}

public sealed record BriefWorkCalendar(DateTimeOffset? CheckedAt, bool IsPartial, bool IsStale, List<BriefWorkMeeting> Meetings)
{
    internal static BriefWorkCalendar FromRead(WorkCalendarDay calendar, DateTimeOffset checkedAt)
    {
        // The source already removes cancelled entries and declined invitations and masks private titles.
        // All-day notices and transparent events have no timed commitment to attend.
        var upcoming = calendar.Meetings.Where(m => m.Busy && !m.AllDay)
            .Select(m => new BriefWorkMeeting(m.Title, DateTimeOffset.Parse(m.Start, CultureInfo.InvariantCulture), m.Tentative)
            {
                EndsAt = DateTimeOffset.TryParse(m.End, CultureInfo.InvariantCulture, out var end) ? end : null
            })
            .Where(m => m.StartsAt > checkedAt)
            .OrderBy(m => m.StartsAt).ThenBy(m => m.Title, StringComparer.Ordinal).ToList();
        return new(checkedAt, calendar.IsPartial, false, upcoming);
    }

    internal static BriefWorkCalendar AfterFailedRead(DateOnly day, BriefWorkCalendar? previous)
    {
        if (previous?.CheckedAt is { } time
            && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, WorkCalendar.Dublin).DateTime) == day)
            return previous with { IsStale = true };
        return new(null, false, false, []);
    }
}
