using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.PractiseHubV2;
using Xunit;

namespace PersonalDashboard.Api.Tests;

/// <summary>Practise Hub protocol v2: commands, receipts, credit, change feed and pairings.</summary>
public class PractiseHubV2Tests
{
    static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    const string Today = "2026-12-11";
    static readonly DateOnly TodayDate = new(2026, 12, 11);

    static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    sealed record World(AppDbContext Db, int Voice, int Guitar, int Writing, PracticeAccess Owner);

    static async Task<World> Setup()
    {
        var db = Database();
        var voice = new Habit { Name = "Singing", TracksTime = true };
        var guitar = new Habit { Name = "Guitar", TracksTime = true };
        var writing = new Habit { Name = "Songwriting", TracksTime = true };
        db.Habits.AddRange(new Habit { Name = "Reading" }, voice, guitar, writing);
        await db.SaveChangesAsync();
        return new(db, voice.Id, guitar.Id, writing.Id, await PracticeOwner.OwnerAccessAsync(db));
    }

    static CommandEnvelope Env(string kind, Guid entity, int expected, object payload, Guid? op = null, string localDate = Today,
        int grant = PracticeAccess.OwnerGrantVersion, string device = "phone-1", IReadOnlyList<RelatedRevision>? related = null) =>
        new(op ?? Guid.NewGuid(), device, 2, grant, kind, entity, expected, Now, localDate, "UTC",
            JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web), related);

    static Task<CommandResult> Run(World w, CommandEnvelope env, DateTimeOffset? at = null, PracticeAccess? access = null) =>
        PracticeCommands.ExecuteAsync(w.Db, access ?? w.Owner, env, at ?? Now);

    static async Task<int> Minutes(World w, int habit, DateOnly? day = null) =>
        (await w.Db.HabitLogs.AsNoTracking().Where(l => l.HabitId == habit && (day == null || l.Date == day)).ToListAsync()).Sum(l => l.Minutes);

    static SegmentInput Timed(DateTimeOffset start, DateTimeOffset end, string device = "phone-1", string? sourceRef = null, string localDate = Today) =>
        new(Guid.NewGuid(), device, start, end, null, false, localDate, "UTC", sourceRef);

    static SegmentInput Untimed(int seconds, string device) => new(Guid.NewGuid(), device, null, null, seconds, false, Today, "UTC");

    static SessionSavePayload Save(string instrument, IReadOnlyList<SegmentInput>? segments = null, int? edited = null, IReadOnlyList<string>? tags = null,
        IReadOnlyList<string>? refs = null) => new("ghostie", instrument, tags, segments, edited, false, refs);

    static SessionCorrectPayload Correct(int? edited) => new(edited, null, null, null, "typo");

    // ---- Credit arithmetic (§3 rule 1-2) ----

    [Theory]
    [InlineData(29, 0)]
    [InlineData(30, 1)]
    [InlineData(89, 1)]
    [InlineData(90, 2)]
    [InlineData(3600, 60)]
    public void Credit_rounds_half_up_to_whole_minutes(int seconds, int minutes) => Assert.Equal(minutes, PracticeCredit.CreditedMinutes(seconds));

    [Fact]
    public void Unknown_duration_is_not_zero()
    {
        Assert.Null(PracticeCredit.RecordedSeconds([new PracticeCredit.Piece(null, null, null)], null));
        Assert.Equal(0, PracticeCredit.RecordedSeconds([new PracticeCredit.Piece(null, null, 0)], null));
        Assert.Equal(0, PracticeCredit.CreditedMinutes(null));
    }

    // ---- Mandatory credit tests ----

    [Fact]
    public async Task Five_minutes_inside_an_hour_credits_sixty_once()
    {
        var w = await Setup();
        var start = Now.AddHours(-3);
        var env = Env("session.save", Guid.NewGuid(), 0, Save("voice", [Timed(start, start.AddHours(1)), Timed(start.AddMinutes(20), start.AddMinutes(25), "desk-1")]));
        var r = await Run(w, env);
        Assert.Equal(200, r.HttpStatus);
        Assert.Equal(3600, r.Receipt!.Credit!.RecordedSeconds);
        Assert.Equal(60, r.Receipt.Credit.CreditedMinutes);
        Assert.Equal(60, await Minutes(w, w.Voice));

        var replay = await Run(w, env);
        Assert.Equal(V2Protocol.Status.Duplicate, replay.Receipt!.Status);
        Assert.Equal(60, await Minutes(w, w.Voice));
    }

    [Fact]
    public async Task Correct_five_to_sixty_to_forty_five_and_stale_replays_change_nothing()
    {
        var w = await Setup();
        var id = Guid.NewGuid();
        Assert.Equal(200, (await Run(w, Env("session.save", id, 0, Save("voice", edited: 300)))).HttpStatus);
        Assert.Equal(5, await Minutes(w, w.Voice));

        var to60 = Env("session.correct", id, 1, Correct(3600));
        Assert.Equal(55, (await Run(w, to60)).Receipt!.Credit!.Allocations.Single().DeltaMinutes);
        Assert.Equal(60, await Minutes(w, w.Voice));
        var to45 = Env("session.correct", id, 2, Correct(2700));
        Assert.Equal(200, (await Run(w, to45)).HttpStatus);
        Assert.Equal(45, await Minutes(w, w.Voice));

        // Retry twice: the same operation is a duplicate; a stale edit is a conflict with both versions.
        Assert.Equal(V2Protocol.Status.Duplicate, (await Run(w, to60)).Receipt!.Status);
        Assert.Equal(V2Protocol.Status.Duplicate, (await Run(w, to60)).Receipt!.Status);
        var stale = await Run(w, Env("session.correct", id, 1, Correct(3600)));
        Assert.Equal(409, stale.HttpStatus);
        Assert.Equal("stale_revision", stale.Receipt!.Conflict!.Reason);
        Assert.Equal(3, stale.Receipt.Conflict.CurrentRevision);
        Assert.NotNull(stale.Receipt.Conflict.Current);
        Assert.NotNull(stale.Receipt.Conflict.Submitted);
        Assert.Equal(45, await Minutes(w, w.Voice));
        Assert.Equal(1, await w.Db.FocusSessions.CountAsync());
        Assert.Equal(45, (await w.Db.FocusSessions.SingleAsync()).Minutes);
    }

    [Fact]
    public async Task Five_on_the_phone_and_seven_on_the_desktop_under_one_session_credit_twelve_once()
    {
        var w = await Setup();
        var id = Guid.NewGuid();
        await Run(w, Env("session.save", id, 0, Save("guitar", [Untimed(300, "phone-1")])));
        var desk = await Run(w, Env("session.save", id, 1, Save("guitar", [Untimed(420, "desk-1")]), device: "desk-1"));
        Assert.Equal(200, desk.HttpStatus);
        Assert.Equal(12, desk.Receipt!.Credit!.CreditedMinutes);
        Assert.Equal(12, await Minutes(w, w.Guitar));
        // The desktop sending the same create again is a conflict, not a second session.
        var again = await Run(w, Env("session.save", id, 0, Save("guitar", [Untimed(420, "desk-1")]), device: "desk-1"));
        Assert.Equal("already_exists", again.Receipt!.Conflict!.Reason);
        Assert.Equal(12, await Minutes(w, w.Guitar));
    }

    [Fact]
    public async Task Singing_and_guitar_at_once_count_once_with_both_tags()
    {
        var w = await Setup();
        var start = Now.AddHours(-2);
        var r = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", [Timed(start, start.AddMinutes(30))], tags: ["voice", "guitar"])));
        Assert.Equal(["voice", "guitar"], r.Receipt!.Session!.Tags);
        Assert.Equal(30, await Minutes(w, w.Voice));
        Assert.Equal(0, await Minutes(w, w.Guitar));
    }

    [Fact]
    public async Task A_session_across_midnight_and_its_later_correction_stay_on_the_original_day()
    {
        var w = await Setup();
        var id = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 10, 23, 50, 0, TimeSpan.Zero);
        await Run(w, Env("session.save", id, 0, Save("voice", [Timed(start, start.AddMinutes(30), localDate: "2026-12-10")]), localDate: "2026-12-10"));
        Assert.Equal(30, await Minutes(w, w.Voice, new DateOnly(2026, 12, 10)));
        Assert.Equal(0, await Minutes(w, w.Voice, TodayDate));

        var nextDay = await Run(w, Env("session.correct", id, 1, Correct(40 * 60)), Now.AddDays(1));
        Assert.Equal("2026-12-10", nextDay.Receipt!.Credit!.Allocations.Single().LocalDate);
        Assert.Equal(40, await Minutes(w, w.Voice, new DateOnly(2026, 12, 10)));
        Assert.Equal(0, await Minutes(w, w.Voice, TodayDate));
    }

    [Fact]
    public async Task Manual_minutes_on_the_same_day_are_preserved_through_correction_and_void()
    {
        var w = await Setup();
        await HabitWrites.AddMinutesAsync(w.Db, w.Voice, TodayDate, 10, Guid.NewGuid(), TodayDate);
        var id = Guid.NewGuid();
        await Run(w, Env("session.save", id, 0, Save("voice", edited: 20 * 60)));
        Assert.Equal(30, await Minutes(w, w.Voice));
        await Run(w, Env("session.correct", id, 1, Correct(5 * 60)));
        Assert.Equal(15, await Minutes(w, w.Voice));
        var voided = await Run(w, Env("session.void", id, 2, new SessionVoidPayload("wrong day")));
        Assert.Equal(200, voided.HttpStatus);
        var log = await w.Db.HabitLogs.AsNoTracking().SingleAsync(l => l.HabitId == w.Voice);
        Assert.Equal((10, true), (log.Minutes, log.Completed));
    }

    [Fact]
    public async Task A_voided_session_that_created_the_day_leaves_it_not_done()
    {
        var w = await Setup();
        var id = Guid.NewGuid();
        await Run(w, Env("session.save", id, 0, Save("voice", edited: 20 * 60)));
        await Run(w, Env("session.void", id, 1, new SessionVoidPayload(null)));
        var log = await w.Db.HabitLogs.AsNoTracking().SingleAsync(l => l.HabitId == w.Voice);
        Assert.Equal((0, false), (log.Minutes, log.Completed));
    }

    static GarminSyncService.GarminWorkout Garmin(string id, DateTimeOffset start, int minutes) => new(id, "other", "Songwriting", start, minutes, null, null, null, null);
    static DateOnly UtcDay(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);

    [Fact]
    public async Task Garmin_first_then_session_with_the_shared_ref_counts_the_larger_once()
    {
        var w = await Setup();
        var start = Now.AddHours(-3);
        await GarminSyncService.UpsertWorkoutsAsync(w.Db, [Garmin("g1", start, 30)], TodayDate, UtcDay);
        Assert.Equal(30, await Minutes(w, w.Writing));
        var r = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("writing", edited: 25 * 60, refs: ["garmin:g1"])));
        Assert.Equal("covered_by_workout", r.Receipt!.Credit!.Allocations.Single().Reason);
        Assert.Equal(25, r.Receipt.Credit.CreditedMinutes); // recorded and credited stay visible
        Assert.Equal(30, await Minutes(w, w.Writing));
    }

    [Fact]
    public async Task Session_first_then_Garmin_with_the_shared_ref_counts_the_larger_once()
    {
        var w = await Setup();
        var start = Now.AddHours(-3);
        await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("writing", edited: 25 * 60, refs: ["garmin:g1"])));
        Assert.Equal(25, await Minutes(w, w.Writing));
        await GarminSyncService.UpsertWorkoutsAsync(w.Db, [Garmin("g1", start, 30)], TodayDate, UtcDay);
        Assert.Equal(30, await Minutes(w, w.Writing));
        await GarminSyncService.UpsertWorkoutsAsync(w.Db, [Garmin("g1", start, 30)], TodayDate, UtcDay); // re-sync
        Assert.Equal(30, await Minutes(w, w.Writing));
    }

    [Fact]
    public async Task An_overlapping_workout_without_a_ref_opens_a_review_and_the_owner_decides()
    {
        var w = await Setup();
        var start = Now.AddHours(-3);
        await GarminSyncService.UpsertWorkoutsAsync(w.Db, [Garmin("g2", start, 30)], TodayDate, UtcDay);
        var id = Guid.NewGuid();
        var r = await Run(w, Env("session.save", id, 0, Save("writing", [Timed(start.AddMinutes(5), start.AddMinutes(25))])));
        Assert.NotNull(r.Receipt!.Credit!.ReviewId);
        Assert.Equal("possible_watch_overlap", r.Receipt.Credit.Allocations.Single().Reason);
        Assert.Equal(30, await Minutes(w, w.Writing));

        var different = await Run(w, Env("session.correct", id, 1, new SessionCorrectPayload(null, null, null, null, null, new ReconcileInput("garmin:g2", "different"))));
        Assert.Equal(200, different.HttpStatus);
        Assert.Equal(50, await Minutes(w, w.Writing));
    }

    [Fact]
    public async Task Refused_credit_reports_why_and_writes_nothing()
    {
        var w = await Setup();
        var old = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 600), localDate: "2026-12-01"));
        Assert.Equal(200, old.HttpStatus);
        Assert.Contains("outside_backfill_window", old.Receipt!.Credit!.Reasons);
        Assert.Equal(10, old.Receipt.Credit.CreditedMinutes);
        Assert.Equal(0, old.Receipt.Credit.Allocations.Single().CreditedMinutes);

        (await w.Db.Habits.FindAsync(w.Guitar))!.Archived = true;
        await w.Db.SaveChangesAsync();
        var archived = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("guitar", edited: 600)));
        Assert.Contains(archived.Receipt!.Credit!.Reasons, r => r.StartsWith("habit_"));

        var unknown = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", [new SegmentInput(Guid.NewGuid(), "phone-1", null, null, null, false, Today, "UTC")])));
        Assert.True(unknown.Receipt!.Credit!.RecordedUnknown);
        Assert.Contains("duration_unknown", unknown.Receipt.Credit.Reasons);
        Assert.Equal(0, await w.Db.HabitLogs.CountAsync());
    }

    [Fact]
    public async Task A_split_must_add_up_and_credits_each_instrument()
    {
        var w = await Setup();
        var bad = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 1800) with { Split = [new("voice", 20), new("guitar", 5)] }));
        Assert.Equal(422, bad.HttpStatus);
        Assert.Equal("split", bad.Receipt!.Errors!.Single().Field);
        Assert.Equal(0, await w.Db.PracticeSessionRecords.CountAsync());
        var ok = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 1800) with { Split = [new("voice", 20), new("guitar", 10)] }));
        Assert.Equal(200, ok.HttpStatus);
        Assert.Equal((20, 10), (await Minutes(w, w.Voice), await Minutes(w, w.Guitar)));
    }

    // ---- Envelope, receipts, idempotency ----

    [Fact]
    public async Task A_reused_operation_id_with_a_changed_body_is_a_conflict()
    {
        var w = await Setup();
        var op = Guid.NewGuid();
        var id = Guid.NewGuid();
        await Run(w, Env("session.save", id, 0, Save("voice", edited: 300), op));
        var changed = await Run(w, Env("session.save", id, 0, Save("voice", edited: 600), op));
        Assert.Equal(409, changed.HttpStatus);
        Assert.Equal("operation_reused", changed.Receipt!.Conflict!.Reason);
        Assert.Equal(5, await Minutes(w, w.Voice));
    }

    [Fact]
    public async Task Version_grant_and_validation_errors_are_distinct()
    {
        var w = await Setup();
        var env = Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 300));
        Assert.Equal((426, "unsupported_version"), await Status(Run(w, env with { ProtocolVersion = 1 })));
        Assert.Equal((409, "grant_changed"), await Status(Run(w, env with { GrantVersion = 7 })));
        Assert.Equal((422, "unsupported_command"), await Status(Run(w, env with { Kind = "session.delete" })));

        var rejected = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("drums", edited: 300)));
        Assert.Equal(422, rejected.HttpStatus);
        Assert.Equal("primaryInstrument", rejected.Receipt!.Errors!.Single().Field);
        Assert.Equal(1, await w.Db.PracticeOperations.CountAsync()); // the rejection receipt is durable
        Assert.Equal(0, await w.Db.PracticeSessionRecords.CountAsync());

        static async Task<(int, string?)> Status(Task<CommandResult> t) { var r = await t; return (r.HttpStatus, r.Error?.Error); }
    }

    [Fact]
    public async Task Evidence_with_an_undeclared_field_is_rejected_by_field()
    {
        var w = await Setup();
        var payload = new Dictionary<string, object> { ["taskId"] = "t1", ["counts"] = new Dictionary<string, int> { ["pages"] = 3 }, ["metricVersion"] = "1", ["lyricText"] = "private" };
        var r = await Run(w, Env("evidence.publish", Guid.NewGuid(), 0, payload));
        Assert.Equal(422, r.HttpStatus);
        Assert.Equal("lyricText", r.Receipt!.Errors!.Single().Field);
    }

    // ---- Runs and steps ----

    static StepSnapshot Step(Guid id, int revision = 1, int position = 0) =>
        new(id, revision, position, "rhythm_prosody", 10, "Stop after ten lines", null, null, "prompt.ref." + position, "Write ten lines.");

    // ---- Writing catalogue (versioned contract file) ----

    static StepSnapshot FromCatalogue(WritingCatalogue.Step s, int position) =>
        new(Guid.NewGuid(), 1, position, s.Area, s.Minutes, s.StoppingRule, null, [], s.PromptRef, s.PromptText);

    [Fact]
    public async Task A_catalogue_run_starts_and_a_stale_catalogue_version_must_refresh()
    {
        var w = await Setup();
        var programme = WritingCatalogue.Programmes.Single(p => p.ProgrammeId == "hooks-7");
        Assert.Equal(7, programme.Steps.Count);
        Assert.Equal(12, programme.Steps[0].Minutes); // Five Angles stays twelve minutes
        var steps = programme.Steps.Select((s, i) => FromCatalogue(s, i)).ToList();

        var stale = await Run(w, Env("run.start", Guid.NewGuid(), 0,
            new RunStartPayload(programme.ProgrammeId, "1", "Restart", "programme", Guid.NewGuid(), steps, null, "writing-catalogue.v0")));
        Assert.Equal(409, stale.HttpStatus);
        Assert.Equal("catalogue_refresh_required", stale.Receipt!.Conflict!.Reason);

        var edited = steps.Select((s, i) => i == 2 ? s with { Minutes = 99 } : s).ToList();
        var mismatch = await Run(w, Env("run.start", Guid.NewGuid(), 0,
            new RunStartPayload(programme.ProgrammeId, "1", "Restart", "programme", Guid.NewGuid(), edited, null, WritingCatalogue.Version)));
        Assert.Equal(422, mismatch.HttpStatus);
        Assert.Equal("steps[2]", mismatch.Receipt!.Errors![0].Field);

        var ok = await Run(w, Env("run.start", Guid.NewGuid(), 0,
            new RunStartPayload(programme.ProgrammeId, "1", "Restart", "programme", Guid.NewGuid(), steps, null, WritingCatalogue.Version)));
        Assert.Equal(200, ok.HttpStatus);
        Assert.Equal(7, await w.Db.PracticeStepSnapshots.CountAsync());
    }

    [Fact]
    public async Task Capabilities_report_the_shipped_catalogue_version()
    {
        Assert.Equal("writing-catalogue.v1", WritingCatalogue.Version);
        Assert.All(WritingCatalogue.Programmes.SelectMany(p => p.Steps), s => Assert.Equal("unknown", s.Area));
        await Task.CompletedTask;
    }

    static async Task<(Guid run, Guid step)> StartRun(World w)
    {
        var run = Guid.NewGuid();
        var step = Guid.NewGuid();
        var r = await Run(w, Env("run.start", run, 0, new RunStartPayload("prog", "v1", "Find the hook", "programme", Guid.NewGuid(), [Step(step), Step(Guid.NewGuid(), 1, 1)])));
        Assert.Equal(200, r.HttpStatus);
        return (run, step);
    }

    [Fact]
    public async Task A_step_completed_on_two_devices_counts_once_and_undo_cannot_be_resurrected()
    {
        var w = await Setup();
        var (run, step) = await StartRun(w);
        var session = Guid.NewGuid();
        var phone = Env("step.complete", Guid.NewGuid(), 0, new StepCompletePayload(run, step, 1, 0, "typed", null, new SessionContribution(session, Guid.NewGuid(), 600, false)));
        var first = await Run(w, phone);
        Assert.Equal(200, first.HttpStatus);
        Assert.Equal(10, await Minutes(w, w.Writing));

        var desk = Env("step.complete", Guid.NewGuid(), 0, new StepCompletePayload(run, step, 1, 0, "typed", null, new SessionContribution(session, Guid.NewGuid(), 900, false)), device: "desk-1");
        var second = await Run(w, desk);
        Assert.Equal(V2Protocol.Status.Duplicate, second.Receipt!.Status);
        Assert.Equal(first.Receipt!.Completion!.CompletionId, second.Receipt.Completion!.CompletionId);
        Assert.Equal(10, await Minutes(w, w.Writing));
        Assert.Equal(1, await w.Db.PracticeReviews.CountAsync(r => r.Kind == "duration_proposal"));

        var undo = await Run(w, Env("step.undo", first.Receipt.Completion.CompletionId, 1, new StepUndoPayload(run, step, "mis-tap")));
        Assert.Equal(200, undo.HttpStatus);
        Assert.Equal(0, await Minutes(w, w.Writing));

        var late = await Run(w, Env("step.complete", Guid.NewGuid(), 0, new StepCompletePayload(run, step, 1, 0, "typed", null, null)));
        Assert.Equal("completion_undone", late.Receipt!.Conflict!.Reason);
    }

    [Fact]
    public async Task A_second_primary_programme_needs_an_explicit_replacement()
    {
        var w = await Setup();
        var (run, _) = await StartRun(w);
        var second = new RunStartPayload("prog2", "v1", "Another", "programme", Guid.NewGuid(), [Step(Guid.NewGuid())]);
        var refused = await Run(w, Env("run.start", Guid.NewGuid(), 0, second));
        Assert.Equal("primary_programme_active", refused.Receipt!.Conflict!.Reason);
        var replaced = await Run(w, Env("run.start", Guid.NewGuid(), 0, second with { ReplacesRunId = run, PreviewId = Guid.NewGuid() },
            related: [new("run", run, 1)]));
        Assert.Equal(200, replaced.HttpStatus);
        Assert.Equal("archived", (await w.Db.PracticeRuns.AsNoTracking().SingleAsync(r => r.Id == run)).State);
    }

    [Fact]
    public async Task A_stale_prompt_revision_is_refused_after_a_pivot()
    {
        var w = await Setup();
        var (run, step) = await StartRun(w);
        var pivot = await Run(w, Env("run.pivot", run, 1, new RunPivotPayload(Guid.NewGuid(), [Step(step, 2)], "too hard")));
        Assert.Equal(200, pivot.HttpStatus);
        var stale = await Run(w, Env("step.complete", Guid.NewGuid(), 0, new StepCompletePayload(run, step, 1, 0, "paper", null, null)));
        Assert.Equal("prompt_replaced", stale.Receipt!.Conflict!.Reason);
    }

    // ---- Change feed ----

    [Fact]
    public async Task The_feed_gives_a_snapshot_then_ordered_changes_including_removals()
    {
        var w = await Setup();
        var pref = Guid.NewGuid();
        await Run(w, Env("preference.set", pref, 0, new PreferenceSetPayload("preference", "warmup", "short", true)));
        await Run(w, Env("preference.set", pref, 1, new PreferenceSetPayload("preference", "warmup", "long", true)));
        var first = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "coaching_summaries", null, 100);
        var item = Assert.Single(first.Page!.Items);
        Assert.Equal(("snapshot", 2), (item.Phase, item.Revision));
        Assert.False(first.Page.HasMore);

        await Run(w, Env("preference.forget", pref, 2, new PreferenceForgetPayload(null)));
        var next = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "coaching_summaries", first.Page.NextCursor, 100);
        var removal = Assert.Single(next.Page!.Items);
        Assert.Equal(("change", "remove", 3), (removal.Phase, removal.Op, removal.Revision));

        // A cursor is bound to its scope and grant.
        Assert.Equal(410, (await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "commitments", first.Page.NextCursor, 100)).Status);
        Assert.Equal(410, (await PracticeChangeFeed.ReadAsync(w.Db, w.Owner with { GrantVersion = 3 }, "coaching_summaries", first.Page.NextCursor, 100)).Status);
        Assert.Equal(410, (await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "coaching_summaries", first.Page.NextCursor + "x", 100)).Status);
    }

    [Fact]
    public async Task The_feed_pages_at_the_limit()
    {
        var w = await Setup();
        for (var i = 0; i < 5; i++) await Run(w, Env("preference.set", Guid.NewGuid(), 0, new PreferenceSetPayload("observation", "k" + i, "v", false)));
        var page = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "coaching_summaries", null, 2);
        Assert.Equal(2, page.Page!.Items.Count);
        Assert.True(page.Page.HasMore);
        var seen = page.Page.Items.Count;
        var cursor = page.Page.NextCursor;
        while (true)
        {
            var more = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "coaching_summaries", cursor, 2);
            seen += more.Page!.Items.Count;
            cursor = more.Page.NextCursor;
            if (!more.Page.HasMore) break;
        }
        Assert.Equal(5, seen);
    }

    [Fact]
    public async Task Progress_never_carries_response_text()
    {
        var w = await Setup();
        var (run, step) = await StartRun(w);
        await Run(w, Env("response.save", Guid.NewGuid(), 0, new ResponseSavePayload(run, step, 1, "lines", "typed", "my private lines", null, null)));
        var progress = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "writing_progress", null, 100);
        Assert.DoesNotContain(progress.Page!.Items, i => i.Data?.GetRawText().Contains("my private lines") == true);
        Assert.DoesNotContain(progress.Page.Items, i => i.Data?.GetRawText().Contains("Write ten lines.") == true);
        var responses = await PracticeChangeFeed.ReadAsync(w.Db, w.Owner, "responses", null, 100);
        Assert.Contains(responses.Page!.Items, i => i.Data?.GetRawText().Contains("my private lines") == true);
    }

    // ---- Pairings ----

    [Fact]
    public async Task A_pairing_reads_only_its_scopes_and_revocation_applies_on_the_next_request()
    {
        var w = await Setup();
        var created = await PracticePairings.CreateAsync(w.Db, new PairingCreateRequest("Studio PC", "desk-1", ["session_time"], null, null), Now);
        Assert.StartsWith("pd2.", created.Value!.Secret);
        Assert.DoesNotContain(created.Value.Secret.Split('.')[2], (await w.Db.PracticePairings.SingleAsync()).Verifier);

        var auth = await PracticePairings.AuthenticateAsync(w.Db, created.Value.Secret, Now);
        var access = auth.Value!;
        Assert.Equal(403, (await PracticeChangeFeed.ReadAsync(w.Db, access, "songs", null, 10)).Status);
        Assert.Equal(200, (await PracticeChangeFeed.ReadAsync(w.Db, access, "session_time", null, 10)).Status);
        var coaching = await Run(w, Env("preference.set", Guid.NewGuid(), 0, new PreferenceSetPayload("observation", "k", "v", false), grant: 1, device: "desk-1"), access: access);
        Assert.Equal((403, "scope_not_granted"), (coaching.HttpStatus, coaching.Error!.Error));

        Assert.Equal(401, (await PracticePairings.AuthenticateAsync(w.Db, created.Value.Secret[..^1] + "x", Now)).Status);
        Assert.Equal("pairing_required", (await PracticePairings.AuthenticateAsync(w.Db, "legacy-ingest-key", Now)).Error!.Error);

        var grants = await PracticePairings.UpdateGrantsAsync(w.Db, created.Value.Pairing.PairingId, new PairingGrantsRequest(1, ["session_time", "commitments"], null, null));
        Assert.Equal(2, grants.Value!.GrantVersion);
        var reauthed = (await PracticePairings.AuthenticateAsync(w.Db, created.Value.Secret, Now)).Value!;
        var stale = await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 60), grant: 1, device: "desk-1"), access: reauthed);
        Assert.Equal("grant_changed", stale.Error!.Error);

        await PracticePairings.RevokeAsync(w.Db, created.Value.Pairing.PairingId, Now);
        Assert.Equal("pairing_revoked", (await PracticePairings.AuthenticateAsync(w.Db, created.Value.Secret, Now)).Error!.Error);
    }

    [Theory]
    [InlineData("POST", "/api/practise-hub/v2/commands", true, null, PractiseHubV2Gate.Decision.NeedsDashboardAction)]
    [InlineData("POST", "/api/practise-hub/v2/commands", true, "1", PractiseHubV2Gate.Decision.Allow)]
    [InlineData("GET", "/api/practise-hub/v2/changes", false, null, PractiseHubV2Gate.Decision.Allow)]
    [InlineData("POST", "/api/connections/practise-hub/v2/pairings", false, "1", PractiseHubV2Gate.Decision.NeedsSignIn)]
    [InlineData("GET", "/api/connections/practise-hub/v2/pairings", false, null, PractiseHubV2Gate.Decision.NeedsSignIn)]
    [InlineData("DELETE", "/api/connections/practise-hub/v2/pairings/abc", true, null, PractiseHubV2Gate.Decision.NeedsDashboardAction)]
    [InlineData("GET", "/api/practise-hub/progress", false, null, PractiseHubV2Gate.Decision.NotV2)]
    [InlineData("POST", "/api/practise-hub/v2x", false, null, PractiseHubV2Gate.Decision.NotV2)]
    public void The_v2_gate_decides_by_method_and_exact_path(string method, string path, bool password, string? action, PractiseHubV2Gate.Decision expected) =>
        Assert.Equal(expected, PractiseHubV2Gate.Decide(method, path, password, action));

    [Theory]
    [InlineData("POST", "/api/ingest/practise-hub/v2/exchange", true)]
    [InlineData("GET", "/api/ingest/practise-hub/v2/exchange", false)]
    [InlineData("POST", "/api/ingest/practise-hub/v2/exchange/", false)]
    [InlineData("POST", "/api/ingest/practise-hub/v2/exchangex", false)]
    public void Only_the_exact_exchange_route_skips_the_cookie_gate(string method, string path, bool exempt) =>
        Assert.Equal(exempt, PractiseHubV2Gate.IsExchange(method, path));

    // ---- Songs ----

    [Fact]
    public async Task Song_edits_need_the_current_revision_and_a_conflict_keeps_both_versions()
    {
        var w = await Setup();
        var song = Guid.NewGuid();
        var create = await Run(w, Env("song.save", song, 0, new SongSavePayload(new("Harbour", null, "first verse", null, null), null, null)));
        Assert.Equal((200, 1), (create.HttpStatus, create.Receipt!.Revision));
        Assert.Equal(200, (await Run(w, Env("song.save", song, 1, new SongSavePayload(new(null, "a line", null, null, null), null, null)))).HttpStatus);
        var stale = await Run(w, Env("song.save", song, 1, new SongSavePayload(new(null, null, "other verse", null, null), null, null)));
        Assert.Equal("stale_revision", stale.Receipt!.Conflict!.Reason);
        Assert.Contains("first verse", stale.Receipt.Conflict.Current!.Value.GetRawText());
        Assert.Contains("other verse", stale.Receipt.Conflict.Submitted!.Value.GetRawText());
        var row = await w.Db.SongProjects.AsNoTracking().SingleAsync();
        Assert.Equal(("first verse", "a line", 2), (row.CurrentLyricsText, row.CentralLine, row.Revision));
        Assert.Equal(2, await w.Db.PracticeSongRevisions.CountAsync());

        await Run(w, Env("song.archive", song, 2, new SongArchivePayload(null)));
        var archived = await Run(w, Env("song.save", song, 3, new SongSavePayload(new("x", null, null, null, null), null, null)));
        Assert.Equal("archived", archived.Receipt!.Conflict!.Reason);
    }

    // ---- Coaching ----

    [Fact]
    public async Task Parking_a_scope_blocks_plans_until_an_explicit_resume()
    {
        var w = await Setup();
        var park = Guid.NewGuid();
        await Run(w, Env("focus.park", park, 0, new FocusParkPayload("guitar", "injury", null, null)));
        var again = await Run(w, Env("focus.park", Guid.NewGuid(), 0, new FocusParkPayload("guitar", "injury", null, null)));
        Assert.Equal((V2Protocol.Status.Duplicate, park), (again.Receipt!.Status, again.Receipt.EntityId));
        var plan = new PlanPublishPayload("guitar", "high", "task-1", 1, null, "next up", null, null, 10);
        Assert.Equal("scope_parked", (await Run(w, Env("plan.publish", Guid.NewGuid(), 0, plan))).Receipt!.Conflict!.Reason);
        Assert.Equal(200, (await Run(w, Env("focus.resume", park, 1, new FocusResumePayload("guitar", null)))).HttpStatus);
        Assert.Equal(200, (await Run(w, Env("plan.publish", Guid.NewGuid(), 0, plan))).HttpStatus);
    }

    [Fact]
    public async Task A_commitment_has_one_open_review_per_revision()
    {
        var w = await Setup();
        var id = Guid.NewGuid();
        var agree = new CommitmentAgreePayload(null, "Finish verse two", "A photo of the page", "Open the notebook", Now.AddDays(2), "Europe/Dublin", null, null);
        Assert.Equal(200, (await Run(w, Env("commitment.agree", id, 0, agree))).HttpStatus);
        await Run(w, Env("commitment.revise", id, 1, new CommitmentRevisePayload(null, null, null, Now.AddDays(3), null, null, null)));
        Assert.Equal(1, await w.Db.PracticeReviews.CountAsync(r => r.Kind == "commitment" && r.State == "open"));
        var resolved = await Run(w, Env("commitment.resolve", id, 2, new CommitmentResolvePayload("met", null, null, null)));
        Assert.Equal(200, resolved.HttpStatus);
        Assert.Equal(0, await w.Db.PracticeReviews.CountAsync(r => r.Kind == "commitment" && r.State == "open"));
        Assert.Null((await w.Db.PracticeCommitments.SingleAsync()).Channel); // no channel unless agreed
    }

    // ---- Recorded vs credited week ----

    [Fact]
    public async Task The_week_is_seven_local_dates_and_reports_recorded_and_credited_with_reasons()
    {
        var w = await Setup();
        await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", edited: 610)));
        await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("guitar", edited: 1200), localDate: "2026-12-05"));
        await Run(w, Env("session.save", Guid.NewGuid(), 0, Save("voice", [new SegmentInput(Guid.NewGuid(), "phone-1", null, null, null, false, Today, "UTC")])));
        var week = await PracticeWeek.BuildAsync(w.Db, w.Owner.OwnerId, TodayDate);
        Assert.Equal(7, week.Days.Count);
        Assert.Equal((new DateOnly(2026, 12, 5), TodayDate), (week.From, week.To));
        var today = week.Days[^1];
        Assert.Equal((610, 1, 10), (today.RecordedSeconds, today.UnknownSessions, today.CreditedMinutes));
        Assert.Contains(today.Sessions, s => s.RecordedSeconds is null && s.Reasons.Contains("duration_unknown") && s.CreditedMinutes == 0);
        Assert.Equal(20, week.Days[0].CreditedMinutes);
        Assert.Equal((1810, 30), (week.RecordedSeconds, week.CreditedMinutes));
    }

    // ---- Commitment reminders (§7) ----

    sealed class FakeNotifier(bool accept = true) : ICommitmentNotifier
    {
        public List<PersonalDashboard.Api.Push.PushSender.Note> Sent { get; } = [];
        public Task<bool> SendAsync(AppDbContext db, PersonalDashboard.Api.Push.PushSender.Note note, CancellationToken ct)
        {
            Sent.Add(note);
            return Task.FromResult(accept);
        }
    }

    static async Task<Guid> Agree(World w, string? channel, DateTimeOffset due, string zone = "UTC")
    {
        var id = Guid.NewGuid();
        var r = await Run(w, Env("commitment.agree", id, 0, new CommitmentAgreePayload(null, "Finish verse two", "A photo", "Open the notebook", due, zone, channel, null)));
        Assert.Equal(200, r.HttpStatus);
        return id;
    }

    [Fact]
    public async Task Reminders_do_nothing_until_consent_channel_and_timing_are_chosen()
    {
        var w = await Setup();
        await Agree(w, "push", Now.AddHours(1));
        var fake = new FakeNotifier();
        Assert.Equal(new CommitmentReminderSettings(), await CommitmentReminders.SettingsAsync(w.Db));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(1)));
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(Consented: true, Channel: "push", LeadMinutes: null));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(1)));
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(Consented: false, Channel: "push", LeadMinutes: 0));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(1)));
        Assert.Empty(fake.Sent);
        Assert.Equal(0, await w.Db.PracticeReminderDeliveries.CountAsync());
    }

    [Fact]
    public async Task One_neutral_delivery_per_review_revision_with_stages_recorded_separately()
    {
        var w = await Setup();
        var id = await Agree(w, "push", Now.AddHours(1));
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(true, "push", 15));
        var fake = new FakeNotifier();
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now)); // not yet due
        var at = Now.AddMinutes(46);
        Assert.Equal(1, await CommitmentReminders.RunOnceAsync(w.Db, fake, at));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, at.AddMinutes(1))); // once per revision
        var note = Assert.Single(fake.Sent);
        Assert.Equal((CommitmentReminders.NeutralTitle, CommitmentReminders.NeutralBody), (note.Title, note.Body));
        Assert.DoesNotContain("verse", note.Body + note.Title + note.Tag);
        var d = await w.Db.PracticeReminderDeliveries.SingleAsync();
        var c = await w.Db.PracticeCommitments.SingleAsync();
        Assert.Equal((c.ReviewId, 1, "submitted"), (d.ReviewId, d.CommitmentRevision, d.State));
        Assert.Equal(Now.AddMinutes(45), d.ScheduledFor);

        Assert.True(await CommitmentReminders.AcknowledgeAsync(w.Db, c.ReviewId, at.AddMinutes(2)));
        Assert.Equal("acknowledged", (await w.Db.PracticeReminderDeliveries.SingleAsync()).State);
        await Run(w, Env("commitment.resolve", id, 1, new CommitmentResolvePayload("met", null, null, null)), at.AddMinutes(3));
        d = await w.Db.PracticeReminderDeliveries.AsNoTracking().SingleAsync();
        Assert.Equal("answered", d.State);
        Assert.NotNull(d.SubmittedAt);
        Assert.NotNull(d.AcknowledgedAt);
        Assert.NotNull(d.AnsweredAt);
    }

    [Fact]
    public async Task A_revision_gets_its_own_delivery_and_a_missed_window_is_skipped_not_burst()
    {
        var w = await Setup();
        var id = await Agree(w, "push", Now.AddHours(1));
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(true, "push", 0));
        var fake = new FakeNotifier();
        // The server was down past the window: no catch-up send.
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(3)));
        Assert.Empty(fake.Sent);
        Assert.Equal(("skipped", "window_passed"), await w.Db.PracticeReminderDeliveries.Select(d => ValueTuple.Create(d.State, d.Reason)).SingleAsync());
        await Run(w, Env("commitment.revise", id, 1, new CommitmentRevisePayload(null, null, null, Now.AddHours(5), null, null, null)), Now.AddHours(3));
        Assert.Equal(1, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(5).AddMinutes(1)));
        Assert.Equal(2, await w.Db.PracticeReminderDeliveries.CountAsync());
        Assert.Equal(1, await w.Db.PracticeReviews.CountAsync(r => r.Kind == "commitment" && r.State == "open"));
    }

    [Fact]
    public async Task No_fallback_channel_and_a_failed_send_leaves_the_in_app_review_open()
    {
        var w = await Setup();
        await Agree(w, "in_app", Now.AddHours(1));
        await Agree(w, null, Now.AddHours(1));
        var push = await Agree(w, "push", Now.AddHours(1));
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(true, "push", 0));
        var failing = new FakeNotifier(accept: false);
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, failing, Now.AddHours(1)));
        Assert.Single(failing.Sent); // only the push agreement; in-app and none never fall back to push
        var d = await w.Db.PracticeReminderDeliveries.SingleAsync();
        Assert.Equal(("failed", "not_delivered"), (d.State, d.Reason));
        Assert.Equal(push, d.CommitmentId);
        Assert.Equal(3, await w.Db.PracticeReviews.CountAsync(r => r.Kind == "commitment" && r.State == "open"));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, failing, Now.AddHours(1).AddMinutes(1))); // no retry burst
        Assert.Single(failing.Sent);
    }

    [Fact]
    public async Task Quiet_hours_park_and_completion_are_checked_at_send_time()
    {
        var w = await Setup();
        // 18:00 UTC = 18:00 Dublin in December; quiet 17:30-18:20 local.
        var id = await Agree(w, "push", Now.AddMinutes(5), "Europe/Dublin");
        await CommitmentReminders.SaveSettingsAsync(w.Db, new(true, "push", 5, 17 * 60 + 30, 18 * 60 + 20));
        var fake = new FakeNotifier();
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now));
        Assert.Equal(0, await w.Db.PracticeReminderDeliveries.CountAsync()); // waits, inside the window
        Assert.Equal(1, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddMinutes(21)));

        // Completed before send: nothing goes out.
        var done = await Agree(w, "push", Now.AddHours(2));
        await Run(w, Env("commitment.resolve", done, 1, new CommitmentResolvePayload("met", null, null, null)));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(2)));

        // Parked commitments: recorded as skipped, never sent.
        await Agree(w, "push", Now.AddHours(3));
        await Run(w, Env("focus.park", Guid.NewGuid(), 0, new FocusParkPayload("commitments", "Away this week", null, null)));
        Assert.Equal(0, await CommitmentReminders.RunOnceAsync(w.Db, fake, Now.AddHours(3)));
        Assert.Single(fake.Sent);
        Assert.Contains(await w.Db.PracticeReminderDeliveries.ToListAsync(), d => d.State == "skipped" && d.Reason == "parked");
    }

    [Theory]
    [InlineData("sms", 10, null, null, false)]
    [InlineData("push", 2000, null, null, false)]
    [InlineData("push", 10, 60, null, false)]
    [InlineData("push", 10, 1320, 420, true)]
    [InlineData(null, null, null, null, true)]
    public void Reminder_settings_validation(string? channel, int? lead, int? quietStart, int? quietEnd, bool ok) =>
        Assert.Equal(ok, CommitmentReminders.Validate(new(true, channel, lead, quietStart, quietEnd)) is null);
}

