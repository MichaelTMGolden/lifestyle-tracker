using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.PractiseHubV2;

// session.save / session.correct / session.void and the habit credit they drive
// (Ghostie Practice Time §3): one session credits once, as a net delta on its original day.
public static partial class PracticeCommands
{
    internal static readonly string[] Instruments = ["voice", "guitar", "writing"];
    const int MaxSegments = 50;
    const int MaxSessionSeconds = 86_400;

    static Checks CheckSegments(Checks checks, IReadOnlyList<SegmentInput>? segments)
    {
        if (segments is null) return checks;
        checks.Rule(segments.Count <= MaxSegments, "segments", "max_items", $"At most {MaxSegments} segments.")
            .Rule(segments.Select(s => s.SegmentId).Distinct().Count() == segments.Count, "segments", "unique", "Segment ids must be unique.");
        for (var i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            var f = $"segments[{i}]";
            var timed = s.StartUtc is not null && s.EndUtc is not null;
            checks.Rule(s.SegmentId != Guid.Empty, f + ".segmentId", "required", "Send a UUID segment id.")
                .Rule(s.DeviceId is not null && DevicePattern.IsMatch(s.DeviceId), f + ".deviceId", "format", "1-80 letters, digits or . _ : -")
                .Rule(timed || s.Seconds is not null || (s.StartUtc is null && s.EndUtc is null), f, "times", "Send both start and end, or seconds.")
                .Rule(!timed || (s.EndUtc >= s.StartUtc && (s.EndUtc - s.StartUtc)!.Value.TotalSeconds <= MaxSessionSeconds), f + ".endUtc", "range", "End after start, within 24 hours.")
                .Range(f + ".seconds", s.Seconds, 0, MaxSessionSeconds)
                .Rule(TryDate(s.LocalDate, out _), f + ".localDate", "format", "Use YYYY-MM-DD.")
                .Rule(ValidZone(s.TimeZone), f + ".timeZone", "iana", "Use an IANA time zone.")
                .Text(f + ".sourceRef", s.SourceRef, 120, required: false);
        }
        return checks;
    }

    static Checks CheckTags(Checks checks, IReadOnlyList<string>? tags)
    {
        if (tags is null) return checks;
        return checks.Rule(tags.All(t => Instruments.Contains(t)) && tags.Distinct().Count() == tags.Count, "tags", "one_of",
            "Tags are distinct instruments: voice, guitar, writing.");
    }

    static Checks CheckSplit(Checks checks, IReadOnlyList<SplitInput>? split)
    {
        if (split is null) return checks;
        checks.Rule(split.Count is > 0 and <= 3, "split", "range", "Split between one and three instruments.")
            .Rule(split.All(s => Instruments.Contains(s.Instrument)) && split.Select(s => s.Instrument).Distinct().Count() == split.Count,
                "split", "one_of", "Each instrument once: voice, guitar, writing.");
        for (var i = 0; i < split.Count; i++) checks.Range($"split[{i}].minutes", split[i].Minutes, 0, 1440, required: true);
        return checks;
    }

    static PracticeSegment SegmentRow(Cmd c, Guid sessionId, SegmentInput s, int revision)
    {
        TryDate(s.LocalDate, out var day);
        return new PracticeSegment
        {
            Id = s.SegmentId, OwnerId = c.Owner, SessionId = sessionId, DeviceId = s.DeviceId, StartUtc = s.StartUtc?.ToUniversalTime(),
            EndUtc = s.EndUtc?.ToUniversalTime(), Seconds = s.Seconds, Estimated = s.Estimated, LocalDate = day, TimeZone = s.TimeZone,
            SourceRef = s.SourceRef, AddedInRevision = revision,
        };
    }

    static async Task<List<PracticeSegment>> SegmentsAsync(AppDbContext db, Guid sessionId, CancellationToken ct)
    {
        await db.PracticeSegments.Where(s => s.SessionId == sessionId).LoadAsync(ct);
        return db.PracticeSegments.Local.Where(s => s.SessionId == sessionId).ToList();
    }

