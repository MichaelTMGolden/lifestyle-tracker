using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.WorkBrief;

public sealed record PersonalBriefEvent(string Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool AllDay);
public sealed record PersonalBriefTodo(string Title, DateOnly Date, string Kind);
public sealed record PersonalBriefGoal(string Title, string Habit, int HabitId);
public sealed record PersonalBriefActivity(string Habit, int HabitId, DateOnly Date, int Minutes, bool Completed);
public sealed record PersonalBriefData(List<PersonalBriefEvent> Calendar, List<PersonalBriefTodo> Todos,
    List<PersonalBriefGoal> Goals, List<PersonalBriefActivity> Activity, DateTimeOffset? CalendarSyncedAt,
    string? CalendarNotice, List<string> Truncated);

internal static class PersonalBrief
{
    internal const string NoCalendar = "Connect a personal calendar feed under Settings → Connect and label it Personal.";
    private const int CalendarLimit = 16, TodoLimit = 12, GoalLimit = 12, ActivityLimit = 14;

    internal static async Task<PersonalBriefData> ReadAsync(AppDbContext db, IConfiguration config,
        DateOnly day, CancellationToken ct, IHttpClientFactory? clients = null)
    {
        var (calendar, lastSync, notice) = await CalendarAsync(db, config, day, ct, clients);
        var todos = await TodosAsync(db, day, ct);
        var goals = await db.SkillGoals.AsNoTracking()
            .Where(g => g.Placement == "focus" && g.DoneOn == null && !g.Habit!.Archived)
            .OrderBy(g => g.Habit!.Name).ThenBy(g => g.Id)
            .Select(g => new PersonalBriefGoal(g.Title, g.Habit!.Name, g.HabitId))
            .Take(GoalLimit + 1).ToListAsync(ct);
        var since = day.AddDays(-6);
        var activity = await db.HabitLogs.AsNoTracking()
            .Where(l => l.Date >= since && l.Date <= day && !l.Habit!.Archived && (l.Completed || l.Minutes > 0))
            .OrderByDescending(l => l.Date).ThenBy(l => l.Habit!.Name).ThenBy(l => l.HabitId)
            .Select(l => new PersonalBriefActivity(l.Habit!.Name, l.HabitId, l.Date, l.Minutes, l.Completed))
            .Take(ActivityLimit + 1).ToListAsync(ct);
        var truncated = new List<string>();
        void Limit<T>(List<T> rows, int limit, string section)
        {
            if (rows.Count <= limit) return;
            rows.RemoveRange(limit, rows.Count - limit);
            truncated.Add(section);
        }
        Limit(calendar, CalendarLimit, "calendar");
        Limit(todos, TodoLimit, "todos");
        Limit(goals, GoalLimit, "goals");
        Limit(activity, ActivityLimit, "activity");
        return new(calendar, todos, goals, activity, lastSync, notice, truncated);
    }

    internal static async Task<PersonalBriefData> RefreshTodosAsync(AppDbContext db, PersonalBriefData saved, DateOnly day, CancellationToken ct)
    {
        var current = await TodosAsync(db, day, ct);
        var truncated = saved.Truncated.Where(section => section != "todos").ToList();
        if (current.Count > TodoLimit) truncated.Add("todos");
        return saved with { Todos = current.Take(TodoLimit).ToList(), Truncated = truncated };
    }

