using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace PersonalDashboard.Api.DayPlanning;

// A snooze is feedback about a suggestion, never a change to the underlying task.
internal sealed record SuggestionFeedback(DateOnly LastSkipped, int DaysSkipped, DateOnly? PauseUntil = null);

// Only the model's ordering, evidence fingerprints and explicit preferences are stored.
// Every response is rebuilt from the live set of eligible dashboard records.
internal sealed record SavedPlan(DateOnly Day)
{
    public DateTimeOffset? LastAttempt { get; init; }
    public DateTimeOffset? GeneratedAt { get; init; }
    public PlanPick[] Picks { get; init; } = [];
    public Dictionary<string, string> Fingerprints { get; init; } = [];
    public string[] Pins { get; init; } = [];
    public string[] Deferred { get; init; } = [];
    public string? Selected { get; init; }
    public string? KeepCurrent { get; init; }
    public DateTimeOffset? ShortUntil { get; init; }
    public DateTimeOffset? BusyUntil { get; init; }
    public bool Lighter { get; init; }
    [JsonIgnore] public Dictionary<string, SuggestionFeedback> Feedback { get; init; } = [];
}

internal sealed record DayAction(string Action, DateOnly Day, string? Id = null);
internal sealed record DayItem(string Id, string Kind, string SourceId, string Title, string Detail, int Minutes,
    string Reason, string When, bool Pinned, bool Urgent, bool Fits, bool TracksTime, int? GoalId, bool Ai,
    bool CheckIn = false, DateOnly? PauseUntil = null, bool OutsideWork = false, string? SourceUrl = null);
internal sealed record DayView(DateOnly Day, DateTimeOffset? GeneratedAt, DateTimeOffset? LastAttempt, bool NeedsPlan,
    DayItem? Current, DayItem[] Later, DayItem[] Aside, PlanEvent[] Events,
    string? CalendarNotice, int Available, string? LightDayMode, bool Lighter, bool Short,
    DateTimeOffset? BusyUntil, string? ActiveTimer, string? Message = null, bool Gentle = false);

internal static class DayPlan
{
    internal static bool Snoozed(SavedPlan plan, PlanCandidate c) =>
        !c.Urgent && !plan.Pins.Contains(c.Id) &&
        (plan.Deferred.Contains(c.Id) || plan.Feedback.GetValueOrDefault(c.Id)?.PauseUntil > plan.Day);

    internal static string Stamp(PlanCandidate c) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{c.Kind}\n{c.Title}\n{c.GoalId}\n{c.Detail}")))[..20];

