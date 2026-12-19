using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Unified, owner-scoped Writing history and review read (M02, M03, M10, M16, M17, M18, M19).
/// Combines v2 challenge completions, standalone drills/book sessions, book checkpoints,
/// candidate song trials, legacy Practise Hub writing sessions and Garmin writing workouts
/// into one timeline without manufacturing challenge completions from legacy day counts and
/// without ever returning response text, private note paths or unshared song lyrics.
/// </summary>
public static class PracticeWritingHistory
{
    public sealed record HabitBinding(int? HabitId, string? Name, bool MappedExplicitly);

    public sealed record OverlapPrompt(Guid ReviewId, string WorkoutRef);

    public sealed record TimelineEntry(
        string Id,
        string Kind,
        DateOnly Date,
        DateTimeOffset OccurredAt,
        string Title,
        string? ProgrammeId,
        Guid? RunId,
        string? Purpose,
        string PurposeGroup,
        int? Day,
        int? TotalDays,
        string Area,
        string Medium,
        Guid? SessionId,
        int? SessionRevision,
        int? RecordedSeconds,
        int CreditedMinutes,
        bool Untimed,
        bool Estimated,
        string State,
        string Source,
        Guid? SongId,
        string? SongTitle,
        IReadOnlyList<string> Reasons,
        string? LegacyGap,
        OverlapPrompt? OverlapReview,
        string? CandidateState,
        string? DecisionNote);

    public sealed record HonestSummary(
        int CompletedSteps,
        int ReportedMinutes,
        int CreditedMinutes,
        int UntimedSessions,
        int TotalEntries,
        int LegacyGaps,
        string Headline);

    public sealed record SongRef(Guid Uid, int Id, string Title, string Stage, int Revision, bool Archived);

    public sealed record PreferenceItem(Guid Id, int Revision, string Kind, string Key, string? Value, bool Consented, DateTimeOffset UpdatedAt);

    public sealed record CheckpointItem(Guid Id, int Revision, string BookId, string Unit, string Stage, string Field, int RemainingSeconds, string Source, DateTimeOffset UpdatedAt);

    public sealed record CandidateSummary(
        Guid Id,
        int Revision,
        Guid IdeaId,
        string IntendedEffect,
        Guid? SourceRunId,
        Guid? SourceStepId,
        Guid? TargetSongId,
        string? TargetSongTitle,
        int? TargetSongRevision,
        string? Section,
        string State,
        string? DecisionNote,
        DateTimeOffset UpdatedAt);

    public sealed record PurposeReview(
        string Purpose,
        int CompletedAttempts,
        int ReportedMinutes,
        int UntimedSessions,
        int CandidatesTried,
        int CandidatesKeptOrAdapted,
        IReadOnlyList<string> ListenerNotes,
        IReadOnlyList<string> Corrections,
        IReadOnlyList<string> EvidenceIds,
        string Observation);

    public sealed record NextTestProposal(string Title, string ProgrammeId, string Reason, IReadOnlyList<string> EvidenceIds);

    public sealed record ReviewView(
        string EvidenceBasis,
        IReadOnlyList<PurposeReview> ByPurpose,
        NextTestProposal NextTest);

    public sealed record HistoryResponse(
        HabitBinding WritingHabit,
        HonestSummary Summary,
        IReadOnlyList<TimelineEntry> Entries,
        IReadOnlyList<PreferenceItem> Preferences,
        IReadOnlyList<CheckpointItem> BookCheckpoints,
        IReadOnlyList<CandidateSummary> Candidates,
        IReadOnlyList<SongRef> Songs,
        ReviewView Review);

    public static string InferArea(string rawArea, string? promptRef)
    {
        if (!string.IsNullOrWhiteSpace(rawArea) && rawArea != "unknown" && V2Protocol.WritingAreas.Contains(rawArea))
            return rawArea;
        if (string.IsNullOrWhiteSpace(promptRef)) return "unknown";
        var prefix = promptRef.Split('.')[0].ToLowerInvariant();
        return prefix switch
        {
            "low-friction" or "observation" => "observation_ideas",
            "imagery" or "metaphor" or "prose-clarity" or "word-ladder" => "imagery_wordcraft",
            "hooks" => "hooks_central_line",
            "prosody" or "keys-roman" or "stress" => "rhythm_prosody",
            "one-sitting" or "connecting" or "consumption" => "structure_arc",
            "subtext" or "subtext-scenes" or "franklin-copywork" or "copywork" => "revision_finishing",
            _ => "unknown",
        };
    }