    static int? Recorded(PracticeSessionRecord r, IEnumerable<PracticeSegment> segments) =>
        PracticeCredit.RecordedSeconds(segments.Where(s => !s.Withdrawn).Select(s => new PracticeCredit.Piece(s.StartUtc, s.EndUtc, s.Seconds)),
            r.EditedTotalSeconds);

    /// <summary>A split must account for every credited minute, exactly.</summary>
    static Outcome? SplitMismatch(IReadOnlyList<SplitInput>? split, int creditedMinutes) =>
        split is not null && split.Sum(s => s.Minutes) != creditedMinutes
            ? Outcome.Reject("split", "sum", $"The split must add up to the session's {creditedMinutes} credited minutes.")
            : null;

    static SessionReceipt SessionView(PracticeSessionRecord r) => new(r.Id, r.Revision, r.State, r.PrimaryInstrument,
        FromJson<List<string>>(r.TagsJson), r.LocalDate.ToString("yyyy-MM-dd"), r.RecordedSeconds, r.Estimated);

    static async Task<Outcome> SessionSaveAsync(Cmd c)
    {
        var p = c.Payload<SessionSavePayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the session.");
        var checks = new Checks().Text("source", p.Source, 40).OneOf("primaryInstrument", p.PrimaryInstrument, Instruments)
            .Range("editedTotalSeconds", p.EditedTotalSeconds, 0, MaxSessionSeconds)
            .Rule((p.OriginRefs?.Count ?? 0) <= 10 && (p.OriginRefs ?? []).All(r => !Blank(r) && r.Length <= 120), "originRefs", "format", "At most 10 refs of 120 characters.");
        CheckSplit(CheckTags(CheckSegments(checks, p.Segments), p.Tags), p.Split);
        if (checks.Result() is { } bad) return bad;

        var record = await c.Db.PracticeSessionRecords.FirstOrDefaultAsync(s => s.Id == c.Id && s.OwnerId == c.Owner, c.Ct);
        if (c.CheckRevision(record?.Revision, () => record is null ? null : SessionView(record)) is { } pre) return pre;
        if (record is { State: "void" }) return Outcome.Conflicted("session_void", record.Revision, SessionView(record), c.Env.Payload);
        if (p.Segments is { Count: > 0 } && await c.Db.PracticeSegments.AnyAsync(s => p.Segments.Select(x => x.SegmentId).Contains(s.Id) && s.SessionId != c.Id, c.Ct))
            return Outcome.Reject("segments", "unique", "A segment belongs to another session.");

        if (record is null)
        {
            record = new PracticeSessionRecord
            {
                Id = c.Id, OwnerId = c.Owner, Source = p.Source.Trim(), PrimaryInstrument = p.PrimaryInstrument, LocalDate = c.LocalDate,
                TimeZone = c.Env.TimeZone, CreatedAt = c.Now,
            };
            c.Db.PracticeSessionRecords.Add(record);
        }
        var revision = record.Revision + 1;
        var segments = await SegmentsAsync(c.Db, record.Id, c.Ct);
        var added = (p.Segments ?? []).Where(s => segments.All(x => x.Id != s.SegmentId)).Select(s => SegmentRow(c, record.Id, s, revision)).ToList();
        var tags = p.Tags ?? FromJson<List<string>>(record.TagsJson);
        if (!tags.Contains(p.PrimaryInstrument)) tags = [p.PrimaryInstrument, .. tags];

        // Check the result before writing anything.
        var trial = new PracticeSessionRecord
        {
            Source = record.Source, PrimaryInstrument = p.PrimaryInstrument, TimeZone = record.TimeZone,
            EditedTotalSeconds = p.EditedTotalSeconds ?? record.EditedTotalSeconds,
        };
        var split = p.Split ?? (record.SplitJson is null ? null : FromJson<List<SplitInput>>(record.SplitJson));
        if (SplitMismatch(split, PracticeCredit.CreditedMinutes(Recorded(trial, segments.Concat(added)))) is { } mismatch) return mismatch;

        c.Db.PracticeSegments.AddRange(added);
        record.PrimaryInstrument = p.PrimaryInstrument;
        record.TagsJson = Json(tags);
        record.EditedTotalSeconds = trial.EditedTotalSeconds;
        record.Estimated = p.Estimated || p.Segments?.Any(s => s.Estimated) == true || record.Estimated;
        record.OriginRefsJson = Json(FromJson<List<string>>(record.OriginRefsJson).Union(p.OriginRefs ?? []).ToList());
        record.SplitJson = split is null ? null : Json(split);
        record.Revision = revision;
        var (session, credit) = await RecomputeAsync(c, record, "saved");
        return new Outcome { Status = V2Protocol.Status.Applied, Revision = record.Revision, Changed = [record.Id], Session = session, Credit = credit };
    }

