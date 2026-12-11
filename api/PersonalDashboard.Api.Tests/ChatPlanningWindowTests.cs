using System.Text.Json;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.WorkBrief;
using Xunit;

namespace PersonalDashboard.Api.Tests;

public sealed class ChatPlanningWindowTests
{
    private static ClientClock Clock(int hour, int minute = 0, int offset = 0) =>
        new(offset) { UtcNow = new DateTime(2026, 12, 11, hour, minute, 0, DateTimeKind.Utc) };

    private static WorkMeeting Meeting(string title, string start, string? end, bool busy = true,
        bool tentative = false, bool allDay = false) => new(title, start, end, allDay, busy, tentative, title, "");

    private static JsonElement Build(ClientClock clock, List<ScheduleBlock>? routine = null,
        List<PersonalBriefEvent>? personal = null, List<WorkMeeting>? work = null, string? workNotice = null,
        string? personalNotice = null, bool truncated = false, DateTimeOffset? synced = null) =>
        JsonSerializer.SerializeToElement(ChatPlanningWindow.Build(clock, routine ?? [], personal ?? [],
            synced ?? clock.TodayStartUtc, personalNotice, truncated, new(work ?? [], workNotice)), JsonSerializerOptions.Web);

    [Fact]
    public void Live_meeting_interrupts_routine_and_it_resumes_until_personal_appointment()
    {
        var clock = Clock(10, 15, -120); // 12:15 on device
        List<ScheduleBlock> routine = [new() {
            Activity = "Deep work", Category = ScheduleCategory.Work, StartMinutes = 11 * 60, Protected = true
        }];
        List<WorkMeeting> meetings = [Meeting("Design review", "2026-12-11T10:00:00Z", "2026-12-11T10:30:00Z", tentative: true),
            Meeting("FYI", "2026-12-11T10:00:00Z", "2026-12-11T13:00:00Z", busy: false)];
        List<PersonalBriefEvent> personal = [new("Appointment", clock.TodayStartUtc.AddHours(13), clock.TodayStartUtc.AddHours(14), false)];
        var covered = Build(clock, routine, personal, meetings);
        Assert.Equal("Design review", covered.GetProperty("current")[0].GetProperty("title").GetString());
        Assert.True(covered.GetProperty("current")[0].GetProperty("tentative").GetBoolean());
        Assert.Equal("2026-12-11 12:30", covered.GetProperty("nextBoundaryLocal").GetString());
        Assert.Equal("Deep work", covered.GetProperty("upcoming")[0].GetProperty("title").GetString());
        var after = Build(Clock(10, 30, -120), routine, personal, meetings);
        Assert.Equal("Deep work", after.GetProperty("current")[0].GetProperty("title").GetString());
        Assert.True(after.GetProperty("current")[0].GetProperty("protected").GetBoolean());
        Assert.Equal("work within this block", after.GetProperty("current")[0].GetProperty("allocation").GetString());
        Assert.Equal(30, after.GetProperty("minutesUntilNextKnownBoundary").GetInt32());
        Assert.Equal("Appointment", after.GetProperty("upcoming")[0].GetProperty("title").GetString());
        Assert.DoesNotContain("FYI", after.GetRawText());
    }

    [Fact]
    public void Unknown_end_and_incomplete_sources_prevent_a_false_availability_claim()
    {
        var clock = Clock(10);
        List<WorkMeeting> work = [Meeting("Earlier meeting", "2026-12-11T09:30:00Z", null)];
        var result = Build(clock, work: work, workNotice: "Only part of the work calendar could be checked.",
            truncated: true, synced: clock.TodayStartUtc.AddMinutes(-1));
        Assert.Empty(result.GetProperty("current").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").ValueKind);
        Assert.Equal("Earlier meeting", result.GetProperty("possiblyStillInProgress")[0].GetProperty("title").GetString());
        Assert.Equal(4, result.GetProperty("limitations").GetArrayLength());
        var missing = Build(clock, personalNotice: "The personal calendar is waiting for its first sync.");
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").ValueKind);
    }

    [Fact]
    public void Uses_only_time_left_and_keeps_all_day_personal_context_off_the_timed_agenda()
    {
        var clock = Clock(15, 20);
        List<PersonalBriefEvent> personal = [
            new("Birthday", clock.TodayStartUtc, clock.TodayEndUtc, true),
            new("Earlier appointment", clock.TodayStartUtc.AddHours(9), clock.TodayStartUtc.AddHours(10), false),
            new("Collect parcel", clock.TodayStartUtc.AddHours(16), clock.TodayStartUtc.AddHours(17), false)];
        var result = Build(clock, personal: personal);
        Assert.Equal("Birthday", result.GetProperty("allDayPersonalItems")[0].GetString());
        Assert.DoesNotContain("Earlier appointment", result.GetRawText());
        Assert.Equal(40, result.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").GetInt32());
    }

    [Fact]
    public void Personal_feed_entry_without_an_end_still_bounds_next_action()
    {
        var clock = Clock(18, 30);
        var start = clock.TodayStartUtc.AddHours(19);
        List<PersonalBriefEvent> personal = [new("Pickup", start, start, false)];
        var before = Build(clock, personal: personal);
        Assert.Equal(30, before.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").GetInt32());
        var atStart = Build(Clock(19), personal: personal);
        Assert.Equal("Pickup", atStart.GetProperty("possiblyStillInProgress")[0].GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, atStart.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").ValueKind);
    }

    [Fact]
    public async Task Travelling_reads_adjacent_Dublin_days_and_respects_exclusive_all_day_end()
    {
        var clock = Clock(23, 45, 300); // 18:45 in UTC-5, tomorrow's Dublin midnight is 19:00 local.
        var read = new List<DateOnly>();
        var eventTomorrow = Meeting("Office closed", "2026-12-12", "2026-12-13", allDay: true);
        var agenda = await ChatPlanningWindow.ReadWorkAsync(clock, (day, _) => {
            read.Add(day);
            return Task.FromResult(new WorkCalendarDay([eventTomorrow], false));
        }, default);
        Assert.Equal([new DateOnly(2026, 12, 11), new DateOnly(2026, 12, 12)], read);
        Assert.Single(agenda.Meetings);
        var result = Build(clock, work: agenda.Meetings.ToList());
        Assert.Equal(15, result.GetProperty("unallocatedMinutesOnCalendarsAndRoutine").GetInt32());
        Assert.Equal("Office closed", result.GetProperty("upcoming")[0].GetProperty("title").GetString());
        var ended = Build(clock with { UtcNow = clock.UtcNow.AddDays(2) }, work: [eventTomorrow]);
        Assert.Empty(ended.GetProperty("current").EnumerateArray());
    }

    [Fact]
    public async Task Work_lookup_keeps_partial_days_and_masks_failure_details()
    {
        var clock = Clock(23, 45, 300);
        var partial = await ChatPlanningWindow.ReadWorkAsync(clock, (day, _) => day.Day == 11
            ? Task.FromResult(new WorkCalendarDay([Meeting("Review", "2026-12-11T23:30:00Z", "2026-12-12T00:05:00Z")], false))
            : throw new HttpRequestException("private-provider-details"), default);
        Assert.Single(partial.Meetings);
        Assert.Equal("Only part of the work calendar could be checked.", partial.Notice);
        var unavailable = await ChatPlanningWindow.ReadWorkAsync(clock, (_, _) =>
            throw new WorkConnectionException(503, "private-provider-details"), default);
        Assert.Equal("Work calendar unavailable.", unavailable.Notice);
    }
}
