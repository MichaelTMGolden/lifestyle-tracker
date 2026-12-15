using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.AssistantChat;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Health;
using PersonalDashboard.Api.OpenQuestions;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.DayPlanning;

internal static partial class DayPlanReader
{
    internal static async Task<PlanInputs> ReadAsync(AppDbContext db, IHttpClientFactory clients,
        IConfiguration config, ClientClock clock, WorkBriefResult? brief, CancellationToken ct,
        IWorkTokenSource? tokens = null, ChatPlanningWindow.WorkCoverage? workMeetings = null,
        SavedPlan? saved = null)
    {
        var mode = await LightDayPlan.ReadModeAsync(db, clock.Today, ct);
        var day = clock.Today;
        var dublinDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkCalendar.Dublin));
        var timers = await db.HabitTimers.AsNoTracking().OrderBy(t => t.StartedAt)
            .Select(t => new { t.HabitId, t.Habit!.Name }).ToListAsync(ct);
        var (events, notice) = await CalendarAsync(db, clients, config, clock, brief, tokens, workMeetings, ct);

        // The caller supplies the visible snapshot (fresh agent overlay, checked-off items
        // removed). Reuse its ownership signals for local tasks that mention the same work.
        var claims = Coverage(brief, dublinDay);
        var candidates = new List<PlanCandidate>();
        await AddTasksAsync(db, day, candidates, claims, ct);
        var completed = await AddHabitsAsync(db, day, timers.Select(t => t.HabitId).ToHashSet(), candidates, claims, ct);
        if (brief != null) await AddWorkAsync(db, brief, dublinDay, candidates, claims, ct);
        await AddOpenQuestionsAsync(db, candidates, claims, ct);
        await AddBacklogAsync(db, clock, candidates, claims, saved, ct);
        var context = completed.Count == 0 ? null : "Already logged today: " + string.Join(", ", completed.Take(12));
        return new(candidates, events, mode, notice, context, timers.Count == 0 ? null : Clip(timers[0].Name),
            Gentle: await GentlePaceAsync(db, clock, ct));
    }

    // Keep health readings local. Missing, stale, imported and sample readings never imply low capacity.
    private static async Task<bool> GentlePaceAsync(AppDbContext db, ClientClock clock, CancellationToken ct)
    {
        var since = clock.TodayStartUtc.AddDays(-28);
        var end = clock.TodayEndUtc;
        var inputs = await db.MetricSamples.AsNoTracking().Include(m => m.DataSource)
            .Where(m => m.RecordedAt >= since && m.RecordedAt < end &&
                (m.MetricKey == "sleep_score" || m.MetricKey == "resting_hr" || m.MetricKey == "stress_avg" || m.MetricKey == "hrv"))
            .OrderByDescending(m => m.RecordedAt).Take(1400).ToListAsync(ct);
        if (inputs.Count < 3) return false;
        var settings = await db.DashboardSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1, ct) ?? new();
        return ReadinessCalculator.CalculateDynamic(inputs, clock, settings.RestingHrBaseline, settings.BaselineHrvMs).Label is "Strained" or "Depleted";
    }

    private static AgentBriefOverlay.Claims Coverage(WorkBriefResult? brief, DateOnly day)
    {
        static IEnumerable<AgentBriefOverlay.Claim> Claims(IEnumerable<BriefItem> items, bool active) =>
            items.Where(i => i.AgentLog != null)
                .Select(i => new AgentBriefOverlay.Claim(i.Title, i.AgentLog!.Ticket, active, i.AgentLog.At));

        return brief == null ? new([], day) : new([.. Claims(brief.InProgress, true), .. Claims(brief.AgentFinished, false)], day);
    }

    private static async Task AddTasksAsync(AppDbContext db, DateOnly day, List<PlanCandidate> candidates,
        AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        // Plan uses UTC-anchored dates for deadlines, and local dates for scheduling.
        var tomorrow = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var tasks = await db.TodoItems.AsNoTracking()
            .Where(t => t.CompletedAt == null && (t.DueAt < tomorrow || t.PlannedFor <= day ||
                (t.IsPriority && t.PlannedFor == null)))
            .OrderByDescending(t => t.DueAt < tomorrow).ThenByDescending(t => t.IsPriority)
            .ThenByDescending(t => t.PlannedFor == day).ThenBy(t => t.Priority)
            .ThenBy(t => t.SortOrder).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Title, t.DueAt, t.PlannedFor, t.IsPriority }).Take(36).ToListAsync(ct);
        foreach (var t in tasks.Where(t => !claims.Covers(t.Title)).Take(12))
        {
            var due = t.DueAt is { } deadline ? DateOnly.FromDateTime(deadline.UtcDateTime) : (DateOnly?)null;
            var detail = due == day ? "Due today" : due < day ? $"Overdue since {due:dd MMM}" :
                t.IsPriority ? "Priority task" : t.PlannedFor < day ? "Carried over" : "Planned for today";
            candidates.Add(new($"task-{t.Id}", "task", t.Id.ToString(), Clip(t.Title), detail, 15, Urgent: due <= day,
                Evidence: $"Due {due:yyyy-MM-dd}, planned {t.PlannedFor:yyyy-MM-dd}, priority {t.IsPriority}"));
        }
        var daily = await db.DailyTodos.AsNoTracking().Where(t => t.Date == day && !t.Done)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Title }).Take(36).ToListAsync(ct);
        foreach (var t in daily.Where(t => !claims.Covers(t.Title)).Take(12))
            candidates.Add(new($"daily-{t.Id}", "daily", t.Id.ToString(), Clip(t.Title), "Today’s checklist", 10));
    }

    private static async Task AddBacklogAsync(AppDbContext db, ClientClock clock, List<PlanCandidate> candidates,
        AgentBriefOverlay.Claims claims, SavedPlan? saved, CancellationToken ct)
    {
        var day = clock.Today;
        var now = new DateTimeOffset(clock.UtcNow);
        saved = saved?.Day == day ? saved : new(day);
        var paused = saved.Feedback.Where(x => x.Value.PauseUntil > day).Select(x => x.Key);
        var aside = saved.Deferred.Concat(paused).ToHashSet();
        var retained = saved.Pins.Concat(aside).Concat(saved.Picks.Select(p => p.Id))
            .Append(saved.Selected).Append(saved.KeepCurrent)
            .Where(s => s?.StartsWith("backlog-", StringComparison.Ordinal) == true)
            .Select(s => long.TryParse(s![8..], out var id) ? id : 0).Where(i => i > 0).Distinct().ToArray();

        // A tentative start never schedules the task or changes its due date. Re-check eligibility
        // even for saved suggestions, but don't lose pins and snoozes when the sample rotates.
        var inbox = db.TodoItems.AsNoTracking().Where(t => t.CompletedAt == null && !t.IsPriority &&
            t.PlannedFor == null && t.DueAt == null && t.CreatedAt <= now &&
            !db.DailyTodos.Any(d => d.Date == day && d.Title.ToLower() == t.Title.ToLower()))
            .Select(t => new { t.Id, t.Title, t.CreatedAt });
        var rows = await inbox.OrderByDescending(t => retained.Contains(t.Id))
            .ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).Take(retained.Length + 24).ToListAsync(ct);
        if (rows.Count == 0) return;
        var fresh = rows.Where(t => !retained.Contains(t.Id)).ToList();
        // Give the oldest item a chance, then rotate the alternatives daily. A large inbox
        // costs one extra bounded page of titles and dates, never all the private task notes.
        var count = fresh.Count < 24 ? fresh.Count : await inbox.CountAsync(t => !retained.Contains(t.Id), ct);
        int offset = count < 2 ? 0 : 1 + day.DayNumber % (count - 1);
        var rotating = count <= fresh.Count ? fresh.Skip(offset).ToList() :
            await inbox.Where(t => !retained.Contains(t.Id)).OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
                .Skip(offset).Take(24).ToListAsync(ct);
        var order = rows.Where(t => retained.Contains(t.Id)).Concat(fresh.Take(1)).Concat(rotating).Concat(fresh);
        static string TitleKey(string text) => string.Join(' ', Clip(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var titles = candidates.Select(c => TitleKey(c.Title)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = 0;
        foreach (var t in order.DistinctBy(t => t.Id))
        {
            if (open >= 3 && !retained.Contains(t.Id)) break;
            var title = TitleKey(t.Title);
            if (title.Length == 0 || claims.Covers(t.Title) || DirectWorkActions.IsExcludedTask(title, "") ||
                !titles.Add(title)) continue;
            var key = $"backlog-{t.Id}";
            var detail = t.CreatedAt == default ? "Long-term to-do" :
                $"Long-term to-do · added {t.CreatedAt.UtcDateTime.AddMinutes(-clock.OffsetMinutes):d MMM yyyy}";
            candidates.Add(new(key, "backlog", t.Id.ToString(), title, detail, 10, Starter: Starter(title)));
            if (!aside.Contains(key)) open++;
        }
    }

    // Useful even before the morning ranking runs. Avoid implying that the whole task can
    // be finished in ten minutes or that Ghostie will take any external action.
    private static string Starter(string title)
    {
        bool Has(string pattern) => Regex.IsMatch(title, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (Has(@"\b(clean|tidy|clear|sort|declutter|organi[sz]e|unsubscribe)\b"))
        {
            if (Has(@"\b(e-?mails?|inbox|gmail)\b"))
                return "Pick one frequent sender and review the last five emails for anything you still need.";
            if (Has(@"\b(photos?|pictures?|images?)\b"))
                return "Pick one month and mark five photos worth keeping.";
            return "Pick one small area and sort just the first five items.";
        }
        if (Has(@"^(research|compare|look into|investigate)\b"))
            return "Pick one question you need answered and note what one reliable source says.";
        return "List the first two steps and spend the remaining time on just the first one.";
    }

    private static async Task<List<string>> AddHabitsAsync(AppDbContext db, DateOnly day, HashSet<int> running,
        List<PlanCandidate> candidates, AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().Where(s => s.StartsOn <= day && (s.EndsOn == null || s.EndsOn >= day))
            .OrderByDescending(s => s.StartsOn).FirstOrDefaultAsync(ct);
        var goals = await db.SkillGoals.AsNoTracking()
            .Where(g => g.Placement == "focus" && g.DoneOn == null && !g.Habit!.Archived)
            .Select(g => new { g.Id, g.HabitId, g.Title, g.CountTarget, g.CountValue, g.CountUnit,
                Step = g.Steps.Where(s => s.DoneOn == null).OrderBy(s => s.Position).ThenBy(s => s.Id)
                    .Select(s => s.Title).FirstOrDefault() }).ToDictionaryAsync(g => g.HabitId, ct);
        var since = day.AddDays(-6);
        var monday = HabitCadencePolicy.WeekStart(day);
        var habits = await db.Habits.AsNoTracking().Where(h => !h.Archived)
            .Select(h => new {
                h.Id, h.Name, h.TracksTime, h.Cadence, h.TargetPerPeriod,
                Last = h.Logs.Where(l => l.Date <= day && (l.Completed || l.Minutes > 0)).Max(l => (DateOnly?)l.Date),
                Week = h.Logs.Count(l => l.Date >= monday && l.Date <= day && l.Completed),
                Recent = h.Logs.Count(l => l.Date >= since && l.Date <= day && (l.Completed || l.Minutes > 0)),
                Minutes = h.Logs.Where(l => l.Date >= since && l.Date <= day).Sum(l => (int?)l.Minutes) ?? 0,
                Today = h.Logs.Where(l => l.Date == day).Sum(l => (int?)l.Minutes) ?? 0
            }).ToListAsync(ct);
        var open = habits.Where(h => h.Last != day && !running.Contains(h.Id) &&
                (season == null || season.HabitIds.Contains(h.Id)) &&
                (h.Cadence != "weekly" || h.Week < h.TargetPerPeriod) && !claims.Covers(h.Name))
            .OrderByDescending(h => goals.ContainsKey(h.Id)).ThenBy(h => h.Recent).ThenBy(h => h.Last).ThenBy(h => h.Id);
        foreach (var h in open.Take(12))
        {
            var g = goals.GetValueOrDefault(h.Id);
            if (g != null && (claims.Covers(g.Title) || g.Step != null && claims.Covers(g.Step))) continue;
            var last = h.Last is { } date ? $"last logged {date:dd MMM}" : "no previous log";
            var target = h.Cadence == "weekly" ? $"{h.Week}/{h.TargetPerPeriod} days this week" : "Daily";
            var progress = g?.CountTarget == null ? "" : $", {g.CountValue}/{g.CountTarget} {g.CountUnit}";
            var detail = g == null ? $"{target} · {last}" : g.Step == null ? g.Title : $"{Clip(g.Title, 120)} · {g.Step}";
            candidates.Add(new($"habit-{h.Id}", "habit", h.Id.ToString(), Clip(h.Name), Clip(detail, 280),
                h.TracksTime ? (g == null ? 15 : 25) : 5, GoalId: g?.Id, TracksTime: h.TracksTime,
                Evidence: $"{target}, {last}, {h.Recent} days and {h.Minutes} min in the last 7 days{progress}"));
        }
        return habits.Where(h => h.Last == day).OrderBy(h => h.Id)
            .Select(h => Clip(h.Name, 60) + (h.Today > 0 ? $" ({h.Today} min)" : "")).ToList();
    }

    private static async Task AddWorkAsync(AppDbContext db, WorkBriefResult brief, DateOnly day,
        List<PlanCandidate> candidates, AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        if (brief.Day == day)
        {
            // When OpenQuestions has actively synced Slack or Work Gmail, OpenQuestions is the single live
            // source of truth for Slack/email questions on Today & Focus so frozen 08:00 WorkBrief snapshots
            // can never resurface threads you already answered.
            var syncedProviders = (await db.QuestionSyncCursors.AsNoTracking()
                    .Where(c => c.LastCheckedAt > DateTimeOffset.MinValue)
                    .Select(c => c.Provider)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var trackedRows = await db.OpenQuestions.AsNoTracking()
                .Select(q => new { q.Provider, q.ThreadId, q.MessageId, q.SourceUrl, q.Title })
                .ToListAsync(ct);

            bool openQuestionsOwnsSlack = syncedProviders.Contains("slack") || trackedRows.Any(q => q.Provider == "slack");
            bool openQuestionsOwnsWorkGmail = syncedProviders.Contains("work_gmail") || trackedRows.Any(q => q.Provider == "work_gmail");
            var knownTokens = WorkBriefOpenQuestionBridge.BuildOpenQuestionTokens(
                trackedRows.Select(q => (q.Provider, q.ThreadId, q.MessageId, q.SourceUrl)));
            var knownTitles = trackedRows.Select(q => q.Title.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var visible = DirectWorkActions.Filter(brief);
            var owed = visible.First == null ? visible.Owe : visible.Owe.Prepend(visible.First);
            foreach (var item in owed.DistinctBy(i => i.Key).Where(i => !claims.Covers(i)).Take(8))
            {
                var providers = item.Sources
                    .Select(s => WorkQuestionCompletion.SourceProvider(s.Url))
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                bool supersededByOpenQuestions = providers.Count > 0 && providers.All(p =>
                    (p == "slack" && openQuestionsOwnsSlack) ||
                    (p == "gmail" && openQuestionsOwnsWorkGmail));
                if (supersededByOpenQuestions)
                    continue;

                if (knownTitles.Contains(item.Title.Trim()) ||
                    WorkBriefOpenQuestionBridge.ExtractCoordinateTokens(item.Sources.Select(s => s.Url)).Any(knownTokens.Contains))
                    continue;

                var detail = item.RequestedBy is { Length: > 0 } who ? $"Requested by {who}" : "Direct request";
                candidates.Add(new($"brief-{item.Key}", "brief", item.Key, Clip(item.Title), Clip(detail),
                    item.DirectRequestKind == "deliverable" ? 25 : 10, Work: true, Evidence: Clip(item.Reason, 200),
                    WorkPriorityTier: 2));
            }
        }
        // Promises outlive the snapshot that recorded the original question.
        foreach (var p in brief.Promises.Where(p => p.CompletedAt == null && !claims.Covers(p.Title) &&
                     !DirectWorkActions.IsExcludedTask(p.Title, "")).Take(4))
            candidates.Add(new($"promise-{p.Id}", "promise", p.Id, Clip(p.Title), "Open promise", 15,
                Work: true, Evidence: $"Promised {p.CreatedAt:yyyy-MM-dd} · {Clip(p.SourceTitle, 100)}",
                WorkPriorityTier: 2));
    }

    private static async Task AddOpenQuestionsAsync(AppDbContext db, List<PlanCandidate> candidates,
        AgentBriefOverlay.Claims claims, CancellationToken ct)
    {
        var active = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Status == "open" || q.Status == "promised_followup")
            .ToListAsync(ct);
        if (active.Count == 0) return;

        static int Rank(string imp) => imp switch { "critical" => 3, "high" => 2, "normal" => 1, _ => 0 };
        var existingTitles = candidates
            .Select(c => c.Title.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ordered = active
            .OrderByDescending(q => Rank(q.Importance))
            .ThenByDescending(q => q.Status == "promised_followup")
            .ThenByDescending(q => q.PriorityChannel)
            .ThenBy(q => q.AskedAt)
            .Take(12);

        foreach (var q in ordered)
        {
            if (claims.Covers(q.Title) || existingTitles.Contains(q.Title.Trim()))
                continue;

            bool isWork = q.Scope == "work";
            int tier = isWork ? Math.Max(1, Rank(q.Importance)) : 0;
            var providerName = q.Provider switch
            {
                "slack" => "Slack",
                "work_gmail" => "Work Email",
                "personal_gmail" => "Personal Email",
                "whatsapp" => "WhatsApp",
                _ => q.Provider
            };
            var channel = string.IsNullOrWhiteSpace(q.ChannelName) ? "" : $" ({Clip(q.ChannelName, 40)})";
            var attention = q.Status == "promised_followup" ? "Promised follow-up"
                : q.AttentionType switch
                {
                    "investigate" => "Needs investigation",
                    "decision" => "Decision needed",
                    "review" => "Review requested",
                    _ => "Needs reply"
                };

            var detail = $"{providerName}{channel} · {attention} · From {q.SenderName}";
            var reason = !string.IsNullOrWhiteSpace(q.WhyMine) ? q.WhyMine! : q.Summary;
            int mins = Math.Clamp(q.EstimatedMinutes > 0 ? q.EstimatedMinutes : 10, 5, 60);

            candidates.Add(new(
                $"oq-{q.Id}",
                "open_question",
                q.Id.ToString(),
                Clip(q.Title),
                Clip(detail, 240),
                mins,
                Urgent: isWork && q.Importance == "critical",
                Work: isWork,
                Evidence: Clip($"{q.Importance} importance · {attention} · {q.Summary}", 280),
                Starter: Clip(reason, 160),
                WorkPriorityTier: tier,
                SourceUrl: q.SourceUrl));
            existingTitles.Add(q.Title.Trim());
        }
    }

    private static string Clip(string value, int limit = 180) =>
        value.Length <= limit ? value : value[..(limit - 1)] + "…";
}