    static async Task<Outcome> SessionCorrectAsync(Cmd c)
    {
        var p = c.Payload<SessionCorrectPayload>();
        if (p is null) return Outcome.Reject("payload", "required", "Send the correction.");
        var checks = new Checks().Range("editedTotalSeconds", p.EditedTotalSeconds, 0, MaxSessionSeconds).Text("reason", p.Reason, 400, required: false);
        if (p.Reconcile is { } rc) checks.Text("reconcile.workoutRef", rc.WorkoutRef, 120).OneOf("reconcile.decision", rc.Decision, "same", "different");
        CheckSplit(CheckTags(CheckSegments(checks, p.Segments), p.Tags), p.Split);
        if (checks.Result() is { } bad) return bad;

        var record = await c.Db.PracticeSessionRecords.FirstOrDefaultAsync(s => s.Id == c.Id && s.OwnerId == c.Owner, c.Ct);
        if (record is null) return Outcome.Reject("entityId", "not_found", "No such session.");
        if (c.CheckRevision(record.Revision, () => SessionView(record)) is { } pre) return pre;
        if (record.State == "void") return Outcome.Conflicted("session_void", record.Revision, SessionView(record), c.Env.Payload);

        var segments = await SegmentsAsync(c.Db, record.Id, c.Ct);
        var revision = record.Revision + 1;
        var added = (p.Segments ?? []).Where(s => segments.All(x => x.Id != s.SegmentId)).Select(s => SegmentRow(c, record.Id, s, revision)).ToList();
        var edited = p.EditedTotalSeconds ?? record.EditedTotalSeconds;
        var split = p.Split ?? (record.SplitJson is null ? null : FromJson<List<SplitInput>>(record.SplitJson));
        var trial = new PracticeSessionRecord { Source = record.Source, PrimaryInstrument = record.PrimaryInstrument, TimeZone = record.TimeZone, EditedTotalSeconds = edited };
        if (SplitMismatch(split, PracticeCredit.CreditedMinutes(Recorded(trial, segments.Concat(added)))) is { } mismatch) return mismatch;

        if (p.Reconcile is { } decision)
        {
            var review = await c.Db.PracticeReviews.FirstOrDefaultAsync(r => r.OwnerId == c.Owner && r.Kind == "overlap" && r.SubjectId == record.Id
                && r.SubjectRef == decision.WorkoutRef, c.Ct);
            if (review is null) return Outcome.Reject("reconcile.workoutRef", "not_found", "No overlap review for that workout.");
            review.State = "resolved";
            review.ResolvedAt = c.Now;
            review.DetailJson = Json(new { decision = decision.Decision });
        }
        c.Db.PracticeSegments.AddRange(added);
        record.EditedTotalSeconds = edited;
        if (p.Tags is { } tags) record.TagsJson = Json(tags.Contains(record.PrimaryInstrument) ? tags : [record.PrimaryInstrument, .. tags]);
        record.SplitJson = split is null ? null : Json(split);
        record.Revision = revision;
        var (session, credit) = await RecomputeAsync(c, record, "corrected");
        return new Outcome { Status = V2Protocol.Status.Applied, Revision = record.Revision, Changed = [record.Id], Session = session, Credit = credit };
    }

