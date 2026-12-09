namespace PersonalDashboard.Api.Domain;

/// <summary>
/// Where a piece of data came from. Dummy/manual data and real integration
/// syncs (Spotify, Garmin, etc.) all flow into the same tables — the source
/// is just a tag. This is what lets you start with fake data and swap in real
/// integrations later without touching the rest of the app.
/// </summary>
public enum SourceKind
{
    Manual = 0,
    Spotify = 1,
    Garmin = 2,
    GoogleCalendar = 3,
    MyFitnessPal = 4, // legacy — no usable hobbyist API; food DB now rented from the below
    OpenFoodFacts = 5,
    Usda = 6,
    SpotifyArtist = 7, // manual Spotify-for-Artists KPIs (no public artist API)
    Hevy = 8,          // lifting workouts via Hevy's API (Hevy Pro key)
    AppleHealth = 9,   // workouts pushed from the phone (Health Auto Export or a Shortcut)
    Strava = 10,       // running / cardio workouts synced via Strava OAuth
    StudioRig = 11,    // pitch/guitar telemetry synced from the local Studio Rig
}

public class DataSource
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public SourceKind Kind { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
}

/// <summary>Tiny key/value store for server-side secrets (e.g. Garmin credentials,
/// the password AES-encrypted). One row per key.</summary>
public class AppSecret
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}

/// <summary>
/// One LLM-synthesised weekly review per week. DigestJson is the deterministic
/// fact snapshot our code computed; OutputJson is the model's wins/misses/recs.
/// Regenerating a week updates the same row (WeekStart is unique).
/// </summary>
public class WeeklyReview
{
    public int Id { get; set; }
    public DateOnly WeekStart { get; set; }           // Monday of the reviewed week
    public required string DigestJson { get; set; }    // computed facts sent to the model
    public required string OutputJson { get; set; }    // parsed model result (or "{}" on failure)
    public string? Narrative { get; set; }
    public required string Model { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "Generated";  // Generated | Failed
}

/// <summary>
/// A generic numeric time-series sample (weight, resting HR, steps, calories
/// consumed, sleep minutes, ...). Keeping these in one table means new metric
/// types don't require schema changes.
/// </summary>
public class MetricSample
{
    public long Id { get; set; }
    public int DataSourceId { get; set; }
    public DataSource? DataSource { get; set; }

    /// <summary>Stable key e.g. "weight_kg", "resting_hr", "steps", "calories_in", "sleep_minutes".</summary>
    public required string MetricKey { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public double Value { get; set; }
    public string? Unit { get; set; }
}

public class Workout
{
    public long Id { get; set; }
    public int DataSourceId { get; set; }
    public DataSource? DataSource { get; set; }

    public required string Type { get; set; } // "Run", "Strength", "Cycling", ...
    public DateTimeOffset StartedAt { get; set; }
    public int DurationMinutes { get; set; }
    public double? DistanceMeters { get; set; }
    public int? Calories { get; set; }
    public int? AverageHeartRate { get; set; }

    /// <summary>The source's own id (Hevy workout id, Apple Health workout id), for updates and dedupe.</summary>
    public string? ExternalId { get; set; }
    /// <summary>The workout's name in its app, e.g. "Push day" or "Outdoor Run".</summary>
    public string? Title { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    /// <summary>Sets, for lifting sources that send them (Hevy).</summary>
    public List<WorkoutSet> Sets { get; set; } = new();
}

/// <summary>One set of one exercise in a workout (from Hevy).</summary>
public class WorkoutSet
{
    public long Id { get; set; }
    public long WorkoutId { get; set; }
    public int ExerciseIndex { get; set; }
    public required string Exercise { get; set; }
    public string? ExerciseTemplateId { get; set; }
    public int SetIndex { get; set; }
    /// <summary>normal, warmup, dropset or failure.</summary>
    public string Kind { get; set; } = "normal";
    public double? WeightKg { get; set; }
    public int? Reps { get; set; }
    public double? DistanceMeters { get; set; }
    public int? DurationSeconds { get; set; }
    public double? Rpe { get; set; }
}

public class CalendarEvent
{
    public long Id { get; set; }
    public int DataSourceId { get; set; }
    public DataSource? DataSource { get; set; }

