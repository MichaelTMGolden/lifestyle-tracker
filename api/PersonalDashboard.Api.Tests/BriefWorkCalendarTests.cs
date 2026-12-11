using System.Text.Json;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class BriefWorkCalendarTests
{
    [Fact]
    public void Stores_only_future_busy_timed_meetings_with_the_actual_title_and_time()
    {
        var checkedAt = DateTimeOffset.Parse("2026-07-14T08:00:00+01:00");
        static WorkMeeting Meeting(string title, string start, bool busy = true, bool tentative = false, bool allDay = false) =>
            new(title, start, null, allDay, busy, tentative, "provider-private-id", "provider-private-url");
        var snapshot = BriefWorkCalendar.FromRead(new([
            Meeting("Review", "2026-07-14T14:00:00+01:00", tentative: true),
            Meeting("All day", "2026-07-14", allDay: true),
            Meeting("FYI", "2026-07-14T10:00:00+01:00", busy: false),
            Meeting("Started", "2026-07-14T08:00:00+01:00"),
            Meeting("Earlier", "2026-07-14T07:30:00+01:00"),
            Meeting("Stand-up", "2026-07-14T09:00:00+01:00")], true), checkedAt);
        Assert.True(snapshot.IsPartial);
        Assert.False(snapshot.IsStale);
        Assert.Collection(snapshot.Meetings,
            item => Assert.Equal("Stand-up", item.Title),
            item => {
                Assert.Equal("Review", item.Title);
                Assert.Equal(DateTimeOffset.Parse("2026-07-14T13:00:00Z"), item.StartsAt);
                Assert.True(item.Tentative);
            });
        Assert.DoesNotContain("provider-private", JsonSerializer.Serialize(snapshot));
    }

    [Fact]
    public void Failed_refresh_only_reuses_same_Dublin_day_and_keeps_partial_status_and_original_timestamp()
    {
        var checkedAt = DateTimeOffset.Parse("2026-07-13T23:15:00Z"); // 14 July in Dublin.
        var previous = new BriefWorkCalendar(checkedAt, true, false, [new("Review", checkedAt.AddHours(12), false)]);
        var fallback = BriefWorkCalendar.AfterFailedRead(new(2026, 7, 14), previous);
        Assert.True(fallback.IsStale);
        Assert.True(fallback.IsPartial);
        Assert.Equal(checkedAt, fallback.CheckedAt);
        Assert.Single(fallback.Meetings);
        var noCache = BriefWorkCalendar.AfterFailedRead(new(2026, 7, 15), previous);
        Assert.Null(noCache.CheckedAt);
        Assert.Empty(noCache.Meetings);
    }
}
