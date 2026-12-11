using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed record WorkMeeting(string Title, string Start, string? End, bool AllDay, bool Busy, bool Tentative,
    [property: JsonIgnore] string Id, [property: JsonIgnore] string Url);
internal sealed record WorkCalendarDay(IReadOnlyList<WorkMeeting> Meetings, bool IsPartial);

internal static class WorkCalendar
{
    internal static readonly TimeZoneInfo Dublin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Dublin");
    private const int MaxMeetings = 64;

    internal static bool UsesPersonalAccount(IConfiguration config) =>
        config["PERSONAL_GOOGLE_ACCOUNT"] != null || config["SHARED_WORK_CALENDAR_ID"] != null ||
        config["PERSONAL_GOOGLE_CLIENT_ID"] != null || config["PERSONAL_GOOGLE_CLIENT_SECRET"] != null;

    internal static string? SharedId(IConfiguration config)
    {
        var id = config["SHARED_WORK_CALENDAR_ID"]?.Trim();
        var account = config["PERSONAL_GOOGLE_ACCOUNT"]?.Trim();
        if (!MailAddress.TryCreate(id, out var calendar) || calendar.Address != id ||
            !MailAddress.TryCreate(account, out var personal) || personal.Address != account ||
            string.Equals(id, account, StringComparison.OrdinalIgnoreCase)) return null;
        return id;
    }

    internal static async Task<WorkCalendarDay> ReadDayAsync(HttpClient client, string token, DateOnly day, CancellationToken ct, IConfiguration config)
    {
        var shared = UsesPersonalAccount(config);
        var id = shared ? SharedId(config) ?? throw new WorkConnectionException(503, "Configure the shared work calendar in Settings → Connect.") : "primary";
        var endpoint = $"https://www.googleapis.com/calendar/v3/calendars/{Uri.EscapeDataString(id)}/events";
        static DateTime MidnightUtc(DateOnly date) => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Dublin);
        var from = MidnightUtc(day);
        var until = MidnightUtc(day.AddDays(1));
        var query = new Dictionary<string, string?> {
            ["timeMin"] = from.ToString("O"), ["timeMax"] = until.ToString("O"), ["timeZone"] = Dublin.Id,
            ["singleEvents"] = "true", ["orderBy"] = "startTime", ["showDeleted"] = "false",
            ["maxResults"] = MaxMeetings.ToString(CultureInfo.InvariantCulture), ["maxAttendees"] = "1",
            ["fields"] = "accessRole,nextPageToken,items(id,summary,visibility,start(date,dateTime),end(date,dateTime),endTimeUnspecified,status,transparency,eventType,attendees(self,responseStatus),htmlLink)"
        };
        var meetings = new Dictionary<string, WorkMeeting>(StringComparer.Ordinal);
        var partial = false;
        for (var page = 0; page < 4; page++)
        {
            var url = QueryHelpers.AddQueryString(endpoint, query);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                using var data = await WorkBriefSources.ReadDocumentAsync(response, ct);
                if (shared && data.RootElement.Str("accessRole") is not ("reader" or "writer" or "owner"))
                    throw new WorkConnectionException(409, "Share the work calendar with your personal Google account using See all event details.");
                // Google may omit an empty repeated field in a partial response.
                IEnumerable<JsonElement> items = data.RootElement.TryGetProperty("items", out var rows) ? rows.EnumerateArray() : [];
                foreach (var item in items)
                {
                    WorkMeeting? meeting;
                    try { meeting = ParseMeeting(item, day, from, until, shared); }
                    catch (JsonException) { partial = true; continue; }
                    if (meeting is null || meetings.ContainsKey(meeting.Id)) continue;
                    if (meetings.Count == MaxMeetings) return new(meetings.Values.ToArray(), true);
                    meetings.Add(meeting.Id, meeting);
                }
                var next = data.RootElement.Str("nextPageToken");
                if (next.Length == 0) return new(meetings.Values.ToArray(), partial);
                query["pageToken"] = next;
            }
            catch (Exception ex) when (page > 0 && WorkBriefSources.IsReadFailure(ex, ct))
            {
                return new(meetings.Values.ToArray(), true);
            }
        }
        return new(meetings.Values.ToArray(), true);
    }

    private static WorkMeeting? ParseMeeting(JsonElement item, DateOnly day, DateTimeOffset from, DateTimeOffset until, bool shared)
    {
        if (item.Str("status") == "cancelled" || item.Str("eventType") is "workingLocation" or "birthday") return null;
        var owner = item.Array("attendees").FirstOrDefault(a => a.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.True);
        var rsvp = owner.Str("responseStatus");
        if (rsvp == "declined") return null;
        var id = item.Str("id");
        if (id.Length == 0 || !item.TryGetProperty("start", out var start)) throw new JsonException();
        item.TryGetProperty("end", out var end);
        var endUnknown = item.TryGetProperty("endTimeUnspecified", out var unspecified) && unspecified.ValueKind == JsonValueKind.True;
        string startText;
        string? endText;
        var allDay = start.Str("date").Length > 0;
        if (allDay)
        {
            var first = ReadDate(start);
            var last = endUnknown ? (DateOnly?)null : ReadDate(end);
            if (day < first || day >= last) return null;
            startText = start.Str("date");
            endText = endUnknown ? null : end.Str("date");
        }
        else
        {
            var first = ReadInstant(start);
            var last = endUnknown ? (DateTimeOffset?)null : ReadInstant(end);
            if (first >= until || last <= from) return null;
            startText = LocalTime(first);
            endText = last.HasValue ? LocalTime(last.Value) : null;
        }
        var masked = shared && item.Str("visibility") is "private" or "confidential";
        var title = masked ? "Private event" : item.Str("summary").Trim();
        if (title.Length == 0) title = "Untitled calendar event";
        return new(title[..Math.Min(title.Length, 240)], startText, endText, allDay,
            item.Str("transparency") != "transparent", rsvp is "tentative" or "needsAction" || item.Str("status") == "tentative",
            id, SourceUrl(item.Str("htmlLink"), day));
    }

    private static DateOnly ReadDate(JsonElement value) =>
        DateOnly.TryParseExact(value.Str("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new JsonException();
    private static DateTimeOffset ReadInstant(JsonElement value) =>
        DateTimeOffset.TryParse(value.Str("dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant)
            ? instant : throw new JsonException();
    private static string LocalTime(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, Dublin).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static string SourceUrl(string link, DateOnly day)
    {
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && uri.IdnHost is "calendar.google.com" or "www.google.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.AbsolutePath == "/calendar/event" && QueryHelpers.ParseQuery(uri.Query).TryGetValue("eid", out var ids)
            && ids.Count == 1 && ids[0] is { Length: > 0 and <= 2000 } eid && eid.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '='))
            return QueryHelpers.AddQueryString("https://calendar.google.com/calendar/event", "eid", eid);
        return $"https://calendar.google.com/calendar/r/day/{day.Year}/{day.Month}/{day.Day}";
    }
}
