using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public class WorkCalendarTests
{
    private static readonly IConfiguration WorkAccount = new ConfigurationBuilder().Build();

    [Theory]
    [InlineData("2026-03-29", "2026-03-29T00:00:00Z", "2026-03-29T23:00:00Z")]
    [InlineData("2026-10-25", "2026-10-24T23:00:00Z", "2026-10-26T00:00:00Z")]
    public async Task Queries_primary_calendar_across_the_whole_Dublin_day(string date, string from, string until)
    {
        using var client = new HttpClient(new Feed(request => {
            var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
            Assert.Equal(DateTimeOffset.Parse(from), DateTimeOffset.Parse(query["timeMin"].ToString()));
            Assert.Equal(DateTimeOffset.Parse(until), DateTimeOffset.Parse(query["timeMax"].ToString()));
            Assert.Equal("Europe/Dublin", query["timeZone"].ToString());
            Assert.Equal("true", query["singleEvents"].ToString());
            Assert.DoesNotContain("description", query["fields"].ToString());
            Assert.DoesNotContain("email", query["fields"].ToString());
            return new { items = Array.Empty<object>() };
        }));
        var result = await WorkCalendar.ReadDayAsync(client, "test", DateOnly.Parse(date), default, WorkAccount);
        Assert.False(result.IsPartial);
        Assert.Empty(result.Meetings);
    }

    [Fact]
    public async Task Includes_overlapping_and_all_day_events_and_excludes_declines_cancellations_and_out_of_window_events()
    {
        var start = new { dateTime = "2026-04-04T22:30:00Z" };
        var end = new { dateTime = "2026-04-04T23:30:00Z" };
        using var client = new HttpClient(new Feed(request => {
            if (request.RequestUri!.Query.Contains("pageToken="))
                return new { items = new object[] {
                    new { id = "leave", summary = "Leave", start = new { date = "2026-04-01" }, end = new { date = "2026-04-06" } },
                    new { id = "expired", start = new { date = "2026-04-01" }, end = new { date = "2026-04-05" } },
                    new { id = "early", start, end = start },
                    new { id = "place", eventType = "workingLocation", start, end }
                } };
            return new { nextPageToken = "next", items = new object[] {
                new { id = "review", summary = "Night handover", start, end, transparency = "transparent",
                    attendees = new[] { new { self = true, responseStatus = "tentative" } },
                    htmlLink = "https://calendar.google.com.example.org/calendar/event?eid=bad" },
                new { id = "declined", start, end, attendees = new[] { new { self = true, responseStatus = "declined" } } },
                new { id = "cancelled", start, end, status = "cancelled" }
            } };
        }));
        var result = await WorkCalendar.ReadDayAsync(client, "test", new(2026, 4, 5), default, WorkAccount);
        Assert.False(result.IsPartial);
        Assert.Collection(result.Meetings, overnight => {
            Assert.Equal("Night handover", overnight.Title);
            Assert.Equal("2026-04-05T00:30:00+01:00", overnight.End);
            Assert.False(overnight.Busy);
            Assert.True(overnight.Tentative);
            Assert.Equal("https://calendar.google.com/calendar/r/day/2026/4/5", overnight.Url);
        }, allDay => {
            Assert.True(allDay.AllDay);
            Assert.True(allDay.Busy);
            Assert.Equal("2026-04-06", allDay.End);
        });
    }

    [Fact]
    public async Task Ignores_placeholder_end_when_Google_marks_the_end_time_unspecified()
    {
        using var client = new HttpClient(new Feed(request => {
            Assert.Contains("endTimeUnspecified", QueryHelpers.ParseQuery(request.RequestUri!.Query)["fields"].ToString());
            return new { items = new[] { new {
                id = "release", summary = "Release window", start = new { dateTime = "2026-04-05T13:00:00Z" },
                end = new { dateTime = "2026-04-05T14:00:00Z" }, endTimeUnspecified = true
            } } };
        }));
        var result = await WorkCalendar.ReadDayAsync(client, "test", new(2026, 4, 5), default, WorkAccount);
        var meeting = Assert.Single(result.Meetings);
        Assert.Equal("2026-04-05T14:00:00+01:00", meeting.Start);
        Assert.Null(meeting.End);
    }

    [Fact]
    public async Task Failed_later_page_retains_earlier_meetings_and_marks_availability_partial()
    {
        using var client = new HttpClient(new Feed(request => {
            if (request.RequestUri!.Query.Contains("pageToken=")) throw new HttpRequestException();
            return new { nextPageToken = "next", items = new[] {
                new { id = "one", summary = "Review", start = new { date = "2026-12-10" }, end = new { date = "2026-12-11" } }
            } };
        }));
        var result = await WorkCalendar.ReadDayAsync(client, "test", new(2026, 12, 10), default, WorkAccount);
        Assert.True(result.IsPartial);
        Assert.Single(result.Meetings);
    }

    [Fact]
    public async Task Personal_connection_reads_only_the_shared_calendar_and_masks_private_titles()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["PERSONAL_GOOGLE_ACCOUNT"] = "personal@example.test", ["SHARED_WORK_CALENDAR_ID"] = "work@example.test"
        }).Build();
        var role = "reader";
        using var client = new HttpClient(new Feed(request => {
            Assert.Equal("/calendar/v3/calendars/work@example.test/events", Uri.UnescapeDataString(request.RequestUri!.AbsolutePath));
            Assert.Equal("test", request.Headers.Authorization?.Parameter);
            var start = new { date = "2026-12-10" };
            var end = new { date = "2026-12-11" };
            return new { accessRole = role, items = new[] {
                new { id = "shared", visibility = "default", summary = "Team meeting", start, end },
                new { id = "masked", visibility = "private", summary = "Sensitive title", start, end }
            }};
        }));
        var day = new DateOnly(2026, 12, 10);
        var result = await WorkCalendar.ReadDayAsync(client, "test", day, default, config);
        Assert.Equal(new[] { "Team meeting", "Private event" }, result.Meetings.Select(m => m.Title));
        role = "freeBusyReader";
        await Assert.ThrowsAsync<WorkConnectionException>(() => WorkCalendar.ReadDayAsync(client, "test", day, default, config));
        config["SHARED_WORK_CALENDAR_ID"] = null;
        await Assert.ThrowsAsync<WorkConnectionException>(() => WorkCalendar.ReadDayAsync(client, "test", day, default, config));
    }

    private sealed class Feed(Func<HttpRequestMessage, object> read) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(read(request)) });
    }
}