public class PractiseHubV2LegacyTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);

    static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    [Fact]
    public async Task An_older_uploader_gets_refresh_required_for_a_session_v2_owns()
    {
        var db = Database();
        db.Habits.Add(new Habit { Name = "Singing", TracksTime = true });
        await db.SaveChangesAsync();
        var owner = await PracticeOwner.OwnerAccessAsync(db);
        var env = new CommandEnvelope(Guid.NewGuid(), "desk-1", 2, 0, "session.save", Guid.NewGuid(), 0, Now, "2026-12-11", "UTC",
            JsonSerializer.SerializeToElement(new SessionSavePayload("hub", "voice", null, null, 1200, false, ["practisehub:legacy-1"]), JsonSerializerOptions.Web));
        Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, owner, env, Now)).HttpStatus);

        var legacy = new PractiseSessionInput("legacy-1", "voice", "pitch", "voice:pitch", "session", "Pitch", null, null, null, null, null, null, 45,
            new DateOnly(2026, 12, 11), Now);
        var r = await PractiseHubEndpoints.IngestAsync(db, [legacy], new DateOnly(2026, 12, 11), Now);
        Assert.Equal(PractiseHubEndpoints.RefreshRequired, r.Rejected.Single().Reason);
        Assert.Equal(20, (await db.HabitLogs.SingleAsync()).Minutes);
    }

    [Fact]
    public async Task Song_Anvil_edits_check_the_shared_revision()
    {
        var db = Database();
        var (song, _, _) = await SongAnvilEndpoints.CreateAsync(db, new SongCreateInput("Harbour"));
        Assert.Equal(1, song!.Revision);
        Assert.NotNull(song.Uid);
        var ok = await SongAnvilEndpoints.UpdateAsync(db, song.Id, new SongUpdateInput(Notes: "n", Revision: 1));
        Assert.Equal(2, ok.Song!.Revision);
        var stale = await SongAnvilEndpoints.UpdateAsync(db, song.Id, new SongUpdateInput(Notes: "old", Revision: 1));
        Assert.Equal((true, SongAnvilEndpoints.RefreshRequired), (stale.Conflict, stale.Error));

        // Once Practise Hub has edited it, an editor that sends no revision must reload.
        var owner = await PracticeOwner.OwnerAccessAsync(db);
        var env = new CommandEnvelope(Guid.NewGuid(), "desk-1", 2, 0, "song.save", song.Uid!.Value, 2, Now, "2026-12-11", "UTC",
            JsonSerializer.SerializeToElement(new SongSavePayload(new(null, "line", null, null, null), null, null), JsonSerializerOptions.Web));
        Assert.Equal(200, (await PracticeCommands.ExecuteAsync(db, owner, env, Now)).HttpStatus);
        var blind = await SongAnvilEndpoints.UpdateAsync(db, song.Id, new SongUpdateInput(Notes: "blind"));
        Assert.True(blind.Conflict);
        Assert.Equal("n", (await db.SongProjects.AsNoTracking().SingleAsync()).Notes);
        Assert.Equal(3, await db.PracticeSongRevisions.CountAsync());
    }
}