    internal static bool NeedsPlan(SavedPlan plan, ClientClock clock)
    {
        if (plan.Day != clock.Today) return true;
        var dublin = TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkBrief.WorkCalendar.Dublin);
        if (dublin.Hour < 8) return false; // no automatic model call before the morning brief
        return plan.LastAttempt == null || plan.LastAttempt < TimeZoneInfo.ConvertTimeToUtc(
            dublin.Date.AddHours(8), WorkBrief.WorkCalendar.Dublin);
    }

    private static int Part(string when, int hour) => when switch
    {
        "Morning" when hour >= 12 => 1,
        "Afternoon" or "After lunch" when hour < 12 => 2,
        "Evening" when hour < 17 => 3,
        _ => 0
    };

    internal static DayView Build(PlanInputs input, SavedPlan saved, ClientClock clock)
    {
        var now = new DateTimeOffset(clock.UtcNow);
        if (saved.Day != clock.Today) saved = new(clock.Today);
        var events = input.Events.Where(e => e.EndsAt > now || e.StartsAt >= now)
            .OrderBy(e => e.StartsAt).ThenByDescending(e => e.EndsAt).ToArray();
        var busy = saved.BusyUntil > now ? saved.BusyUntil : null;
        var limited = saved.ShortUntil > now;
        var light = saved.Lighter || input.LightDayMode != null;
        var occupied = events.Any(e => e.StartsAt <= now && e.EndsAt >= now);
        var until = events.Length == 0 ? clock.TodayEndUtc : events[0].StartsAt;
        var available = occupied || busy != null || input.ActiveTimer != null ? 0 :
            Math.Clamp((int)Math.Floor((until - now).TotalMinutes) - (events.Length > 0 ? 5 : 0), 0, limited ? 10 : 120);

        var order = saved.Picks.Select((pick, index) => (pick, index)).ToDictionary(x => x.pick.Id);
        var ranked = input.Candidates.DistinctBy(c => c.Id).Select(c =>
        {
            var (candidate, index) = order.GetValueOrDefault(c.Id);
            var pick = saved.Fingerprints.GetValueOrDefault(c.Id) == Stamp(c) ? candidate : null;
            var pinned = saved.Pins.Contains(c.Id);
            var urgent = c.Urgent;
            var minutes = Math.Clamp(pick?.Minutes ?? c.Minutes, 1, 120);
            // A short gap does not turn a future suggestion into an instruction to squeeze it in.
            if ((limited || input.Gentle) && (c.TracksTime || c.Kind == "backlog"))
                minutes = Math.Min(10, minutes);
            var part = pick?.When ?? "Anytime";
            var when = Part(part, clock.LocalNow.Hour) == 1 || (part == "Afternoon" && clock.LocalNow.Hour >= 17)
                ? "Later today" : part;
            var feedback = saved.Feedback.GetValueOrDefault(c.Id);
            var paused = feedback?.PauseUntil > clock.Today ? feedback.PauseUntil : null;
            var absent = !urgent && !pinned && (light || Snoozed(saved, c));
            var label = c.Starter ?? (c.Kind == "habit" ? "A habit in your current focus." :
                c.Work ? "A follow-up in your daily brief." : "On your list for today.");
            // Respect deliberate selections. During weekday work hours (08:00–18:00), unanswered or
            // uninvestigated work open questions take priority ahead of personal creative/music habits;
            // outside work hours and on weekends they step aside automatically.
            var outsideWork = c.Work && (clock.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                clock.LocalNow.Hour is < 8 or >= 18);
            bool activeWorkQuestion = !outsideWork && c.Work && c.WorkPriorityTier > 0;
            var checkIn = !urgent && !pinned && feedback is { DaysSkipped: >= 2 } && paused == null;
            var item = new DayItem(c.Id, c.Kind, c.SourceId, c.Title, c.Detail, minutes,
                pick?.Reason ?? label, when, pinned, urgent, available >= minutes, c.TracksTime, c.GoalId, pick != null,
                checkIn, paused, outsideWork && !pinned, c.SourceUrl);
            var priority = c.Id == saved.Selected ? 0 : urgent ? 1 : item.OutsideWork ? 8 :
                c.Id == saved.KeepCurrent && saved.Pins.Length > 0 ? 2 : pinned ? 3 :
                activeWorkQuestion ? 4 : pick != null ? 5 :
                c.Kind == "backlog" ? 7 : 6;
            return (item, absent, priority, workTier: c.WorkPriorityTier, slot: Part(part, clock.LocalNow.Hour),
                rank: pick == null ? int.MaxValue : index, normal: c.Minutes);
        }).OrderBy(x => x.priority).ThenByDescending(x => x.workTier).ThenBy(x => x.slot).ThenBy(x => x.rank).ToArray();

        var open = ranked.Where(x => !x.absent).ToArray();
        var eligible = open.Where(x => (!limited || x.item.Minutes <= 10) && x.priority < 8 &&
            (!light || x.item.Urgent || x.priority == 0));
        // Current means the next idea. Fits governs immediate starts only. Only an explicit
        // time limit changes the ranking to favour a naturally short option.
        var current = eligible.OrderBy(x => limited ? Math.Min(x.priority, 5) : x.priority)
            .ThenBy(x => limited && x.normal > 10)
            .ThenByDescending(x => x.workTier)
            .Select(x => x.item).FirstOrDefault();
        var canRank = input.Candidates.Any(c => !Snoozed(saved, c));
        return new(clock.Today, saved.GeneratedAt, saved.LastAttempt, !input.AwaitingBrief && NeedsPlan(saved, clock) && canRank,
            current, open.Where(x => x.item != current).Select(x => x.item).ToArray(),
            ranked.Where(x => x.absent).Select(x => x.item).ToArray(), events, input.CalendarNotice,
            available, input.LightDayMode, saved.Lighter, limited, busy, input.ActiveTimer, Gentle: input.Gentle);
    }

    internal static SavedPlan? Adjust(SavedPlan plan, DayView view, DayAction action, DateTimeOffset now)
    {
        var id = action.Id;
        var item = view.Later.Concat(view.Aside).Append(view.Current).FirstOrDefault(x => x?.Id == id);
        Dictionary<string, SuggestionFeedback> Feedback(string key, bool skip = false, bool pause = false)
        {
            var changed = new Dictionary<string, SuggestionFeedback>(plan.Feedback);
            if (skip)
            {
                var previous = changed.GetValueOrDefault(key);
                var count = previous == null ? 1 : previous.DaysSkipped + (previous.LastSkipped < plan.Day ? 1 : 0);
                changed[key] = new(plan.Day, Math.Min(2, count), pause ? plan.Day.AddDays(7) : null);
            }
            else changed.Remove(key);
            return changed;
        }
        return action.Action switch
        {
            "pin" when item != null => plan with {
                Pins = [.. plan.Pins.Append(item.Id).Distinct().TakeLast(64)],
                Deferred = [.. plan.Deferred.Except([item.Id])],
                Feedback = Feedback(item.Id),
                KeepCurrent = view.Current?.Id },
            "unpin" when item != null => plan with { Pins = [.. plan.Pins.Except([item.Id])] },
            "defer" or "pause" when item is { Pinned: false, Urgent: false } && !view.Aside.Contains(item) => plan with {
                Deferred = [.. plan.Deferred.Append(item.Id).Distinct().TakeLast(64)],
                Feedback = Feedback(item.Id, true, action.Action == "pause"),
                KeepCurrent = id == plan.KeepCurrent ? null : plan.KeepCurrent,
                Selected = id == plan.Selected ? null : plan.Selected },
            "restore" when item != null => plan with { Deferred = [.. plan.Deferred.Except([item.Id])],
                Feedback = Feedback(item.Id) },
            "choose" when item != null && (!view.Short || item.Minutes <= 10) && !view.Aside.Contains(item) =>
                plan with { Selected = item.Id, Feedback = Feedback(item.Id) },
            "short" => plan with { ShortUntil = now.AddMinutes(10), Selected = null, KeepCurrent = null },
            "unlimit" => plan with { ShortUntil = null, Selected = null },
            "call" => plan with { BusyUntil = now.AddMinutes(30), Selected = null, KeepCurrent = null },
            "free" => plan with { BusyUntil = null, Selected = null, ShortUntil = null },
            "light" => plan with { Lighter = true, Selected = null, KeepCurrent = null, ShortUntil = null },
            "usual" => plan with { Lighter = false, Selected = null },
            _ => null
        };
    }
}