    public static string PurposeBucket(string? purpose, string? programmeId, string? medium = null)
    {
        var p = $"{purpose} {programmeId}".ToLowerInvariant();
        if (p.Contains("restart") || p.Contains("low-friction") || p.Contains("ignition")) return "Restart";
        if (p.Contains("explore") || p.Contains("consumption") || medium == "listening") return "Explore";
        return "Sharpen";
    }

    public static string NormalizeMedium(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "paper" => "paper",
        "obsidian" => "obsidian",
        "typed" or "in-app" or "in_app" => "in-app",
        "listening" or "silent" => "listening",
        _ => "unknown",
    };

    public static string FormatHeadline(int completedSteps, int reportedMinutes, int untimedSessions)
    {
        static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        return $"{Plural(completedSteps, "day", "days")} done · {Plural(reportedMinutes, "minute", "minutes")} reported · {Plural(untimedSessions, "session", "sessions")} untimed";
    }

    public static async Task<HistoryResponse> BuildAsync(AppDbContext db, Guid owner, DateOnly today, CancellationToken ct = default)
    {
        var resolved = await PractiseHubEndpoints.ResolvedHabitsAsync(db);
        var rawSecret = await db.AppSecrets.AsNoTracking().Where(s => s.Key == "practisehub.habits").Select(s => s.Value).FirstOrDefaultAsync(ct);
        var mappedExplicitly = false;
        if (rawSecret is not null)
        {
            try { mappedExplicitly = JsonSerializer.Deserialize<PractiseHabits>(rawSecret)?.Writing is not null; }
            catch (JsonException) { }
        }
        var habitName = resolved.Writing is int hid
            ? await db.Habits.AsNoTracking().Where(h => h.Id == hid).Select(h => h.Name).FirstOrDefaultAsync(ct)
            : null;
        var binding = new HabitBinding(resolved.Writing, habitName, mappedExplicitly);

        await PracticeCommands.SeedSongsAsync(db, owner, DateTimeOffset.UtcNow, ct);
        var songs = await db.SongProjects.AsNoTracking()
            .Where(s => s.Uid != null)
            .OrderByDescending(s => s.UpdatedAt)
            .Select(s => new SongRef(s.Uid!.Value, s.Id, s.Title, s.Stage, s.Revision, s.Stage == "archived"))
            .ToListAsync(ct);
        var songByUid = songs.ToDictionary(s => s.Uid);

        var runs = await db.PracticeRuns.AsNoTracking().Where(r => r.OwnerId == owner).ToListAsync(ct);
        var runById = runs.ToDictionary(r => r.Id);
        var steps = await db.PracticeStepSnapshots.AsNoTracking().Where(s => s.OwnerId == owner).ToListAsync(ct);
        var completions = await db.PracticeCompletions.AsNoTracking().Where(c => c.OwnerId == owner).OrderByDescending(c => c.CompletedAt).ToListAsync(ct);
        var sessions = await db.PracticeSessionRecords.AsNoTracking().Where(s => s.OwnerId == owner).ToListAsync(ct);
        var sessionById = sessions.ToDictionary(s => s.Id);
        var allocations = await db.PracticeAllocations.AsNoTracking().Where(a => a.OwnerId == owner).ToListAsync(ct);
        var allocBySession = allocations.ToLookup(a => a.SessionId);
        var openReviews = await db.PracticeReviews.AsNoTracking()
            .Where(r => r.OwnerId == owner && r.State == "open" && r.Kind == "overlap")
            .ToListAsync(ct);
        var overlapBySession = openReviews.Where(r => r.SubjectRef != null).GroupBy(r => r.SubjectId)
            .ToDictionary(g => g.Key, g => new OverlapPrompt(g.First().Id, g.First().SubjectRef!));

        var entries = new List<TimelineEntry>();
        var completionSessionIds = new HashSet<Guid>();
        var v2LegacyRefs = new HashSet<string>(StringComparer.Ordinal);
        var v2GarminRefs = new HashSet<string>(StringComparer.Ordinal);

        foreach (var s in sessions)
        {
            foreach (var r in ParseList(s.OriginRefsJson))
            {
                if (r.StartsWith("practisehub:", StringComparison.Ordinal)) v2LegacyRefs.Add(r["practisehub:".Length..]);
                if (r.StartsWith("garmin:", StringComparison.Ordinal)) v2GarminRefs.Add(r["garmin:".Length..]);
            }
        }
        foreach (var a in allocations.Where(a => a.WorkoutRef != null && a.WorkoutRef.StartsWith("garmin:", StringComparison.Ordinal)))
            v2GarminRefs.Add(a.WorkoutRef!["garmin:".Length..]);

        // 1. Challenge step completions (active and undone; undone never counts toward completedSteps).
        foreach (var comp in completions)
        {
            runById.TryGetValue(comp.RunId, out var run);
            var step = steps.FirstOrDefault(s => s.RunId == comp.RunId && s.StepId == comp.StepId && s.Revision == comp.StepRevision)
                ?? steps.FirstOrDefault(s => s.RunId == comp.RunId && s.StepId == comp.StepId);
            var totalDays = steps.Where(s => s.RunId == comp.RunId && s.State != "superseded").Select(s => s.StepId).Distinct().Count();
            PracticeSessionRecord? sess = null;
            if (comp.SessionId is Guid sid && sessionById.TryGetValue(sid, out var found))
            {
                sess = found;
                completionSessionIds.Add(sid);
            }
            var (credited, reasons) = CreditInfo(sess, allocBySession);
            var date = sess?.LocalDate ?? DateOnly.FromDateTime(comp.CompletedAt.UtcDateTime);
            var catStep = step is not null ? WritingCatalogue.FindStep(step.PromptRef) : null;
            var title = catStep?.Title ?? (step?.PromptRef.StartsWith("manual.", StringComparison.Ordinal) == true ? "Manual checkpoint" : run?.Purpose ?? "Challenge step");
            var medium = NormalizeMedium(comp.Mode);
            var area = InferArea(step?.Area ?? "unknown", step?.PromptRef);
            var untimed = comp.State == "active" && (sess is null || sess.RecordedSeconds is null);
            var overlap = sess is not null && overlapBySession.TryGetValue(sess.Id, out var ov) ? ov : null;

            entries.Add(new TimelineEntry(
                Id: $"completion:{comp.Id}",
                Kind: "challenge_step",
                Date: date,
                OccurredAt: comp.CompletedAt,
                Title: title,
                ProgrammeId: run?.ProgrammeId,
                RunId: comp.RunId,
                Purpose: run?.Purpose,
                PurposeGroup: PurposeBucket(run?.Purpose, run?.ProgrammeId, medium),
                Day: step is null ? null : step.Position + 1,
                TotalDays: totalDays > 0 ? totalDays : null,
                Area: area,
                Medium: medium,
                SessionId: sess?.Id,
                SessionRevision: sess?.Revision,
                RecordedSeconds: comp.State == "undone" ? 0 : sess?.RecordedSeconds,
                CreditedMinutes: comp.State == "undone" ? 0 : credited,
                Untimed: untimed,
                Estimated: sess?.Estimated ?? false,
                State: comp.State,
                Source: comp.DeviceId,
                SongId: null,
                SongTitle: null,
                Reasons: reasons,
                LegacyGap: null,
                OverlapReview: overlap,
                CandidateState: null,
                DecisionNote: null));
        }

        // 2. Standalone v2 writing sessions (short craft drills, book sessions, general writing practice).
        foreach (var sess in sessions.Where(s => !completionSessionIds.Contains(s.Id) && IsWritingSession(s)))
        {
            var refs = ParseList(sess.OriginRefsJson);
            var tagMap = ParseTagRefs(refs);
            var kind = tagMap.TryGetValue("kind", out var k) ? k
                : sess.Source == "ghostie_drill" || tagMap.ContainsKey("drill") ? "craft_drill"
                : sess.Source == "ghostie_book" || tagMap.ContainsKey("book") ? "book_stage"
                : "writing_session";
            var area = InferArea(tagMap.GetValueOrDefault("area", "unknown"), tagMap.GetValueOrDefault("drill") ?? tagMap.GetValueOrDefault("book"));
            var medium = NormalizeMedium(tagMap.GetValueOrDefault("medium", sess.Source == "ghostie_drill" || sess.Source == "ghostie_book" ? "in-app" : "unknown"));
            var title = tagMap.GetValueOrDefault("title")
                ?? (tagMap.TryGetValue("drill", out var drillName) ? $"Craft drill · {drillName}"
                : tagMap.TryGetValue("book", out var bookName) ? $"Book exercise · {bookName}"
                : "Writing practice");
            Guid? songUid = tagMap.TryGetValue("song", out var songRaw) && Guid.TryParse(songRaw, out var parsedSong) ? parsedSong : null;
            var songTitle = songUid is Guid su && songByUid.TryGetValue(su, out var sr) ? sr.Title : null;
            var (credited, reasons) = CreditInfo(sess, allocBySession);
            var overlap = overlapBySession.TryGetValue(sess.Id, out var ov) ? ov : null;

            entries.Add(new TimelineEntry(
                Id: $"session:{sess.Id}",
                Kind: kind,
                Date: sess.LocalDate,
                OccurredAt: sess.CreatedAt,
                Title: title,
                ProgrammeId: tagMap.GetValueOrDefault("programme"),
                RunId: null,
                Purpose: tagMap.GetValueOrDefault("purpose"),
                PurposeGroup: PurposeBucket(tagMap.GetValueOrDefault("purpose"), tagMap.GetValueOrDefault("programme") ?? kind, medium),
                Day: null,
                TotalDays: null,
                Area: area,
                Medium: medium,
                SessionId: sess.Id,
                SessionRevision: sess.Revision,
                RecordedSeconds: sess.State == "void" ? 0 : sess.RecordedSeconds,
                CreditedMinutes: sess.State == "void" ? 0 : credited,
                Untimed: sess.State == "active" && sess.RecordedSeconds is null,
                Estimated: sess.Estimated,
                State: sess.State,
                Source: sess.Source,
                SongId: songUid,
                SongTitle: songTitle,
                Reasons: reasons,
                LegacyGap: null,
                OverlapReview: overlap,
                CandidateState: null,
                DecisionNote: null));
        }

        // 3. Book checkpoints (M17).
        var checkpoints = await db.PracticeBookCheckpoints.AsNoTracking()
            .Where(b => b.OwnerId == owner)
            .OrderByDescending(b => b.UpdatedAt)
            .Select(b => new CheckpointItem(b.Id, b.Revision, b.BookId, b.Unit, b.Stage, b.Field, b.RemainingSeconds, b.Source, b.UpdatedAt))
            .ToListAsync(ct);

        // 4. Candidate song trials (M13, M16 — omitting private passage and song lyrics!).
        var candidateRows = await db.PracticeCandidates.AsNoTracking()
            .Where(c => c.OwnerId == owner)
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync(ct);
        var candidates = candidateRows.Select(c =>
        {
            var songTitle = c.TargetSongId is Guid su && songByUid.TryGetValue(su, out var sr) ? sr.Title : null;
            return new CandidateSummary(c.Id, c.Revision, c.IdeaId, c.IntendedEffect, c.SourceRunId, c.SourceStepId,
                c.TargetSongId, songTitle, c.TargetSongRevision, c.Section, c.State, c.DecisionNote, c.UpdatedAt);
        }).ToList();

        foreach (var c in candidates)
        {
            var srcRun = c.SourceRunId is Guid rid && runById.TryGetValue(rid, out var r) ? r : null;
            entries.Add(new TimelineEntry(
                Id: $"candidate:{c.Id}",
                Kind: "candidate_trial",
                Date: DateOnly.FromDateTime(c.UpdatedAt.UtcDateTime),
                OccurredAt: c.UpdatedAt,
                Title: c.TargetSongTitle is not null
                    ? $"Candidate for {c.TargetSongTitle}{(c.Section is not null ? $" ({c.Section})" : "")}"
                    : "Candidate sent to Studio Motif Bank",
                ProgrammeId: srcRun?.ProgrammeId,
                RunId: c.SourceRunId,
                Purpose: c.IntendedEffect,
                PurposeGroup: PurposeBucket(srcRun?.Purpose, srcRun?.ProgrammeId),
                Day: null,
                TotalDays: null,
                Area: "hooks_central_line",
                Medium: "in-app",
                SessionId: null,
                SessionRevision: null,
                RecordedSeconds: null,
                CreditedMinutes: 0,
                Untimed: false,
                Estimated: false,
                State: "active",
                Source: "studio_handoff",
                SongId: c.TargetSongId,
                SongTitle: c.TargetSongTitle,
                Reasons: [],
                LegacyGap: null,
                OverlapReview: null,
                CandidateState: c.State,
                DecisionNote: c.DecisionNote));
        }

        // 5. Legacy Practise Hub writing sessions (honest gap labels; old day numbers never manufacture completions!).
        var legacySessions = await db.PractiseSessions.AsNoTracking()
            .Where(s => s.Instrument == "writing")
            .OrderByDescending(s => s.RecordedAt)
            .ToListAsync(ct);
        var legacyGapCount = 0;
        foreach (var leg in legacySessions.Where(l => !v2LegacyRefs.Contains(l.ExternalId)))
        {
            var mentionsChallenge = leg.Activity.Contains("challenge", StringComparison.OrdinalIgnoreCase)
                || (leg.Name?.Contains("day ", StringComparison.OrdinalIgnoreCase) ?? false);
            string? gap = mentionsChallenge
                ? "Legacy day summary only — prompt and response were not stored; not counted as a v2 challenge completion."
                : leg.HabitId is null && leg.DurationMinutes > 0
                    ? "Recorded in legacy Practise Hub; minutes were not added to the habit (outside backfill window or covered by a watch workout)."
                    : null;
            if (gap is not null) legacyGapCount++;
            entries.Add(new TimelineEntry(
                Id: $"legacy:{leg.ExternalId}",
                Kind: "legacy_session",
                Date: leg.RecordedOn,
                OccurredAt: leg.RecordedAt,
                Title: leg.Name ?? leg.Activity,
                ProgrammeId: mentionsChallenge ? "legacy-challenge-summary" : null,
                RunId: null,
                Purpose: leg.Label,
                PurposeGroup: PurposeBucket(leg.Name, leg.Activity),
                Day: null,
                TotalDays: null,
                Area: InferArea(leg.Area, leg.Activity),
                Medium: "unknown",
                SessionId: null,
                SessionRevision: null,
                RecordedSeconds: leg.DurationMinutes > 0 ? leg.DurationMinutes * 60 : null,
                CreditedMinutes: leg.HabitId is not null ? leg.DurationMinutes : 0,
                Untimed: leg.DurationMinutes == 0,
                Estimated: false,
                State: "active",
                Source: "practise_hub_v1",
                SongId: null,
                SongTitle: null,
                Reasons: leg.HabitId is null && leg.DurationMinutes > 0 ? ["legacy_uncredited"] : [],
                LegacyGap: gap,
                OverlapReview: null,
                CandidateState: null,
                DecisionNote: null));
        }

        // 6. Independent Garmin Writing workouts not already paired with a v2 session.
        var workouts = await db.Workouts.AsNoTracking().Include(w => w.DataSource)
            .OrderByDescending(w => w.StartedAt)
            .ToListAsync(ct);
        foreach (var w in workouts.Where(w => WorkoutStore.IsWriting(w.Type, w.Title) && (w.ExternalId == null || !v2GarminRefs.Contains(w.ExternalId))))
        {
            var receipt = w.DataSource is not null && w.ExternalId is not null
                ? WorkoutStore.RequestId(w.DataSource.Kind, w.ExternalId) : Guid.Empty;
            var credited = receipt != Guid.Empty && await db.AppliedRequests.AsNoTracking().AnyAsync(r => r.Id == receipt, ct)
                ? w.DurationMinutes : 0;
            entries.Add(new TimelineEntry(
                Id: $"garmin:{w.ExternalId ?? w.Id.ToString()}",
                Kind: "garmin_workout",
                Date: DateOnly.FromDateTime(w.StartedAt.UtcDateTime),
                OccurredAt: w.StartedAt,
                Title: string.IsNullOrWhiteSpace(w.Title) ? "Garmin Writing workout" : w.Title!,
                ProgrammeId: null,
                RunId: null,
                Purpose: null,
                PurposeGroup: "Restart",
                Day: null,
                TotalDays: null,
                Area: "unknown",
                Medium: "paper",
                SessionId: null,
                SessionRevision: null,
                RecordedSeconds: w.DurationMinutes * 60,
                CreditedMinutes: credited,
                Untimed: w.DurationMinutes == 0,
                Estimated: false,
                State: "active",
                Source: "garmin",
                SongId: null,
                SongTitle: null,
                Reasons: credited == 0 && w.DurationMinutes > 0 ? ["outside_backfill_window"] : [],
                LegacyGap: null,
                OverlapReview: null,
                CandidateState: null,
                DecisionNote: null));
        }

        var ordered = entries.OrderByDescending(e => e.Date).ThenByDescending(e => e.OccurredAt).ToList();

        // Honest aggregate counts: count each v2 session's time once even if multiple steps shared one sessionId.
        var activeCompletions = completions.Count(c => c.State == "active");
        var activeWritingEntries = ordered.Where(e => e.State == "active" && e.Kind != "candidate_trial").ToList();
        var seenSessions = new HashSet<Guid>();
        var totalReportedSeconds = 0;
        var totalCreditedMinutes = 0;
        var untimedSessions = 0;
        foreach (var e in activeWritingEntries)
        {
            if (e.SessionId is Guid sid && !seenSessions.Add(sid)) continue;
            if (e.Untimed) untimedSessions++;
            totalReportedSeconds += e.RecordedSeconds ?? 0;
            totalCreditedMinutes += e.CreditedMinutes;
        }
        var reportedMinutes = PracticeCredit.CreditedMinutes(totalReportedSeconds);
        var summary = new HonestSummary(
            CompletedSteps: activeCompletions,
            ReportedMinutes: reportedMinutes,
            CreditedMinutes: totalCreditedMinutes,
            UntimedSessions: untimedSessions,
            TotalEntries: ordered.Count,
            LegacyGaps: legacyGapCount,
            Headline: FormatHeadline(activeCompletions, reportedMinutes, untimedSessions));

        var preferences = await db.PracticePreferences.AsNoTracking()
            .Where(p => p.OwnerId == owner && p.State == "active")
            .OrderBy(p => p.Key)
            .Select(p => new PreferenceItem(p.Id, p.Revision, p.Kind, p.Key, p.Value, p.Consented, p.UpdatedAt))
            .ToListAsync(ct);

        var review = BuildReview(ordered, candidates, preferences);
        return new HistoryResponse(binding, summary, ordered, preferences, checkpoints, candidates, songs, review);
    }