    static async Task<Outcome> SessionVoidAsync(Cmd c)
    {
        var p = c.Payload<SessionVoidPayload>() ?? new SessionVoidPayload(null);
        if (new Checks().Text("reason", p.Reason, 400, required: false).Result() is { } bad) return bad;
        var record = await c.Db.PracticeSessionRecords.FirstOrDefaultAsync(s => s.Id == c.Id && s.OwnerId == c.Owner, c.Ct);
        if (record is null) return Outcome.Reject("entityId", "not_found", "No such session.");
        if (c.CheckRevision(record.Revision, () => SessionView(record)) is { } pre) return pre;
        if (record.State == "void") return Outcome.Conflicted("session_void", record.Revision, SessionView(record), c.Env.Payload);
        record.State = "void";
        record.Revision++;
        var (session, credit) = await RecomputeAsync(c, record, "voided");
        return new Outcome { Status = V2Protocol.Status.Applied, Revision = record.Revision, Changed = [record.Id], Session = session, Credit = credit };
    }

    /// <summary>Time from a completed step joins its session (created on first use); repeats of a segment add nothing.</summary>
    static async Task<(SessionReceipt?, CreditReceipt?, Outcome?)> AddContributionAsync(Cmd c, SessionContribution sc, string instrument)
    {
        var record = await c.Db.PracticeSessionRecords.FirstOrDefaultAsync(s => s.Id == sc.SessionId && s.OwnerId == c.Owner, c.Ct);
        if (record is { State: "void" }) return (null, null, Outcome.Conflicted("session_void", record.Revision, SessionView(record), c.Env.Payload));
        if (await c.Db.PracticeSegments.AnyAsync(s => s.Id == sc.SegmentId && s.SessionId != sc.SessionId, c.Ct))
            return (null, null, Outcome.Reject("session.segmentId", "unique", "That segment belongs to another session."));
        if (record is null)
        {
            record = new PracticeSessionRecord
            {
                Id = sc.SessionId, OwnerId = c.Owner, Source = "ghostie_step", PrimaryInstrument = instrument, TagsJson = Json(new[] { instrument }),
                LocalDate = c.LocalDate, TimeZone = c.Env.TimeZone, CreatedAt = c.Now,
            };
            c.Db.PracticeSessionRecords.Add(record);
        }
        var segments = await SegmentsAsync(c.Db, record.Id, c.Ct);
        if (segments.Any(s => s.Id == sc.SegmentId)) return (SessionView(record), null, null);
        record.Revision++;
        c.Db.PracticeSegments.Add(new PracticeSegment
        {
            Id = sc.SegmentId, OwnerId = c.Owner, SessionId = record.Id, DeviceId = c.Env.DeviceId, Seconds = sc.Seconds, Estimated = sc.Estimated,
            LocalDate = c.LocalDate, TimeZone = c.Env.TimeZone, AddedInRevision = record.Revision,
        });
        record.Estimated |= sc.Estimated;
        var (session, credit) = await RecomputeAsync(c, record, "step");
        return (session, credit, null);
    }

