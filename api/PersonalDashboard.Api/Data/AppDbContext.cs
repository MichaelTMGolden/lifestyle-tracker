using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<DataSource> DataSources => Set<DataSource>();
    public DbSet<MetricSample> MetricSamples => Set<MetricSample>();
    public DbSet<Workout> Workouts => Set<Workout>();
    public DbSet<WorkoutSet> WorkoutSets => Set<WorkoutSet>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<MusicPlay> MusicPlays => Set<MusicPlay>();
    public DbSet<Habit> Habits => Set<Habit>();
    public DbSet<HabitLog> HabitLogs => Set<HabitLog>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<DayNote> DayNotes => Set<DayNote>();
    public DbSet<SkillGoal> SkillGoals => Set<SkillGoal>();
    public DbSet<SkillGoalStep> SkillGoalSteps => Set<SkillGoalStep>();
    public DbSet<HabitTimer> HabitTimers => Set<HabitTimer>();
    public DbSet<AppliedRequest> AppliedRequests => Set<AppliedRequest>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<AppSecret> AppSecrets => Set<AppSecret>();
    public DbSet<WeeklyReview> WeeklyReviews => Set<WeeklyReview>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<GoalSource> GoalSources => Set<GoalSource>();
    public DbSet<TodoItem> TodoItems => Set<TodoItem>();
    public DbSet<ScheduleBlock> ScheduleBlocks => Set<ScheduleBlock>();
    public DbSet<ScheduleOverride> ScheduleOverrides => Set<ScheduleOverride>();
    public DbSet<DailyTodo> DailyTodos => Set<DailyTodo>();
    public DbSet<FoodEntry> FoodEntries => Set<FoodEntry>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<BingoBoard> BingoBoards => Set<BingoBoard>();
    public DbSet<BingoSquare> BingoSquares => Set<BingoSquare>();
    public DbSet<SavedFood> SavedFoods => Set<SavedFood>();
    public DbSet<QuickMeal> QuickMeals => Set<QuickMeal>();
    public DbSet<QuickMealItem> QuickMealItems => Set<QuickMealItem>();
    public DbSet<Challenge> Challenges => Set<Challenge>();
    public DbSet<ChallengeEntry> ChallengeEntries => Set<ChallengeEntry>();
    public DbSet<DashboardSettings> DashboardSettings => Set<DashboardSettings>();
    public DbSet<SkillBenchmark> SkillBenchmarks => Set<SkillBenchmark>();
    public DbSet<SkillAssessment> SkillAssessments => Set<SkillAssessment>();
    public DbSet<SpokePracticeLog> SpokePracticeLogs => Set<SpokePracticeLog>();
    public DbSet<SkillLadderPass> SkillLadderPasses => Set<SkillLadderPass>();
    public DbSet<SkillTelemetryRecord> SkillTelemetryRecords => Set<SkillTelemetryRecord>();
    public DbSet<SongProject> SongProjects => Set<SongProject>();
    public DbSet<WeeklyDeckTemplateItem> WeeklyDeckTemplateItems => Set<WeeklyDeckTemplateItem>();
    public DbSet<WeeklyDeckWeek> WeeklyDeckWeeks => Set<WeeklyDeckWeek>();
    public DbSet<ExerciseClassification> ExerciseClassifications => Set<ExerciseClassification>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<DataSource>().HasIndex(x => new { x.Kind, x.Name }).IsUnique();
        // Client-chosen ids (see AppliedRequest); never generated here.
        b.Entity<AppliedRequest>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<PushSubscription>().HasIndex(x => x.Endpoint).IsUnique();
        b.Entity<PushSubscription>().Property(x => x.Endpoint).HasMaxLength(2048);

        // Query index (filter by key + time) plus a uniqueness guard so future
        // incremental syncs can upsert instead of double-counting.
        b.Entity<MetricSample>().HasIndex(x => new { x.MetricKey, x.RecordedAt });
        b.Entity<MetricSample>().HasIndex(x => new { x.DataSourceId, x.MetricKey, x.RecordedAt }).IsUnique();
        b.Entity<Workout>().HasIndex(x => x.StartedAt);
        b.Entity<CalendarEvent>().HasIndex(x => x.StartsAt);
        b.Entity<CalendarEvent>().HasIndex(x => x.ExternalId);
        b.Entity<MusicPlay>().HasIndex(x => x.PlayedAt);

        // One log per habit per day — this is what makes minutes-per-day work.
        b.Entity<HabitLog>().HasIndex(x => new { x.HabitId, x.Date }).IsUnique();

        b.Entity<AppSecret>().HasKey(x => x.Key);
        b.Entity<WeeklyReview>().HasIndex(x => x.WeekStart).IsUnique();
        // New column backfills to true for existing habits (so they stay in quick actions).
        b.Entity<Habit>().Property(h => h.ShowInQuickActions).HasDefaultValue(true);
        b.Entity<Habit>().Property(h => h.ColorHex).HasMaxLength(7);
        b.Entity<Season>().Property(x => x.Name).HasMaxLength(80);
        b.Entity<Workout>().Property(x => x.ExternalId).HasMaxLength(100);
        b.Entity<Workout>().Property(x => x.Title).HasMaxLength(200);
        b.Entity<Workout>().HasIndex(x => new { x.DataSourceId, x.ExternalId }).IsUnique().HasFilter("\"ExternalId\" IS NOT NULL");
        b.Entity<WorkoutSet>().Property(x => x.Exercise).HasMaxLength(200);
        b.Entity<WorkoutSet>().Property(x => x.ExerciseTemplateId).HasMaxLength(64);
        b.Entity<WorkoutSet>().Property(x => x.Kind).HasMaxLength(16);
        b.Entity<WorkoutSet>().HasOne<Workout>().WithMany(w => w.Sets).HasForeignKey(x => x.WorkoutId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Season>().HasIndex(x => x.StartsOn);
        b.Entity<DayNote>().HasKey(x => x.Date);
        b.Entity<DayNote>().Property(x => x.Note).HasMaxLength(500);
        // A habit's goals go with it, as its logs do.
        b.Entity<SkillGoal>().Property(x => x.Title).HasMaxLength(120);
        b.Entity<SkillGoal>().Property(x => x.Note).HasMaxLength(500);
        b.Entity<SkillGoal>().HasIndex(x => x.HabitId);
        b.Entity<SkillGoal>().HasOne(x => x.Habit).WithMany().HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SkillGoalStep>().Property(x => x.Title).HasMaxLength(120);
        b.Entity<SkillGoalStep>().HasOne<SkillGoal>().WithMany(g => g.Steps).HasForeignKey(x => x.SkillGoalId).OnDelete(DeleteBehavior.Cascade);

        // At most one running timer per habit; deleting the habit clears it.
        b.Entity<HabitTimer>().HasIndex(x => x.HabitId).IsUnique();
        b.Entity<HabitTimer>()
            .HasOne(x => x.Habit).WithMany()
            .HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);

        // A skill feeds a goal at most once; deleting a goal removes its joins.
        b.Entity<GoalSource>().HasIndex(x => new { x.GoalId, x.HabitId }).IsUnique();
        b.Entity<GoalSource>()
            .HasOne(x => x.Goal).WithMany(g => g.Sources)
            .HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<GoalSource>()
            .HasOne(x => x.Habit).WithMany()
            .HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<TodoItem>().HasIndex(x => x.DueAt);
        b.Entity<TodoItem>().HasIndex(x => new { x.PlannedFor, x.IsPriority });
        b.Entity<DashboardSettings>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<SkillBenchmark>().HasOne(x => x.Habit).WithMany()
            .HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SkillAssessment>().HasOne(x => x.SkillBenchmark).WithMany(x => x.Assessments)
            .HasForeignKey(x => x.SkillBenchmarkId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SkillAssessment>().HasIndex(x => new { x.SkillBenchmarkId, x.AssessedOn }).IsUnique();

        b.Entity<ScheduleBlock>().HasIndex(x => new { x.Day, x.StartMinutes });
        // One override per block per week; cascade so re-importing the schedule clears them.
        b.Entity<ScheduleOverride>().HasIndex(x => new { x.ScheduleBlockId, x.WeekStart }).IsUnique();
        b.Entity<ScheduleOverride>()
            .HasOne(x => x.ScheduleBlock).WithMany()
            .HasForeignKey(x => x.ScheduleBlockId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<DailyTodo>().HasIndex(x => x.Date);

        b.Entity<FoodEntry>().HasIndex(x => x.Date);
        b.Entity<FoodEntry>()
            .HasOne(x => x.DataSource).WithMany()
            .HasForeignKey(x => x.DataSourceId).OnDelete(DeleteBehavior.Restrict);

        // Regeneration upserts by DedupeKey instead of duplicating.
        b.Entity<Alert>().HasIndex(x => x.DedupeKey).IsUnique();
        b.Entity<Alert>().HasIndex(x => x.Status);

        // Remembered foods dedupe on (Name, Brand, ExternalRef) — repeats increment instead of duplicating.
        b.Entity<SavedFood>().HasIndex(x => new { x.Name, x.Brand, x.ExternalRef }).IsUnique();
        b.Entity<QuickMealItem>()
            .HasOne(x => x.QuickMeal).WithMany(m => m.Items)
            .HasForeignKey(x => x.QuickMealId).OnDelete(DeleteBehavior.Cascade);

        // One bingo board per year; one square per position; squares cascade with the board.
        b.Entity<BingoBoard>().HasIndex(x => x.Year).IsUnique();
        b.Entity<BingoSquare>().HasIndex(x => new { x.BoardId, x.Position }).IsUnique();
        b.Entity<BingoSquare>()
            .HasOne(x => x.Board).WithMany(bd => bd.Squares)
            .HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);

        // Challenges: entries cascade with the challenge. Index by (ChallengeId, Date)
        // is NON-unique — Quantity allows several entries per day; one-per-day for
        // Daily is enforced in the toggle endpoint, not the schema.
        b.Entity<ChallengeEntry>().HasIndex(x => new { x.ChallengeId, x.Date });
        b.Entity<ChallengeEntry>()
            .HasOne(x => x.Challenge).WithMany(c => c.Entries)
            .HasForeignKey(x => x.ChallengeId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<SpokePracticeLog>().HasIndex(x => new { x.PillarKey, x.Date });
        b.Entity<SpokePracticeLog>()
            .HasOne(x => x.Habit).WithMany()
            .HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<SpokePracticeLog>()
            .HasOne(x => x.SkillGoal).WithMany()
            .HasForeignKey(x => x.SkillGoalId).OnDelete(DeleteBehavior.SetNull);

        b.Entity<SkillLadderPass>().HasIndex(x => new { x.TierCode, x.PassedOn }).IsUnique();
        b.Entity<SkillLadderPass>().HasIndex(x => new { x.PillarKey, x.SpokeKey });

        b.Entity<SkillTelemetryRecord>()
            .HasIndex(x => new { x.Source, x.ExternalId })
            .IsUnique()
            .HasFilter("\"ExternalId\" IS NOT NULL");
        b.Entity<SkillTelemetryRecord>().HasIndex(x => new { x.PillarKey, x.SpokeKey, x.RecordedOn });

        b.Entity<SongProject>().HasIndex(x => new { x.InAnvil, x.Stage });

        b.Entity<WeeklyDeckTemplateItem>().HasIndex(x => new { x.IsActive, x.SortOrder });
        b.Entity<WeeklyDeckTemplateItem>()
            .HasOne(x => x.Habit).WithMany()
            .HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.SetNull);

        b.Entity<WeeklyDeckWeek>().HasIndex(x => x.WeekStart).IsUnique();
        b.Entity<ExerciseClassification>().HasIndex(x => x.NormalizedName).IsUnique();
    }
}