public class MusicPracticeGoalTests
{
    [Fact]
    public async Task A_setup_goal_reports_minutes_but_never_completes_or_paces_and_the_week_is_seven_dates()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
        var voice = new Habit { Name = "Singing", TracksTime = true };
        var guitar = new Habit { Name = "Guitar", TracksTime = true };
        db.Habits.AddRange(voice, guitar);
        await db.SaveChangesAsync();
        var today = new DateOnly(2026, 12, 11);
        db.HabitLogs.AddRange(new HabitLog { HabitId = voice.Id, Date = today, Minutes = 30, Completed = true },
            new HabitLog { HabitId = guitar.Id, Date = today.AddDays(-6), Minutes = 20, Completed = true },
            new HabitLog { HabitId = guitar.Id, Date = today.AddDays(-7), Minutes = 50, Completed = true });
        db.Goals.Add(new Goal { Name = "Music practice hours", SetupPending = true, CountAllTime = true,
            Sources = [new GoalSource { HabitId = voice.Id }, new GoalSource { HabitId = guitar.Id }] });
        await db.SaveChangesAsync();

        var g = (await PersonalDashboard.Api.Goals.GoalPacingService.ComputeAsync(db, today)).Single();
        Assert.Equal(("setup", true), (g.State, g.SetupPending));
        Assert.Null(g.CompletedOn);
        Assert.Null(g.ProjectedDate);
        Assert.Null(g.PaceStatus);
        Assert.Equal(100, g.AccumulatedMinutes);
        Assert.Equal(100, g.WeeklyMinutes); // preserve the existing public API
        Assert.Equal(50, g.SevenDayMinutes); // today and the six dates before it
        Assert.Null((await db.Goals.SingleAsync()).CompletedOn);
    }
}
