using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatDayOverview
{
    internal static async Task<object> ReadAsync(AppDbContext db, ClientClock clock,
        IHttpClientFactory clients, IConfiguration config, CancellationToken ct,
        Func<DateOnly, CancellationToken, Task<WorkCalendarDay>>? readWorkDay = null,
        IWorkTokenSource? tokens = null, object? ghostPractice = null)
    {
        var day = clock.Today;
        var truncatedSections = new List<string>();
        IEnumerable<T> Limit<T>(IReadOnlyList<T> values, int count, string section)
        {
            if (values.Count > count) truncatedSections.Add(section);
            return values.Take(count);
        }

        // Use the same tracker checks and agent overlay as the First work block on Today.
        var work = await WorkBriefEndpoints.ReadLatestAsync(db, clients, config, ct, TimeSpan.FromSeconds(12));
        var dublinDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkCalendar.Dublin));
        var workBrief = work == null ? null : new {
            work.Day, work.RefreshedAt, work.WorkRefreshedAt, stale = work.Day != dublinDay,
            firstWorkBlock = WorkItem(work.First),
            youOwe = Limit(YouOwe(work), 14, "workBrief.youOwe").Select(WorkItem).ToArray(),
            openWorkPromises = Limit(work.Promises, 16, "workBrief.openWorkPromises")
                .Select(p => new { title = Clip(p.Title), fromItem = Clip(p.SourceTitle), p.CreatedAt }).ToArray(),
            trackedLinks = Limit(work.TrackedLinks, 16, "workBrief.trackedLinks")
                .Select(l => new { title = Clip(l.Title), l.CreatedAt }).ToArray(),
            waitingOn = Limit(work.Waiting, 10, "workBrief.waitingOn").Select(WorkItem).ToArray(),
            verifiedSlackFollowUps = Limit(work.VerifiedSlackFollowUps, 12, "workBrief.verifiedSlackFollowUps").ToArray(),
            inProgress = Limit(work.InProgress, 18, "workBrief.inProgress").Select(WorkItem).ToArray(),
            finishedByAgents = Limit(work.AgentFinished, 8, "workBrief.finishedByAgents").Select(WorkItem).ToArray(),
            warnings = Limit(work.Warnings, 8, "workBrief.warnings").Select(w => Clip(w, 200)).ToArray()
        };

        // These are saved minutes, including an explicit zero for an unlogged active habit.
        // An open timer is separate until its session is stopped and credited.
        var habits = await ApiEndpoints.HabitRowsAsync(db, day);
        var timers = await db.HabitTimers.AsNoTracking().Select(t => new { t.HabitId, t.StartedAt, t.GoalTitle })
            .ToDictionaryAsync(t => t.HabitId, ct);
        // A running session takes precedence even if this owner has many active habits.
        var habitsToday = Limit(habits.OrderByDescending(h => timers.ContainsKey(h.Id)).ToList(), 50, "habitsToday").Select(h => new {
            name = Clip(h.Name), loggedMinutes = h.MinutesToday, done = h.DoneToday, h.TracksTime,
            runningSince = timers.GetValueOrDefault(h.Id)?.StartedAt,
            runningGoal = Clip(timers.GetValueOrDefault(h.Id)?.GoalTitle), h.CurrentStreak
        }).ToArray();

        // The schedule is still available for an explicit lookup. For suggestions use only
        // the resolved protected/recovery times from DayPlanReader, never the old template.
        var choosingNext = readWorkDay != null;
        var routineBlocks = choosingNext ? [] : await ApiEndpoints.ReadDayRoutineAsync(db, day);
        var overlaps = routineBlocks.Count == 0 ? [] : await db.CalendarEvents.AsNoTracking()
            .Where(e => e.StartsAt < clock.TodayEndUtc && e.EndsAt > clock.TodayStartUtc)
            .Select(e => new Domain.CalendarEvent { Title = "", StartsAt = e.StartsAt, EndsAt = e.EndsAt }).ToListAsync(ct);
        var routine = Limit(routineBlocks, 48, "routine").Select(b => new {
            startMinutesSinceMidnight = b.StartMinutes, b.DurationMinutes, activity = Clip(b.Activity),
            category = b.Category.ToString(), b.Protected,
            overlappedByCalendar = SchedulePrecedence.IsOverlapped(b.StartMinutes, b.DurationMinutes, clock.TodayStartUtc, overlaps)
        }).ToArray();

        // Plan stores due dates as UTC-anchored dates. PlannedFor and checklist dates are device-local dates.
        var tomorrow = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var taskRows = await db.TodoItems.AsNoTracking()
            .Where(t => t.CompletedAt == null && (t.PlannedFor <= day || t.DueAt < tomorrow ||
                (t.IsPriority && (!choosingNext || t.PlannedFor == null))))
            .OrderByDescending(t => t.IsPriority).ThenByDescending(t => t.PlannedFor == day)
            .ThenBy(t => t.Priority).ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new { t.Title, t.PlannedFor, t.DueAt, t.IsPriority })
            .Take(25).ToListAsync(ct);
        var openTodos = Limit(taskRows, 24, "openTodos").Select(t => new {
            title = Clip(t.Title), t.PlannedFor, dueDate = t.DueAt is { } due ? DateOnly.FromDateTime(due.UtcDateTime) : (DateOnly?)null,
            t.IsPriority
        }).ToArray();
        var checklistRows = await ApiEndpoints.DailyTodosAsync(db, day);
        var checklist = Limit(checklistRows, 24, "checklist").Select(t => new { title = Clip(t.Title), t.Done }).ToArray();
        var pendingRows = await DailyPlanningEndpoints.PendingAsync(db, day);
        var pendingCarryForward = Limit(pendingRows, 8, "pendingCarryForward")
            .Select(t => new { title = Clip(t.Title), originalDate = t.Date }).ToArray();

        var practiceFrom = clock.TodayStartUtc.AddDays(-6);
        var goalSessions = db.FocusSessions.AsNoTracking().Where(s => s.EndedAt <= clock.UtcNow);
        var focus = await db.SkillGoals.AsNoTracking().Where(g => g.Placement == "focus" && g.DoneOn == null && !g.Habit!.Archived)
            .OrderBy(g => g.Habit!.Name).ThenBy(g => g.Id)
            .Select(g => new { g.Title, Habit = g.Habit!.Name, g.Horizon, g.CountValue, g.CountTarget, g.CountUnit,
                g.InvestedMinutes, g.CreatedOn,
                GoalMinutesLast7 = goalSessions.Where(s => s.SkillGoalId == g.Id && s.EndedAt >= practiceFrom)
                    .Sum(s => (int?)s.Minutes) ?? 0,
                LastGoalSession = goalSessions.Where(s => s.SkillGoalId == g.Id).Max(s => (DateTimeOffset?)s.EndedAt),
                NextStep = g.Steps.Where(s => s.DoneOn == null).OrderBy(s => s.Position)
                    .ThenBy(s => s.Id).Select(s => s.Title).FirstOrDefault() })
            .Take(21).ToListAsync(ct);
        var focusedGoals = Limit(focus, 20, "focusedGoals").Select(g => new {
            title = Clip(g.Title), habit = Clip(g.Habit), g.Horizon, g.CountValue, g.CountTarget,
            countUnit = Clip(g.CountUnit), g.InvestedMinutes, g.CreatedOn, g.GoalMinutesLast7,
            g.LastGoalSession, nextStep = Clip(g.NextStep)
        }).ToArray();

        var (events, syncedAt, notice) = await PersonalBrief.CalendarAsync(db, config, day, ct, null, clock);
        var source = "saved calendar sync";
        // An 8am brief can contain a newer direct personal-feed read than the calendar sync.
        // Reuse it only for the same day window and while a personal feed is still configured.
        var sameDayWindow = clock.TodayStartUtc == TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin)
            && clock.TodayEndUtc == TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin);
        if (sameDayWindow && work?.Day == day && work.Personal is { CalendarSyncedAt: { } briefSync } saved
            && (syncedAt == null || briefSync > syncedAt) && !string.Equals(notice, PersonalBrief.NoCalendar, StringComparison.Ordinal))
        {
            events = saved.Calendar;
            syncedAt = briefSync;
            notice = saved.CalendarNotice;
            source = "saved daily brief";
            if (saved.Truncated.Contains("calendar")) truncatedSections.Add("personalCalendar.events");
        }
        var personalCalendar = new { source, syncedAt, notice = Clip(notice, 240),
            events = Limit(events, 16, "personalCalendar.events").Select(e => new {
                title = Clip(e.Title), e.StartsAt, e.EndsAt, e.AllDay
            }).ToArray() };

        var lightDayMode = await LightDayPlan.ReadModeAsync(db, day, ct);
        var rawChains = await db.Challenges.AsNoTracking()
            .Where(c => !c.Archived && !c.Completed && c.Mode == Domain.ChallengeMode.Daily)
            .Include(c => c.Entries)
            .OrderBy(c => c.Id)
            .Take(16)
            .ToListAsync(ct);
        var activeChains = rawChains
            .Select(c => new { Challenge = c, Progress = Challenges.ChallengeProgress.Compute(c, day) })
            .Where(x => !x.Progress.IsComplete)
            .Select(x => new
            {
                name = Clip(x.Challenge.Name, 80),
                kind = Challenges.ChallengeProgress.NormalizeKind(x.Challenge.Kind),
                x.Progress.CurrentStreak,
                x.Challenge.Target,
                loggedToday = x.Challenge.Entries.Any(e => e.Date == day && !e.IsSlip),
                slippedToday = x.Challenge.Entries.Any(e => e.Date == day && e.IsSlip),
            })
            .ToArray();
        var openQuestionRows = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Status == "open" || q.Status == "promised_followup")
            .OrderByDescending(q => q.Status == "promised_followup")
            .ThenByDescending(q => q.PriorityChannel)
            .ThenBy(q => q.AskedAt)
            .Take(26)
            .ToListAsync(ct);
        var openQuestions = new
        {
            totalActive = openQuestionRows.Count,
            promisedFollowupCount = openQuestionRows.Count(q => q.Status == "promised_followup"),
            items = Limit(openQuestionRows, 25, "openQuestions").Select(q => new
            {
                q.Id,
                q.Provider,
                q.Scope,
                q.Kind,
                q.Status,
                channel = Clip(q.ChannelName, 80),
                sender = Clip(q.SenderName, 80),
                title = Clip(q.Title, 180),
                summary = Clip(q.Summary, 260),
                q.PriorityChannel,
                q.AskedAt,
                ownerAckNote = Clip(q.OwnerAckNote, 160),
                q.SourceUrl
            }).ToArray()
        };
        var overview = new { dashboardDate = day, lightDayMode, localTime = TimeOnly.FromDateTime(clock.LocalNow),
            utcOffsetMinutes = -clock.OffsetMinutes, readAt = clock.UtcNow, workBrief, openQuestions, habitsToday, routine,
            openTodos, checklist, pendingCarryForward, focusedGoals, activeChains, personalCalendar, truncatedSections, ghostPractice };
        if (readWorkDay == null) return overview;

        var liveMeetings = await ChatPlanningWindow.ReadWorkAsync(clock, readWorkDay, ct);
        // Share the calendar read and reflow the saved ranking exactly as Today does. A chat
        // read never refreshes the brief, generates another ranking or updates preferences.
        var savedPlan = await DayPlanService.ReadSavedAsync(db, day, ct);
        var inputs = await DayPlanReader.ReadAsync(db, clients, config, clock, work, ct, tokens, liveMeetings, saved: savedPlan);
        var plan = DayPlan.Build(inputs, savedPlan, clock);
        // Reuse the resolved ends of protected and recovery blocks. Removing flexible rows from
        // the template first could accidentally extend an open-ended protected block to midnight.
        var anchors = inputs.Events.Where(e => e.Source == "protected").Select(e => new Domain.ScheduleBlock {
            Activity = e.Title, Protected = true, StartMinutes = (int)(e.StartsAt - clock.TodayStartUtc).TotalMinutes,
            DurationMinutes = (int)(e.EndsAt - e.StartsAt).TotalMinutes
        }).ToArray();
        var planningWindow = ChatPlanningWindow.Build(clock, anchors, events, syncedAt, notice,
            truncatedSections.Contains("personalCalendar.events"), liveMeetings);
        var habitBalance = await ChatHabitBalance.ReadAsync(db, day, ct);
        var candidateTitles = taskRows.Take(openTodos.Length).Select(t => t.Title)
            .Concat(checklistRows.Take(checklist.Length).Where(t => !t.Done).Select(t => t.Title))
            .Concat(pendingRows.Take(pendingCarryForward.Length).Select(t => t.Title))
            .Concat(focus.Select(g => g.Title)).Concat(focus.Select(g => g.NextStep).OfType<string>())
            .Concat(habits.Select(h => h.Name));
        var workCoverage = await ChatPlanningWork.ReadAsync(db, clock, work, candidateTitles, ct);
        return new { day = overview, planningWindow, adaptivePlan = AdaptivePlan(plan, savedPlan, clock), habitBalance, workCoverage };
    }

    private static object AdaptivePlan(DayView plan, SavedPlan saved, ClientClock clock)
    {
        object Describe(DayItem item) => new {
            item.Kind, title = DayPlanAi.Text(item.Title), detail = DayPlanAi.Text(item.Detail), item.Minutes,
            reason = DayPlanAi.Text(item.Reason), item.Pinned, item.Urgent, item.Fits, item.CheckIn, item.OutsideWork,
            selected = saved.Selected == item.Id
        };
        // Keep a long-term option available for a narrower follow-up even on busy days.
        // Use the filtered list from Today so snoozed and agent-covered tasks stay out.
        var choices = plan.Later.Where(x => !x.OutsideWork);
        var alternatives = choices.Take(6);
        if (plan.Current?.Kind != "backlog" && choices.FirstOrDefault(x => x.Kind == "backlog") is { } backlog
            && !alternatives.Contains(backlog))
            alternatives = alternatives.Append(backlog);
        return new {
            current = plan.Current is { } current ? Describe(current) : null,
            later = alternatives.Select(Describe),
            pinned = plan.Later.Append(plan.Current).Where(x => x is { Pinned: true }).Select(x => DayPlanAi.Text(x!.Title, 90)),
            setAside = plan.Aside.Select(x => DayPlanAi.Text(x.Title, 90)),
            plan.ActiveTimer, plan.LightDayMode, plan.Lighter, plan.Gentle, plan.Short,
            busyUntilLocal = plan.BusyUntil?.UtcDateTime.AddMinutes(-clock.OffsetMinutes).ToString("HH:mm"),
            availableMinutes = plan.Available, calendarNotice = Clip(plan.CalendarNotice, 240)
        };
    }

    internal static IReadOnlyList<BriefItem> YouOwe(WorkBriefResult brief) =>
        brief.First is { IsTrackedQuestion: true } first ? [first, .. brief.Owe.Where(i => i.Key != first.Key)] : brief.Owe;

    internal static object? WorkItem(BriefItem? item) => item == null ? null : new {
        title = Clip(item.Title), reason = Clip(item.Reason, 220), requestedReview = item.IsRequestedReview,
        item.DirectRequestKind, requestedBy = Clip(item.RequestedBy, 120), item.AskedAt,
        agent = Clip(item.AgentLog?.Agent, 80), ticket = Clip(item.AgentLog?.Ticket, 48),
        handoff = Clip(item.AgentLog?.Note, 200), updatedAt = item.AgentLog?.At
    };

    private static string? Clip(string? text, int limit = 180) =>
        text == null || text.Length <= limit ? text : text[..(limit - 1)] + "…";
}