    public string? ExternalId { get; set; } // id from Google Calendar, for dedupe on sync
    public required string Title { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public bool AllDay { get; set; }
    public string? Location { get; set; }
}

public class MusicPlay
{
    public long Id { get; set; }
    public int DataSourceId { get; set; }
    public DataSource? DataSource { get; set; }

    public string? ExternalId { get; set; }
    public required string TrackName { get; set; }
    public required string Artist { get; set; }
    public string? Album { get; set; }
    public DateTimeOffset PlayedAt { get; set; }
    public int DurationMs { get; set; }
}

public class Habit
{
    public int Id { get; set; }
    public required string Name { get; set; }
    /// <summary>Local minutes after midnight to remind if the habit isn't done yet; null = no reminder.</summary>
    public int? ReminderMinutes { get; set; }
    /// <summary>The local day the reminder last went out, so it fires at most once a day.</summary>
    public DateOnly? ReminderLastSentOn { get; set; }
    /// <summary>How often it's expected, e.g. "daily", "weekly".</summary>
    public string Cadence { get; set; } = "daily";
    public int TargetPerPeriod { get; set; } = 1;
    public bool Archived { get; set; }

    /// <summary>
    /// When true this skill accumulates practice minutes per day (logging time
    /// also marks the day done). When false it's a plain binary done/not-done.
    /// </summary>
    public bool TracksTime { get; set; }

    /// <summary>Whether this skill appears in the dashboard quick-actions / quick-log. Default on.</summary>
    public bool ShowInQuickActions { get; set; } = true;

    /// <summary>Display colour as #rrggbb; null means the app picks one from the habit's id.</summary>
    public string? ColorHex { get; set; }

    /// <summary>Optional Placement-A pillar key: singing | guitar | writing | athleticism.</summary>
    public string? PillarKey { get; set; }