    /// <summary>
    /// Project active v2 writing sessions into <see cref="PractiseSession"/> rows so
    /// GET /api/practise-hub/progress?instrument=writing includes v2 sessions without double-counting v1 imports.
    /// </summary>
    public static async Task<List<PractiseSession>> V2SessionsForProgressAsync(AppDbContext db, Guid owner, CancellationToken ct = default)
    {
        var existingExt = (await db.PractiseSessions.AsNoTracking()
            .Where(s => s.Instrument == "writing")
            .Select(s => s.ExternalId)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

        var sessions = await db.PracticeSessionRecords.AsNoTracking()
            .Where(s => s.OwnerId == owner && s.State == "active")
            .ToListAsync(ct);
        var completions = await db.PracticeCompletions.AsNoTracking()
            .Where(c => c.OwnerId == owner && c.State == "active" && c.SessionId != null)
            .ToListAsync(ct);
        var steps = await db.PracticeStepSnapshots.AsNoTracking()
            .Where(s => s.OwnerId == owner)
            .ToListAsync(ct);

        var result = new List<PractiseSession>();
        foreach (var s in sessions.Where(IsWritingSession))
        {
            var refs = ParseList(s.OriginRefsJson);
            if (refs.Any(r => r.StartsWith("practisehub:", StringComparison.Ordinal) && existingExt.Contains(r["practisehub:".Length..])))
                continue;
            var tagMap = ParseTagRefs(refs);
            var comp = completions.FirstOrDefault(c => c.SessionId == s.Id);
            var step = comp is null ? null : steps.FirstOrDefault(st => st.RunId == comp.RunId && st.StepId == comp.StepId && st.Revision == comp.StepRevision);
            var area = InferArea(step?.Area ?? tagMap.GetValueOrDefault("area", "unknown"), step?.PromptRef ?? tagMap.GetValueOrDefault("drill"));
            if (!PractiseProgress.AreasFor["writing"].Contains(area)) area = "observation_ideas";
            var mins = PracticeCredit.CreditedMinutes(s.RecordedSeconds);
            result.Add(new PractiseSession
            {
                ExternalId = $"v2:{s.Id}",
                Instrument = "writing",
                Area = area,
                Activity = step?.PromptRef ?? tagMap.GetValueOrDefault("drill") ?? s.Source,
                Kind = "session",
                Name = tagMap.GetValueOrDefault("title") ?? (step is not null ? WritingCatalogue.FindStep(step.PromptRef)?.Title : "Ghostie Writing"),
                DurationMinutes = mins,
                RecordedOn = s.LocalDate,
                RecordedAt = s.CreatedAt,
                ReceivedAt = s.UpdatedAt,
            });
        }
        return result;
    }

    static ReviewView BuildReview(IReadOnlyList<TimelineEntry> entries, IReadOnlyList<CandidateSummary> candidates, IReadOnlyList<PreferenceItem> prefs)
    {
        var purposes = new[] { "Restart", "Sharpen", "Explore" };
        var groups = new List<PurposeReview>();
        var hasSharedTrials = candidates.Count > 0;

        foreach (var p in purposes)
        {
            var inGroup = entries.Where(e => e.State == "active" && e.PurposeGroup == p && e.Kind != "candidate_trial").ToList();
            var seen = new HashSet<Guid>();
            var secs = 0;
            var untimed = 0;
            foreach (var e in inGroup)
            {
                if (e.SessionId is Guid sid && !seen.Add(sid)) continue;
                if (e.Untimed) untimed++;
                secs += e.RecordedSeconds ?? 0;
            }
            var mins = PracticeCredit.CreditedMinutes(secs);
            var cands = entries.Where(e => e.Kind == "candidate_trial" && e.PurposeGroup == p).ToList();
            var kept = cands.Count(c => c.CandidateState is "kept" or "adapted");
            var listenerNotes = prefs.Where(x => x.Kind == "observation" && x.Key.StartsWith($"writing.listener.{p.ToLowerInvariant()}", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.Value))
                .Select(x => $"{x.Value} [obs:{x.Id}]").ToList();
            var corrections = prefs.Where(x => x.Kind is "statement" or "observation" && x.Key.StartsWith($"writing.correction.{p.ToLowerInvariant()}", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.Value))
                .Select(x => $"{x.Value} [note:{x.Id}]").ToList();
            var evidenceIds = inGroup.Select(e => e.Id)
                .Concat(cands.Select(c => c.Id))
                .Concat(prefs.Where(x => x.Key.Contains(p.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)).Select(x => $"pref:{x.Id}"))
                .Take(12).ToList();

            var obs = inGroup.Count == 0 && cands.Count == 0
                ? $"No {p.ToLowerInvariant()} sessions recorded yet."
                : p == "Restart"
                    ? $"{inGroup.Count} completed {(inGroup.Count == 1 ? "attempt" : "attempts")} ({mins} min reported, {untimed} untimed). Returning to the page counts even when no words are shared."
                : p == "Sharpen"
                    ? $"{inGroup.Count} craft/challenge {(inGroup.Count == 1 ? "attempt" : "attempts")} ({mins} min reported, {untimed} untimed); {cands.Count} song {(cands.Count == 1 ? "candidate" : "candidates")} sent, {kept} kept or adapted."
                    : $"{inGroup.Count} exploration/listening {(inGroup.Count == 1 ? "attempt" : "attempts")} ({mins} min reported, {untimed} untimed). Deliberate listening counts without requiring written lyrics.";

            groups.Add(new PurposeReview(p, inGroup.Count, mins, untimed, cands.Count, kept, listenerNotes, corrections, evidenceIds, obs));
        }

        var basis = hasSharedTrials
            ? "Based on recorded completions, self-reported durations, Studio candidate outcomes and saved listener notes. Minutes never imply lyric quality."
            : "Consistency and self-reported sessions only — no lyrics were shared, so Ghostie makes no claim about lyric quality.";

        var awaiting = candidates.FirstOrDefault(c => c.State == "awaiting_audition");
        NextTestProposal nextTest;
        if (awaiting is not null)
        {
            nextTest = new NextTestProposal(
                Title: awaiting.TargetSongTitle is not null ? $"Audition candidate in {awaiting.TargetSongTitle}" : "Audition pending Studio candidate",
                ProgrammeId: "hooks-7",
                Reason: "A selected line is waiting in Studio. Sing old and new versions blind before starting another programme.",
                EvidenceIds: [$"candidate:{awaiting.Id}"]);
        }
        else if (groups.Single(g => g.Purpose == "Restart").CompletedAttempts > 0 && groups.Single(g => g.Purpose == "Sharpen").CompletedAttempts == 0)
        {
            nextTest = new NextTestProposal(
                Title: "Try one focused hook constraint (Five Angles · 12 min)",
                ProgrammeId: "hooks-7",
                Reason: "You re-established momentum in Restart. Test whether one central-line drill yields a line worth auditioning.",
                EvidenceIds: groups.Single(g => g.Purpose == "Restart").EvidenceIds.Take(3).ToList());
        }
        else
        {
            nextTest = new NextTestProposal(
                Title: "7-Day Low-Friction Restart (10 min/day)",
                ProgrammeId: "restart-7",
                Reason: "Start small with a 10-minute stopping rule and delayed review after Day 7.",
                EvidenceIds: entries.Take(2).Select(e => e.Id).ToList());
        }

        return new ReviewView(basis, groups, nextTest);
    }

    static bool IsWritingSession(PracticeSessionRecord s)
    {
        if (s.PrimaryInstrument == "writing") return true;
        return ParseList(s.TagsJson).Contains("writing");
    }

    static (int Credited, List<string> Reasons) CreditInfo(PracticeSessionRecord? s, ILookup<Guid, PracticeAllocation> allocBySession)
    {
        if (s is null) return (0, ["duration_unknown"]);
        var mine = allocBySession[s.Id].ToList();
        var credited = s.State == "void" ? 0 : mine.Where(a => a.State == "credited").Sum(a => a.CreditedMinutes + a.WorkoutCoveredMinutes);
        var reasons = new List<string>();
        if (s.State == "void") reasons.Add("void");
        if (s.RecordedSeconds is null) reasons.Add("duration_unknown");
        if (s.Estimated) reasons.Add("estimated");
        reasons.AddRange(mine.Where(a => a.Reason is not null).Select(a => a.Reason!));
        return (credited, reasons.Distinct().ToList());
    }

    static List<string> ParseList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    static Dictionary<string, string> ParseTagRefs(IEnumerable<string> refs)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in refs)
        {
            var idx = r.IndexOf(':');
            if (idx > 0 && idx < r.Length - 1) map[r[..idx]] = r[(idx + 1)..];
        }
        return map;
    }
}