    /// <summary>
    /// Recompute the session's recorded and credited time and move each habit by the net
    /// difference from what this session already gave it. Manual minutes on the same day are
    /// never touched; corrections land on the session's original day.
    /// </summary>
    static async Task<(SessionReceipt, CreditReceipt)> RecomputeAsync(Cmd c, PracticeSessionRecord record, string cause)
    {
        var db = c.Db;
        var segments = await SegmentsAsync(db, record.Id, c.Ct);
        var recorded = record.State == "void" ? 0 : Recorded(record, segments);
        record.RecordedSeconds = record.State == "void" ? null : recorded;
        var credited = record.State == "void" ? 0 : PracticeCredit.CreditedMinutes(recorded);
        record.CreditedMinutes = credited;
        record.UpdatedAt = c.Now;

        var reasons = new List<string>();
        if (recorded is null) reasons.Add("duration_unknown");
        if (record.State == "void") reasons.Add("voided");

        var habits = await PractiseHubEndpoints.ResolvedHabitsAsync(db);
        int? HabitFor(string instrument) => instrument switch { "voice" => habits.Voice, "guitar" => habits.Guitar, _ => habits.Writing };
        var split = record.SplitJson is null ? null : FromJson<List<SplitInput>>(record.SplitJson);
        var wanted = new Dictionary<int, int>();
        foreach (var (instrument, minutes) in split is null ? [(record.PrimaryInstrument, credited)] : split.Select(s => (s.Instrument, s.Minutes)))
        {
            if (HabitFor(instrument) is int id) wanted[id] = wanted.GetValueOrDefault(id) + (record.State == "void" ? 0 : minutes);
            else if (minutes > 0) reasons.Add("habit_unmapped:" + instrument);
        }

        await db.PracticeAllocations.Where(a => a.SessionId == record.Id).LoadAsync(c.Ct);
        var allocations = db.PracticeAllocations.Local.Where(a => a.SessionId == record.Id).ToList();
        foreach (var a in allocations) wanted.TryAdd(a.HabitId, 0);

        var today = LocalToday(c.Now, record.TimeZone);
        var receipts = new List<AllocationReceipt>();
        Guid? reviewId = null;
        foreach (var (habitId, minutes) in wanted.OrderBy(w => w.Key))
        {
            var a = allocations.FirstOrDefault(x => x.HabitId == habitId);
            if (a is null)
            {
                if (minutes == 0) continue;
                a = new PracticeAllocation { OwnerId = c.Owner, SessionId = record.Id, HabitId = habitId, LocalDate = record.LocalDate, State = "uncredited" };
                db.PracticeAllocations.Add(a);
            }
            var previous = a.CreditedMinutes;
            var everCredited = a.State != "uncredited" || a.FocusSessionId is not null || a.CreditedMinutes > 0;
            // New credit is refused for a future day, a day outside the backfill window, or an archived habit;
            // a correction to credit already given still lands on the original day.
            string? refused = null;
            if (!everCredited && minutes > 0)
            {
                var habit = await db.Habits.AsNoTracking().FirstOrDefaultAsync(h => h.Id == habitId, c.Ct);
                refused = habit is null ? "habit_unmapped" : habit.Archived ? "habit_archived"
                    : a.LocalDate > today ? "future_date" : !HabitWrites.InRange(a.LocalDate, today) ? "outside_backfill_window" : null;
            }
            if (refused is not null)
            {
                a.State = "uncredited";
                a.Reason = refused;
                a.UpdatedAt = c.Now;
                reasons.Add(refused);
                receipts.Add(new(habitId, a.LocalDate.ToString("yyyy-MM-dd"), 0, 0, a.State, refused));
                continue;
            }

            var coverage = minutes > 0 ? await WorkoutCoverageAsync(c, record, segments, habitId, a.LocalDate) : new Coverage(0, null, null);
            if (coverage.ReviewId is Guid rid) reviewId = rid;
            var contribution = Math.Max(0, minutes - coverage.Minutes);
            var delta = contribution - previous;
            await ApplyHabitDeltaAsync(db, a, delta, c.Ct);
            a.CreditedMinutes = contribution;
            a.WorkoutCoveredMinutes = Math.Min(minutes, coverage.Minutes);
            a.WorkoutRef = coverage.Ref;
            a.State = record.State == "void" ? "void" : "credited";
            a.Reason = coverage.Minutes > 0 ? (coverage.ReviewId is null ? "covered_by_workout" : "possible_watch_overlap") : null;
            a.UpdatedAt = c.Now;
            await RecordFocusAsync(db, a, minutes, record, c.Now, c.Ct);
            if (a.Reason is not null) reasons.Add(a.Reason);
            receipts.Add(new(habitId, a.LocalDate.ToString("yyyy-MM-dd"), minutes, delta, a.State, a.Reason));
        }

        db.PracticeSessionRevisions.Add(new PracticeSessionRevision
        {
            OwnerId = c.Owner, SessionId = record.Id, Revision = record.Revision, OperationId = c.Env.OperationId, At = c.Now,
            SnapshotJson = Json(new { cause, record.EditedTotalSeconds, record.RecordedSeconds, record.CreditedMinutes, record.State, record.TagsJson, record.SplitJson }),
        });
        var view = SessionView(record);
        var credit = new CreditReceipt(record.Id, record.Revision, record.RecordedSeconds, record.RecordedSeconds is null && record.State != "void",
            credited, receipts, reasons.Distinct().ToList(), reviewId);
        c.Emit("session_time", "session", record.Id, record.Revision, new { session = view, credit });
        return (view, credit);
    }