    public List<HabitLog> Logs { get; set; } = new();
}

/// <summary>The evening check-in for one day: a mood from 1 (rough) to 5 (great) and one line.</summary>
public class DayNote
{
    public DateOnly Date { get; set; }
    public int? Mood { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A stretch of time with a few habits in focus (e.g. guitar and singing for three
/// months). Habits outside it are still tracked but not expected. Seasons never
/// overlap; past ones are kept so history is judged by what was in focus then.
/// No season covering a day means every habit was in focus that day.
/// </summary>
public class Season
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public DateOnly StartsOn { get; set; }
    /// <summary>Last day of the season (inclusive); null = until changed.</summary>
    public DateOnly? EndsOn { get; set; }
    public List<int> HabitIds { get; set; } = new();
}

/// <summary>
/// Something to work toward on a skill, with no deadline: "learn the solo",
/// "finish writing the song". Optional steps break it down; reaching it is a date.
/// </summary>
public class SkillGoal
{
    public int Id { get; set; }
    public int HabitId { get; set; }
    public Habit? Habit { get; set; }
    public required string Title { get; set; }
    public string? Note { get; set; }
    public DateOnly CreatedOn { get; set; }
    /// <summary>The day it was reached; null while still working toward it.</summary>
    public DateOnly? DoneOn { get; set; }

    /// <summary>Unified progression tier: trial | ordeal | boss.</summary>
    public string Tier { get; set; } = "trial";

    /// <summary>Optional spoke key within the habit's pillar (e.g. calisthenics, lead_phrasing).</summary>
    public string? SpokeKey { get; set; }

    /// <summary>Cumulative practice minutes invested directly toward this boss/trial.</summary>
    public int InvestedMinutes { get; set; }

    public List<SkillGoalStep> Steps { get; set; } = new();
}

public class SkillGoalStep
{
    public int Id { get; set; }
    public int SkillGoalId { get; set; }
    public required string Title { get; set; }
    public int Position { get; set; }
    public DateOnly? DoneOn { get; set; }
}

public class HabitLog
{
    public long Id { get; set; }
    public int HabitId { get; set; }
    public Habit? Habit { get; set; }
    public DateOnly Date { get; set; }
    public bool Completed { get; set; }

    /// <summary>Accumulated practice minutes for this habit on this day (0 for binary skills).</summary>
    public int Minutes { get; set; }
}

/// <summary>
/// A timer that's running right now for a habit. Stored server-side (one per habit)
/// so a timer started on one device can be seen and stopped from another.
/// </summary>
/// <summary>
/// A client write that has already been applied, keyed by the client's request
/// id. Offline taps can be replayed (a lost response, a retry after reconnect);
/// recording the id in the same transaction as the write makes a replay a no-op.
/// </summary>
/// <summary>A browser/phone that accepted push notifications (Web Push).</summary>
public class PushSubscription
{
    public int Id { get; set; }
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    /// <summary>The device's UTC offset (getTimezoneOffset minutes) when last seen; the fallback for local time.</summary>
    public int TzOffsetMinutes { get; set; }
    /// <summary>The device's IANA time zone (e.g. "Europe/Dublin"), so reminders follow daylight-saving changes while the app is closed.</summary>
    public string? TimeZoneId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public class AppliedRequest
{
    public Guid Id { get; set; }
    public DateTimeOffset AppliedAt { get; set; }
}

public class HabitTimer
{
    public int Id { get; set; }
    public int HabitId { get; set; }
    public Habit? Habit { get; set; }
    /// <summary>UTC instant the timer started; elapsed is computed against server time.</summary>
    public DateTimeOffset StartedAt { get; set; }
}

/// <summary>
/// An hour target fed by one or more skills (<see cref="Habit"/>). Single-skill
/// and composite goals share this one structure — a goal is just a target plus a
/// list of feeding skills. Progress = total minutes across all feeders ÷ target.
/// New rollups are new rows, not new code.
/// </summary>
public class Goal
{
    public int Id { get; set; }
    public required string Name { get; set; }
    /// <summary>Target stored in minutes; displayed as hours.</summary>
    public int TargetMinutes { get; set; }
    public string? ColorHex { get; set; }
    /// <summary>The goal's timeline start (drives ahead/behind pace); defaults to creation.</summary>
    public DateOnly? StartDate { get; set; }
    /// <summary>True = count all-time feeder minutes (total); false = only minutes on/after StartDate (additional).</summary>
    public bool CountAllTime { get; set; }
    /// <summary>Optional deadline. When set, the goal shows ahead/behind pace vs a linear plan.</summary>
    public DateOnly? TargetDate { get; set; }
    /// <summary>Stamped the first time accumulated minutes reach the target. Drives the "complete" state.</summary>
    public DateOnly? CompletedOn { get; set; }
    /// <summary>Retired: hidden from the active grid, kept in the Completed section.</summary>
    public bool Archived { get; set; }

    public List<GoalSource> Sources { get; set; } = new();
}

/// <summary>Join row: which skill feeds which goal (many-to-many).</summary>
public class GoalSource
{
    public int Id { get; set; }
    public int GoalId { get; set; }
    public Goal? Goal { get; set; }
    public int HabitId { get; set; }
    public Habit? Habit { get; set; }
}

/// <summary>
/// An anomaly / pattern alert surfaced to the user. Kind/Severity/SubjectType/Status
/// are free strings (extensible — a new detector adds new Kinds without a migration).
/// DedupeKey makes regeneration idempotent (unique index → upsert, not duplicate).
/// </summary>
public class Alert
{
    public long Id { get; set; }
    public required string Kind { get; set; }        // MetricSpike, MetricDrop, SleepDebt, StreakBreak, Inactivity, GoalOffPace, DeclineTrend
    public required string Severity { get; set; }     // Info | Watch | Urgent
    public required string SubjectType { get; set; }  // Metric | Goal | Habit
    public required string SubjectKey { get; set; }   // metric key / goal id / habit id
    public required string Title { get; set; }
    public required string Detail { get; set; }
    public double? Value { get; set; }
    public double? ExpectedLow { get; set; }
    public double? ExpectedHigh { get; set; }
    public DateOnly ForDate { get; set; }
    public DateTimeOffset DetectedAt { get; set; }
    public required string DedupeKey { get; set; }    // e.g. "MetricSpike:resting_hr:2026-06-08"
    public string Status { get; set; } = "New";       // New | Seen | Dismissed
    public DateTimeOffset? DismissedAt { get; set; }
}

public enum MealType { Breakfast = 0, Lunch = 1, Dinner = 2, Snack = 3, Other = 4 }

/// <summary>Macro snapshot shared by FoodEntry, SavedFood and QuickMealItem (lets one helper build a FoodEntry from any of them).</summary>
public interface IFoodMacros
{
    string Name { get; }
    string? Brand { get; }
    string? ExternalRef { get; }
    string? ServingDescription { get; }
    double Calories { get; }
    double ProteinG { get; }
    double CarbsG { get; }
    double FatG { get; }
    double FiberG { get; }
    double SugarG { get; }
    double SatFatG { get; }
    double SodiumMg { get; }
    double PotassiumMg { get; }
    double CalciumMg { get; }
    double IronMg { get; }
}

/// <summary>
/// A remembered food: powers recents (LastUsedAt), frequents (UseCount) and
/// favorites (Favorite star). Auto-upserted whenever a FoodEntry is logged, keyed
/// on (Name, Brand, ExternalRef) so repeats increment rather than duplicate. The
/// macro snapshot is for DefaultQuantity servings; logging scales from it.
/// </summary>
public class SavedFood : IFoodMacros
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string? Brand { get; set; }
    public int? DataSourceId { get; set; }
    public string? ExternalRef { get; set; }

    public string? ServingDescription { get; set; }
    public double DefaultQuantity { get; set; } = 1;
    public double? Grams { get; set; }

    public double Calories { get; set; }
    public double ProteinG { get; set; }
    public double CarbsG { get; set; }
    public double FatG { get; set; }
    public double FiberG { get; set; }
    public double SugarG { get; set; }
    public double SatFatG { get; set; }
    public double SodiumMg { get; set; }
    public double PotassiumMg { get; set; }
    public double CalciumMg { get; set; }
    public double IronMg { get; set; }

    public bool Favorite { get; set; }
    public int UseCount { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>A reusable meal = a named bundle of food snapshots that expand into FoodEntry rows when logged.</summary>
public class QuickMeal
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public MealType? DefaultMeal { get; set; }
    public int UseCount { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public List<QuickMealItem> Items { get; set; } = new();
}

/// <summary>A frozen food snapshot inside a QuickMeal (not an FK to SavedFood, so editing a food later doesn't shift saved meals).</summary>
public class QuickMealItem : IFoodMacros
{
    public int Id { get; set; }
    public int QuickMealId { get; set; }
    public QuickMeal? QuickMeal { get; set; }

    public required string Name { get; set; }
    public string? Brand { get; set; }
    public int? DataSourceId { get; set; }
    public string? ExternalRef { get; set; }
    public string? ServingDescription { get; set; }
    public double Quantity { get; set; } = 1;
    public double? Grams { get; set; }

    public double Calories { get; set; }
    public double ProteinG { get; set; }
    public double CarbsG { get; set; }
    public double FatG { get; set; }
    public double FiberG { get; set; }
    public double SugarG { get; set; }
    public double SatFatG { get; set; }
    public double SodiumMg { get; set; }
    public double PotassiumMg { get; set; }
    public double CalciumMg { get; set; }
    public double IronMg { get; set; }
}

/// <summary>
/// One logged food item on a given day. The day's rows are the source of truth;
/// their daily macro totals are materialized into <see cref="MetricSample"/> rows
/// (calories_in / protein_g / carbs_g / fat_g) so existing charts read them
/// generically. Macros are stored "as eaten" (already × quantity/serving) so the
/// daily sum is a plain aggregate. The food database is just another DataSource
/// (Manual / OpenFoodFacts / Usda), exactly like Garmin or Spotify.
/// </summary>
public class FoodEntry : IFoodMacros
{
    public long Id { get; set; }
    public int DataSourceId { get; set; }
    public DataSource? DataSource { get; set; }

    public DateOnly Date { get; set; }
    public DateTimeOffset LoggedAt { get; set; }

    public required string Name { get; set; }
    public string? Brand { get; set; }
    /// <summary>Open Food Facts barcode or USDA fdcId — for future barcode lookup / dedupe.</summary>
    public string? ExternalRef { get; set; }

    public string? ServingDescription { get; set; } // "1 cup", "100 g"
    public double Quantity { get; set; } = 1;
    public double? Grams { get; set; }

    public MealType Meal { get; set; } = MealType.Other;

    // As-eaten macros (already multiplied by quantity/serving).
    public double Calories { get; set; }
    public double ProteinG { get; set; }
    public double CarbsG { get; set; }
    public double FatG { get; set; }

    // As-eaten detailed nutrients (0 when unknown). g for fibre/sugar/sat-fat; mg for minerals.
    public double FiberG { get; set; }
    public double SugarG { get; set; }
    public double SatFatG { get; set; }
    public double SodiumMg { get; set; }
    public double PotassiumMg { get; set; }
    public double CalciumMg { get; set; }
    public double IronMg { get; set; }
}

/// <summary>
/// A lightweight to-do for a single day. Unlike <see cref="TodoItem"/> (long-term
/// "tasks"), these belong to a specific day. Older entries remain available for
/// explicit carry-forward, promotion to Tasks, or removal.
/// </summary>
public class DailyTodo
{
    public long Id { get; set; }
    public DateOnly Date { get; set; }
    public required string Title { get; set; }
    public bool Done { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Manual drag-to-reorder position within a day (ascending). Ties break on CreatedAt.</summary>
    public int SortOrder { get; set; }

    /// <summary>Task scope: personal | work. Excluded from Habits/Focus/XP; filters Today and /tasks.</summary>
    public string Scope { get; set; } = "personal";
}

public enum ChallengeMode { Daily, Quantity }

/// <summary>
/// A finite, target-bound tracker — distinct from open-ended skills and from
/// hour-goals (which accumulate minutes). Two modes: Daily ("10 pulls every day
/// for 100 days" — a check per day with a chain/streak) and Quantity ("write 100
/// songs" — increment toward a count). Progress is computed from the date-stamped
/// <see cref="ChallengeEntry"/> rows, so back-filling a forgotten day repairs the
/// chain automatically with no special undo logic.
/// </summary>
public class Challenge
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public ChallengeMode Mode { get; set; }
    /// <summary>Daily: number of days; Quantity: target count.</summary>
    public int Target { get; set; }
    public string? Unit { get; set; }       // e.g. "songs", "pulls"
    /// <summary>Daily only. Strict = N consecutive days (a miss breaks the chain);
    /// forgiving = N total days (a miss only resets the visible streak).</summary>
    public bool Strict { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? TargetDate { get; set; }
    public bool Completed { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public bool Archived { get; set; }
    public string? ColorHex { get; set; }

    /// <summary>Daily only: "do" = tick the days you did it; "avoid" = every day counts as clean
    /// unless a slip is logged (always a strict chain).</summary>
    public string Kind { get; set; } = "do";

    public List<ChallengeEntry> Entries { get; set; } = new();
}

public class ChallengeEntry
{
    public int Id { get; set; }
    public int ChallengeId { get; set; }
    public Challenge? Challenge { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>Daily: 1; Quantity: usually 1, custom allowed.</summary>
    public double Amount { get; set; } = 1;
    /// <summary>Quantity: e.g. a song title; Daily: optional note (for an avoid slip, what set it off).</summary>
    public string? Label { get; set; }
    /// <summary>Avoid challenges: true = a slip on this day; false = the day confirmed clean.</summary>
    public bool IsSlip { get; set; }
}

public enum ScheduleCategory { Routine, Work, Training, Music, Meal, Personal, Sleep, Other }

/// <summary>
/// A recurring weekly time block from the user's planned timetable (read-only
/// template). Real CalendarEvents take precedence over these when they overlap —
/// that precedence is computed at query time, not stored here.
/// </summary>
public class ScheduleBlock
{
    public int Id { get; set; }
    public DayOfWeek Day { get; set; }
    public int StartMinutes { get; set; }      // minutes from midnight
    public int? DurationMinutes { get; set; }  // null = open-ended (e.g. Sleep)
    public required string Activity { get; set; }
    public string? Notes { get; set; }
    /// <summary>Longer "what I should be doing" guidance shown when a block is opened.</summary>
    public string? Details { get; set; }
    public ScheduleCategory Category { get; set; }
    public bool Protected { get; set; }        // anchors: deep work, partner time
}

/// <summary>A one-off override of a block's description for a single week (Monday-anchored).
/// Leaves the recurring schedule untouched; the next week falls back to the default.</summary>
public class ScheduleOverride
{
    public long Id { get; set; }
    public int ScheduleBlockId { get; set; }
    public ScheduleBlock? ScheduleBlock { get; set; }
    public DateOnly WeekStart { get; set; }   // Monday of the week this applies to
    public string? Details { get; set; }
}

public class TodoItem
{
    public long Id { get; set; }
    public required string Title { get; set; }
    public string? Notes { get; set; }
    public int Priority { get; set; } = 2; // 1 = high, 2 = medium, 3 = low
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateOnly? PlannedFor { get; set; }
    public bool IsPriority { get; set; }
    /// <summary>Manual drag-to-reorder position among open tasks (ascending). Ties break on Priority then DueAt.</summary>
    public int SortOrder { get; set; }

    /// <summary>Task scope: personal | work. Excluded from Habits/Focus/XP; filters Today and /tasks.</summary>
    public string Scope { get; set; } = "personal";
}

/// <summary>Personal targets shared by summaries, logging and reviews.</summary>
public class DashboardSettings
{
    public int Id { get; set; } = 1;
    public int CaloriesTarget { get; set; } = 2200;
    public int ProteinGTarget { get; set; } = 150;
    public int CarbsGTarget { get; set; } = 250;
    public int FatGTarget { get; set; } = 70;
    public int StepsTarget { get; set; } = 8000;
    public int SleepMinutesTarget { get; set; } = 480;
    public int SleepScoreTarget { get; set; } = 70;
    public int RestingHrBaseline { get; set; } = 55;
    public int RestingCaloriesEstimate { get; set; } = 1700;
    public int ArtistMonthlyListenersTarget { get; set; } = 1000;
    public int ArtistFollowersTarget { get; set; }
    public int ArtistTotalStreamsTarget { get; set; }

    /// <summary>Fallback bodyweight in kg for strength relative ratios when no weight_kg sample is logged.</summary>
    public double FallbackBodyweightKg { get; set; } = 75.0;

    /// <summary>Optional resting HR anchor (bpm) and goal target (bpm) for long-term improvement tracking.</summary>
    public double? BaselineRestingHr { get; set; }
    public double? TargetRestingHr { get; set; }

    /// <summary>Optional HRV anchor (ms) and goal target (ms) for autonomic recovery tracking.</summary>
    public double? BaselineHrvMs { get; set; }
    public double? TargetHrvMs { get; set; }

    /// <summary>Whether /schedule opens the hourly timetable by default (false = Weekly Session Deck until Feb).</summary>
    public bool ShowHourlyTimetable { get; set; }

    /// <summary>Comma-separated pillar/habit keys emphasized in QuickLog &amp; Today (empty = show all).</summary>
    public string? ActiveSeasonFocus { get; set; }
}

/// <summary>Spoke-level practice log attributed to a pillar spoke and optional boss/trial goal.</summary>
public class SpokePracticeLog
{
    public long Id { get; set; }
    public required string PillarKey { get; set; }
    public required string SpokeKey { get; set; }
    public int? HabitId { get; set; }
    public Habit? Habit { get; set; }
    public int? SkillGoalId { get; set; }
    public SkillGoal? SkillGoal { get; set; }
    public DateOnly Date { get; set; }
    public int Minutes { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset LoggedAt { get; set; }
}

/// <summary>Single calendar-day pass against a binary skill ladder tier (2 separate days lock the tier).</summary>
public class SkillLadderPass
{
    public long Id { get; set; }
    public required string PillarKey { get; set; }
    public required string SpokeKey { get; set; }
    /// <summary>Unique catalog identifier, e.g. "calisthenics:muscle_up_t2".</summary>
    public required string TierCode { get; set; }
    public DateOnly PassedOn { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>Deterministic skill telemetry ingested from Studio Rig or practice analyzers.</summary>
public class SkillTelemetryRecord
{
    public long Id { get; set; }
    public SourceKind Source { get; set; } = SourceKind.StudioRig;
    public string? ExternalId { get; set; }
    public required string PillarKey { get; set; }
    public required string SpokeKey { get; set; }
    /// <summary>Normalized score on the 0.0-8.5 Objective Base scale.</summary>
    public double Score { get; set; }
    public string? ExerciseName { get; set; }
    public int? DurationMinutes { get; set; }
    public string? MetricsJson { get; set; }
    public DateOnly RecordedOn { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>Songwriting project in the 30-Song Vault, strict 2-Slot Active Anvil, or 6-Song Campaign.</summary>
public class SongProject
{
    public int Id { get; set; }
    public required string Title { get; set; }
    /// <summary>Lifecycle stage: vault | anvil | campaign | shipped | archived.</summary>
    public string Stage { get; set; } = "vault";
    public bool InAnvil { get; set; }
    public bool InCampaign { get; set; }
    public bool BandLocked { get; set; }
    /// <summary>First draft captured when entering the Vault/Anvil — preserved to measure revision edit-ratio.</summary>
    public string InitialDraftText { get; set; } = "";
    public string CurrentLyricsText { get; set; } = "";
    public string? CentralLine { get; set; }
    public string? Notes { get; set; }
    public double? DeterministicScore { get; set; }
    public double? CriticScore { get; set; }
    public string? CriticFeedback { get; set; }
    public string? MetricsJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ShippedAt { get; set; }
}

/// <summary>Template card in the Monday-resetting Weekly Session Deck.</summary>
public class WeeklyDeckTemplateItem
{
    public int Id { get; set; }
    public required string Title { get; set; }
    public string? PillarKey { get; set; }
    public int? HabitId { get; set; }
    public Habit? Habit { get; set; }
    /// <summary>Auto-claim rule: hevy_push | hevy_pull | hevy_legs | run | habit_log | manual.</summary>
    public string AutoMatchKind { get; set; } = "manual";
    public int TargetCount { get; set; } = 1;
    public int TargetMinutes { get; set; } = 30;
    public int TravelTargetCount { get; set; } = 1;
    public int DeloadTargetCount { get; set; } = 1;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Per-week state for the Weekly Session Deck (Normal | Travel | Deload mode and manual claims).</summary>
public class WeeklyDeckWeek
{
    public int Id { get; set; }
    public DateOnly WeekStart { get; set; }
    /// <summary>Week mode: normal | travel | deload.</summary>
    public string Mode { get; set; } = "normal";
    /// <summary>JSON map of templateId (string) to manual completion count for that week.</summary>
    public string ManualClaimsJson { get; set; } = "{}";
    public string? Notes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Deterministic/custom classification mapping for Hevy exercise names into Strength/PPL buckets.</summary>
public class ExerciseClassification
{
    public int Id { get; set; }
    public required string NormalizedName { get; set; }
    public string MovementBucket { get; set; } = "isolation";
    public string PplGroup { get; set; } = "other";
    public bool IsCompound { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A stable, user-defined assessment rubric for a tracked skill.</summary>
public class SkillBenchmark
{
    public int Id { get; set; }
    public int HabitId { get; set; }
    public Habit? Habit { get; set; }
    public required string Name { get; set; }
    public required string Rubric { get; set; }
    public bool Archived { get; set; }
    public List<SkillAssessment> Assessments { get; set; } = new();
}

public class SkillAssessment
{
    public long Id { get; set; }
    public int SkillBenchmarkId { get; set; }
    public SkillBenchmark? SkillBenchmark { get; set; }
    public DateOnly AssessedOn { get; set; }
    public double Score { get; set; }
    public string? EvidenceUrl { get; set; }
    public string? Notes { get; set; }
}

/// <summary>
/// A yearly "milestone bingo" board — achieve-once goals (vs the hour-goals which
/// track accumulation). One board per year; past years remain as a record.
/// Squares are manual free text the user fills in and X's off; they're not linked
/// to hour-goals (a possible future option).
/// </summary>
public class BingoBoard
{
    public int Id { get; set; }
    public int Year { get; set; }
    public string? Title { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<BingoSquare> Squares { get; set; } = new();
}

public class BingoSquare
{
    public int Id { get; set; }
    public int BoardId { get; set; }
    public BingoBoard? Board { get; set; }
    public int Position { get; set; }              // 0–24 (row = pos/5, col = pos%5)
    public string Label { get; set; } = "";        // empty = blank square (can't be completed)
    public string? Note { get; set; }
    public bool Completed { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