    private static async Task<List<PersonalBriefTodo>> TodosAsync(AppDbContext db, DateOnly day, CancellationToken ct)
    {
        // Plan stores due dates as UTC midnight, even during summer time.
        var tomorrow = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var today = tomorrow.AddDays(-1);
        var tasks = await db.TodoItems.AsNoTracking()
            .Where(t => t.CompletedAt == null && (t.DueAt < tomorrow || t.PlannedFor <= day))
            .OrderByDescending(t => t.IsPriority)
            .ThenByDescending(t => t.PlannedFor == day || (t.DueAt >= today && t.DueAt < tomorrow))
            .ThenBy(t => t.Priority).ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new { t.Title, t.DueAt, t.PlannedFor })
            .Take(TodoLimit + 1).ToListAsync(ct);
        var due = tasks.Select(t => t.DueAt is { } deadline && deadline < tomorrow
            ? new PersonalBriefTodo(t.Title, DateOnly.FromDateTime(deadline.UtcDateTime), "due")
            : new PersonalBriefTodo(t.Title, t.PlannedFor!.Value, "planned")).ToList();
        var checklist = await db.DailyTodos.AsNoTracking()
            .Where(t => t.Date == day && !t.Done)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => new PersonalBriefTodo(t.Title, t.Date, "checklist"))
            .Take(TodoLimit + 1).ToListAsync(ct);
        // A long overdue backlog should not hide entries on today's checklist.
        return [.. due.Where(t => t.Date == day), .. checklist, .. due.Where(t => t.Date != day)];
    }

    internal static async Task<(List<PersonalBriefEvent>, DateTimeOffset?, string?)> CalendarAsync(
        AppDbContext db, IConfiguration config, DateOnly day, CancellationToken ct, IHttpClientFactory? clients,
        ClientClock? clientDay = null)
    {
        var feeds = (await ApiEndpoints.LoadGoogleFeedsAsync(db, migrateLegacy: clientDay == null))
            .Where(f => IsPersonalFeed(f, config)).DistinctBy(f => f.Id).ToList();
        if (feeds.Count == 0) return ([], null, NoCalendar);
        var tomorrow = day.AddDays(1);
        var dateStart = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var dateEnd = dateStart.AddDays(1);
        var localStart = clientDay?.TodayStartUtc ?? new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin));
        var localEnd = clientDay?.TodayEndUtc ?? new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(tomorrow.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin));
        var ids = feeds.Select(f => f.Id).ToArray();
        var events = new List<PersonalBriefEvent>();
        DateTimeOffset? checkedAt = null;
        if (clients != null)
        {
            // This client does not log the secret feed URL or follow redirects.
            using var client = clients.CreateClient("WorkBriefHttp");
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
            // Expand the union of the timed Dublin day and the UTC-anchored all-day date.
            var from = localStart < dateStart ? localStart : dateStart;
            var until = localEnd > dateEnd ? localEnd : dateEnd;
            using var slots = new SemaphoreSlim(3);
            var results = await Task.WhenAll(feeds.Select(async feed =>
            {
                await slots.WaitAsync(ct);
                try { return (feed.Id, Events: await ReadFeedAsync(client, feed, from, until, ct)); }
                finally { slots.Release(); }
            }));
            ids = results.Where(r => r.Events == null).Select(r => r.Id).ToArray();
            if (ids.Length < feeds.Count) checkedAt = DateTimeOffset.UtcNow;
            foreach (var e in results.Where(r => r.Events != null).SelectMany(r => r.Events!))
            {
                var start = e.AllDay ? dateStart : localStart;
                var end = e.AllDay ? dateEnd : localEnd;
                if (e.StartsAt < end && (e.StartsAt >= start || e.EndsAt > start))
                    events.Add(new(e.Title, e.StartsAt, e.EndsAt, e.AllDay));
            }
        }

        string? notice = null;
        if (ids.Length > 0)
        {
            var source = await db.DataSources.AsNoTracking()
                .SingleOrDefaultAsync(s => s.Kind == SourceKind.GoogleCalendar && s.Name == "Google Calendar", ct);
            if (clients != null)
                notice = $"{ids.Length} of {feeds.Count} personal calendar feeds could not be refreshed. " +
                    "Events for those feeds are from the last sync where available.";
            if (source?.LastSyncedAt == null)
                notice = clients == null ? "The personal calendar is waiting for its first sync." :
                    $"{ids.Length} of {feeds.Count} personal calendar feeds could not be refreshed and have no saved sync.";
            else
            {
                checkedAt ??= source.LastSyncedAt;
                var cached = await db.CalendarEvents.AsNoTracking()
                    // The sync prefixes each iCal UID with the eight-character feed ID and a colon.
                    .Where(e => e.DataSourceId == source.Id && e.ExternalId != null && e.ExternalId.Length > 8 &&
                        e.ExternalId.Substring(8, 1) == ":" && ids.Contains(e.ExternalId.Substring(0, 8)))
                    .Where(e => e.AllDay
                        ? e.StartsAt < dateEnd && (e.StartsAt >= dateStart || e.EndsAt > dateStart)
                        : e.StartsAt < localEnd && (e.StartsAt >= localStart || e.EndsAt > localStart))
                    .OrderByDescending(e => e.AllDay).ThenBy(e => e.StartsAt).ThenBy(e => e.Title).ThenBy(e => e.Id)
                    .Select(e => new PersonalBriefEvent(e.Title, e.StartsAt, e.EndsAt, e.AllDay))
                    .Take(CalendarLimit + 1).ToListAsync(ct);
                events.AddRange(cached);
            }
        }
        return (events.OrderByDescending(e => e.AllDay).ThenBy(e => e.StartsAt).ThenBy(e => e.Title).ToList(),
            checkedAt, notice);
    }

    private static async Task<List<CalendarEvent>?> ReadFeedAsync(HttpClient client, GoogleFeed feed,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        if (!Uri.TryCreate(feed.Url, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
            return null;
        try
        {
            var ics = await client.GetStringAsync(url, ct);
            if (!ics.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) ||
                !ics.Contains("END:VCALENDAR", StringComparison.OrdinalIgnoreCase)) return null;
            return GoogleCalendarSync.Parse(ics, 0, from.UtcDateTime, until.UtcDateTime);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            // A broken feed or invalid iCal must not reveal the private address or discard other feeds.
            return null;
        }
    }

    internal static bool IsPersonalFeed(GoogleFeed feed, IConfiguration config)
    {
        var labelWords = feed.Label.Split([' ', '-', '_', '/', '·', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        bool LabelHas(string word) => labelWords.Contains(word, StringComparer.OrdinalIgnoreCase);
        string? calendarId = null;
        if (Uri.TryCreate(feed.Url, UriKind.Absolute, out var url) &&
            (url.Host == "calendar.google.com" || url.Host == "www.google.com"))
        {
            // Google embeds the calendar owner in /calendar/ical/{owner}/… .
            var segments = url.AbsolutePath.Split('/');
            if (segments.Length > 3 && segments[1] == "calendar" && segments[2] == "ical")
                calendarId = Uri.UnescapeDataString(segments[3]);
        }
        bool Matches(string? left, string? right) => !string.IsNullOrWhiteSpace(left) &&
            string.Equals(left, right?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (LabelHas("work") || Matches(calendarId, config["SHARED_WORK_CALENDAR_ID"]) ||
            Matches(calendarId, config["WORK_GMAIL_ACCOUNT"])) return false;
        return LabelHas("personal") || Matches(calendarId, config["PERSONAL_GOOGLE_ACCOUNT"]);
    }
}