    internal static DateOnly LocalToday(DateTimeOffset now, string timeZone)
    {
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var z) ? z : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }

    /// <summary>Move one habit day by this allocation's net change. Other minutes on that day are kept.</summary>
    internal static async Task ApplyHabitDeltaAsync(AppDbContext db, PracticeAllocation a, int delta, CancellationToken ct)
    {
        if (delta == 0) return;
        var reserved = false;
        if (delta > 0 && db.Database.IsNpgsql())
            reserved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "HabitLogs" ("HabitId", "Date", "Completed", "Minutes") VALUES ({a.HabitId}, {a.LocalDate}, FALSE, 0)
                ON CONFLICT ("HabitId", "Date") DO NOTHING
                """, ct) == 1;
        var log = await FocusPractice.ReadDayForUpdateAsync(db, a.HabitId, a.LocalDate, ct)
            ?? db.HabitLogs.Local.FirstOrDefault(l => l.HabitId == a.HabitId && l.Date == a.LocalDate);
        if (log is null)
        {
            if (delta < 0) return;
            db.HabitLogs.Add(new HabitLog { HabitId = a.HabitId, Date = a.LocalDate, Completed = true, Minutes = delta });
            a.CreatedLog = true;
            return;
        }
        if (reserved) a.CreatedLog = true;
        log.Minutes = Math.Max(0, log.Minutes + delta);
        if (delta > 0) log.Completed = true;
        else if (log.Minutes == 0 && a.CreatedLog) log.Completed = false;
    }

    /// <summary>One focus-history row per allocation, holding the session's credit to that habit.</summary>
    static async Task RecordFocusAsync(AppDbContext db, PracticeAllocation a, int minutes, PracticeSessionRecord record, DateTimeOffset now, CancellationToken ct)
    {
        FocusSession? focus = a.FocusSessionId is int fid ? await db.FocusSessions.FindAsync([fid], ct) : null;
        if (focus is null)
        {
            if (minutes <= 0) return;
            var goal = await db.SkillGoals.FirstOrDefaultAsync(g => g.HabitId == a.HabitId && g.Placement == "focus" && g.DoneOn == null, ct);
            focus = new FocusSession { HabitId = a.HabitId, SkillGoalId = goal?.Id, GoalTitle = goal?.Title, EndedAt = now, Minutes = 0 };
            db.FocusSessions.Add(focus);
            await db.SaveChangesAsync(ct); // needs its id; inside the command transaction
            a.FocusSessionId = focus.Id;
            a.SkillGoalId = goal?.Id;
        }
        var change = minutes - focus.Minutes;
        focus.Minutes = minutes;
        if (change != 0 && focus.SkillGoalId is int gid && await db.SkillGoals.FindAsync([gid], ct) is { } g)
            g.InvestedMinutes = Math.Max(0, g.InvestedMinutes + change);
    }

    internal sealed record Coverage(int Minutes, string? Ref, Guid? ReviewId);

    /// <summary>
    /// Minutes a watch workout already put on the same habit day. A shared source ref
    /// ("garmin:&lt;id&gt;") is a match; an overlapping workout without one is a provisional
    /// match with an explicit overlap review, until the owner says same or different.
    /// </summary>
    static async Task<Coverage> WorkoutCoverageAsync(Cmd c, PracticeSessionRecord record, List<PracticeSegment> segments, int habitId, DateOnly day)
    {
        var db = c.Db;
        var refs = FromJson<List<string>>(record.OriginRefsJson).Concat(segments.Where(s => !s.Withdrawn && s.SourceRef is not null).Select(s => s.SourceRef!))
            .Where(r => r.StartsWith("garmin:", StringComparison.Ordinal)).Distinct().ToList();
        var reviews = await db.PracticeReviews.Where(r => r.OwnerId == c.Owner && r.Kind == "overlap" && r.SubjectId == record.Id).ToListAsync(c.Ct);
        bool Different(string r) => reviews.Any(x => x.SubjectRef == r && x.State == "resolved" && x.DetailJson != null && x.DetailJson.Contains("\"different\""));

        foreach (var r in refs)
        {
            if (Different(r)) continue;
            if (await CreditedWorkoutAsync(db, r["garmin:".Length..], habitId, day, record.TimeZone, c.Ct) is int minutes) return new(minutes, r, null);
        }

        // No shared ref: look for an already-credited workout on the same habit overlapping the timed segments.
        var timed = segments.Where(s => !s.Withdrawn && s.StartUtc is not null && s.EndUtc is not null).ToList();
        if (timed.Count == 0) return new(0, null, null);
        var from = timed.Min(s => s.StartUtc!.Value).AddDays(-1);
        var to = timed.Max(s => s.EndUtc!.Value).AddMinutes(WorkoutStore.OverlapToleranceMinutes);
        var near = await db.Workouts.AsNoTracking().Include(w => w.DataSource).Where(w => w.ExternalId != null && w.StartedAt >= from && w.StartedAt <= to).ToListAsync(c.Ct);
        foreach (var w in near)
        {
            var wEnd = w.EndedAt ?? w.StartedAt.AddMinutes(Math.Max(0, w.DurationMinutes));
            if (!timed.Any(s => WorkoutStore.Overlaps(s.StartUtc!.Value, s.EndUtc!.Value, w.StartedAt, wEnd))) continue;
            var key = "garmin:" + w.ExternalId;
            if (Different(key)) continue;
            if (await CreditedWorkoutAsync(db, w.ExternalId!, habitId, day, record.TimeZone, c.Ct) is not int minutes) continue;
            var review = reviews.FirstOrDefault(x => x.SubjectRef == key);
            if (review is null)
            {
                review = new PracticeReview
                {
                    Id = Guid.NewGuid(), OwnerId = c.Owner, Kind = "overlap", SubjectId = record.Id, SubjectRevision = 0, SubjectRef = key, CreatedAt = c.Now,
                    DetailJson = Json(new { workoutMinutes = minutes, habitId }),
                };
                db.PracticeReviews.Add(review);
            }
            return new(minutes, key, review.State == "open" ? review.Id : null);
        }
        return new(0, null, null);
    }

    /// <summary>The workout's minutes when its own habit write landed on this habit and day.</summary>
    internal static async Task<int?> CreditedWorkoutAsync(AppDbContext db, string externalId, int habitId, DateOnly day, string timeZone, CancellationToken ct)
    {
        var w = await db.Workouts.AsNoTracking().Include(x => x.DataSource).FirstOrDefaultAsync(x => x.ExternalId == externalId, ct);
        if (w?.DataSource is null || w.DurationMinutes <= 0) return null;
        if (LocalToday(w.StartedAt, timeZone) != day) return null;
        if (await WorkoutHabitAsync(db, w.Type, w.Title) != habitId) return null;
        var receipt = WorkoutStore.RequestId(w.DataSource.Kind, externalId);
        return await db.AppliedRequests.AnyAsync(r => r.Id == receipt, ct) ? w.DurationMinutes : null;
    }

    /// <summary>The habit a workout ticks (mirrors WorkoutStore.TickHabitAsync).</summary>
    internal static async Task<int?> WorkoutHabitAsync(AppDbContext db, string type, string? title)
    {
        var habits = await WorkoutStore.HabitsAsync(db);
        if (WorkoutStore.IsWriting(type, title)) return (await PractiseHubEndpoints.ResolvedHabitsAsync(db)).Writing ?? habits.Other;
        return type switch { "Strength" => habits.Strength, "Run" => habits.Run, _ => habits.Other };
    }
}

public static partial class PracticeCommands
{
    /// <summary>
    /// A watch workout arriving after a v2 session already credited the same habit day: the
    /// session's contribution shrinks so the day ends at the larger of the two, exactly as when
    /// the workout arrives first. A shared ref matches outright; an overlap without one opens a
    /// review and stays provisional until the owner says same or different.
    /// Called by the workout store just before the workout's own habit write.
    /// </summary>
    public static async Task AbsorbWorkoutAsync(AppDbContext db, SourceKind kind, string externalId, int habitId, DateOnly day, int minutes,
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset now, CancellationToken ct = default)
    {
        if (minutes <= 0) return;
        var receipt = WorkoutStore.RequestId(kind, externalId);
        if (await db.AppliedRequests.AnyAsync(r => r.Id == receipt, ct)) return;
        var key = "garmin:" + externalId;
        var allocations = await db.PracticeAllocations.Where(a => a.HabitId == habitId && a.LocalDate == day && a.State == "credited").ToListAsync(ct);
        if (allocations.Count == 0) return;
        await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        foreach (var a in allocations)
        {
            var record = await db.PracticeSessionRecords.FirstOrDefaultAsync(s => s.Id == a.SessionId && s.State == "active", ct);
            if (record is null) continue;
            var segments = await SegmentsAsync(db, record.Id, ct);
            var shared = FromJson<List<string>>(record.OriginRefsJson).Contains(key) || segments.Any(s => !s.Withdrawn && s.SourceRef == key);
            var overlap = segments.Any(s => !s.Withdrawn && s.StartUtc is { } ss && s.EndUtc is { } se && WorkoutStore.Overlaps(ss, se, start, end));
            if (!shared && !overlap) continue;
            var review = await db.PracticeReviews.FirstOrDefaultAsync(r => r.OwnerId == record.OwnerId && r.Kind == "overlap" && r.SubjectId == record.Id && r.SubjectRef == key, ct);
            if (review is { State: "resolved" } && review.DetailJson?.Contains("\"different\"") == true) continue;
            if (!shared && review is null)
                db.PracticeReviews.Add(new PracticeReview
                {
                    Id = Guid.NewGuid(), OwnerId = record.OwnerId, Kind = "overlap", SubjectId = record.Id, SubjectRef = key, CreatedAt = now,
                    DetailJson = Json(new { workoutMinutes = minutes, habitId }),
                });
            var sessionCredit = a.CreditedMinutes + a.WorkoutCoveredMinutes;
            var contribution = Math.Max(0, sessionCredit - minutes);
            await ApplyHabitDeltaAsync(db, a, contribution - a.CreditedMinutes, ct);
            a.CreditedMinutes = contribution;
            a.WorkoutCoveredMinutes = Math.Min(sessionCredit, minutes);
            a.WorkoutRef = key;
            a.Reason = shared ? "covered_by_workout" : "possible_watch_overlap";
            a.UpdatedAt = now;
            break;
        }
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }
}
