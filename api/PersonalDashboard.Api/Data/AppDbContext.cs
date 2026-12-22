using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Schedule;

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
    public DbSet<LightDay> LightDays => Set<LightDay>();
    public DbSet<SkillGoal> SkillGoals => Set<SkillGoal>();
    public DbSet<SkillGoalStep> SkillGoalSteps => Set<SkillGoalStep>();
    public DbSet<HabitTimer> HabitTimers => Set<HabitTimer>();
    public DbSet<FocusSession> FocusSessions => Set<FocusSession>();
    public DbSet<AppliedRequest> AppliedRequests => Set<AppliedRequest>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<AppSecret> AppSecrets => Set<AppSecret>();
    internal DbSet<ChatAuditRow> ChatAudit => Set<ChatAuditRow>();
    internal DbSet<ChatReviewState> ChatReview => Set<ChatReviewState>();
    public DbSet<WorkBriefConnection> WorkBriefConnections => Set<WorkBriefConnection>();
    public DbSet<WorkBriefNote> WorkBriefNotes => Set<WorkBriefNote>();
    public DbSet<AgentLogEvent> AgentLogEvents => Set<AgentLogEvent>();
    public DbSet<AgentLogTask> AgentLogTasks => Set<AgentLogTask>();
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
    public DbSet<PractiseSession> PractiseSessions => Set<PractiseSession>();
    public DbSet<SongProject> SongProjects => Set<SongProject>();
    public DbSet<OpenQuestion> OpenQuestions => Set<OpenQuestion>();
    public DbSet<HourGoalPin> HourGoalPins => Set<HourGoalPin>();
    public DbSet<OpenQuestionPromotion> OpenQuestionPromotions => Set<OpenQuestionPromotion>();
    public DbSet<QuestionSyncCursor> QuestionSyncCursors => Set<QuestionSyncCursor>();
    public DbSet<WhatsAppBufferedMessage> WhatsAppBufferedMessages => Set<WhatsAppBufferedMessage>();
    public DbSet<OpenQuestionFeedback> OpenQuestionFeedbacks => Set<OpenQuestionFeedback>();
    // Practise Hub protocol v2 (owner-scoped practice service).
    public DbSet<PractiseHubV2.PracticeOperation> PracticeOperations => Set<PractiseHubV2.PracticeOperation>();
    public DbSet<PractiseHubV2.PracticeChange> PracticeChanges => Set<PractiseHubV2.PracticeChange>();
    public DbSet<PractiseHubV2.PracticePreview> PracticePreviews => Set<PractiseHubV2.PracticePreview>();
    public DbSet<PractiseHubV2.PracticeRun> PracticeRuns => Set<PractiseHubV2.PracticeRun>();
    public DbSet<PractiseHubV2.PracticeStepSnapshot> PracticeStepSnapshots => Set<PractiseHubV2.PracticeStepSnapshot>();
    public DbSet<PractiseHubV2.PracticeResponse> PracticeResponses => Set<PractiseHubV2.PracticeResponse>();
    public DbSet<PractiseHubV2.PracticeCompletion> PracticeCompletions => Set<PractiseHubV2.PracticeCompletion>();
    public DbSet<PractiseHubV2.PracticeSessionRecord> PracticeSessionRecords => Set<PractiseHubV2.PracticeSessionRecord>();
    public DbSet<PractiseHubV2.PracticeSegment> PracticeSegments => Set<PractiseHubV2.PracticeSegment>();
    public DbSet<PractiseHubV2.PracticeSessionRevision> PracticeSessionRevisions => Set<PractiseHubV2.PracticeSessionRevision>();
    public DbSet<PractiseHubV2.PracticeAllocation> PracticeAllocations => Set<PractiseHubV2.PracticeAllocation>();
    public DbSet<PractiseHubV2.PracticeReview> PracticeReviews => Set<PractiseHubV2.PracticeReview>();
    public DbSet<PractiseHubV2.PracticePlan> PracticePlans => Set<PractiseHubV2.PracticePlan>();
    public DbSet<PractiseHubV2.PracticePark> PracticeParks => Set<PractiseHubV2.PracticePark>();
    public DbSet<PractiseHubV2.PracticePreference> PracticePreferences => Set<PractiseHubV2.PracticePreference>();
    public DbSet<PractiseHubV2.PracticeCommitment> PracticeCommitments => Set<PractiseHubV2.PracticeCommitment>();
    public DbSet<PractiseHubV2.PracticeReminderDelivery> PracticeReminderDeliveries => Set<PractiseHubV2.PracticeReminderDelivery>();
    public DbSet<PractiseHubV2.PracticeCandidate> PracticeCandidates => Set<PractiseHubV2.PracticeCandidate>();
    public DbSet<PractiseHubV2.PracticeBookCheckpoint> PracticeBookCheckpoints => Set<PractiseHubV2.PracticeBookCheckpoint>();
    public DbSet<PractiseHubV2.PracticeEvidence> PracticeEvidence => Set<PractiseHubV2.PracticeEvidence>();
    public DbSet<PractiseHubV2.PracticeSongRevision> PracticeSongRevisions => Set<PractiseHubV2.PracticeSongRevision>();
    public DbSet<PractiseHubV2.PracticePairing> PracticePairings => Set<PractiseHubV2.PracticePairing>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<DataSource>().HasIndex(x => new { x.Kind, x.Name }).IsUnique();
        b.Entity<PractiseSession>().HasIndex(x => x.ExternalId).IsUnique();
        b.Entity<PractiseSession>().HasIndex(x => x.RecordedOn);
        b.Entity<PractiseSession>().HasIndex(x => new { x.Instrument, x.RecordedAt });
        b.Entity<PractiseSession>().Property(x => x.ExternalId).HasMaxLength(80);
        b.Entity<PractiseSession>().Property(x => x.Instrument).HasMaxLength(16);
        b.Entity<PractiseSession>().Property(x => x.Area).HasMaxLength(40);
        b.Entity<PractiseSession>().Property(x => x.Activity).HasMaxLength(80);
        b.Entity<PractiseSession>().Property(x => x.Kind).HasMaxLength(16);
        b.Entity<PractiseSession>().Property(x => x.Name).HasMaxLength(120);
        b.Entity<PractiseSession>().Property(x => x.Label).HasMaxLength(160);
        b.Entity<PractiseSession>().Property(x => x.Unit).HasMaxLength(40);
        b.Entity<PractiseSession>().Property(x => x.Display).HasMaxLength(40);
        // Client-chosen ids (see AppliedRequest); never generated here.
        b.Entity<AppliedRequest>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<AppliedRequest>().HasIndex(x => x.AppliedAt);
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
        b.Entity<HabitLog>().HasIndex(x => x.Date);

        b.Entity<AppSecret>().HasKey(x => x.Key);
        b.Entity<ChatAuditRow>().ToTable("chat_audit");
        b.Entity<ChatReviewState>().ToTable("chat_weekly_review");
        b.Entity<ChatReviewState>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<ChatAuditRow>().HasIndex(x => x.At);
        b.Entity<ChatAuditRow>().Property(x => x.Payload).IsConcurrencyToken();
        b.Entity<ChatAuditRow>().HasIndex(x => x.PreviewDigest).IsUnique();
        b.Entity<WorkBriefConnection>().HasKey(x => x.Source);
        b.Entity<WorkBriefConnection>().Property(x => x.Source).HasMaxLength(16);
        b.Entity<WorkBriefConnection>().Property(x => x.Version).IsConcurrencyToken();
        b.Entity<WorkBriefNote>().Property(x => x.Scope).HasMaxLength(8);
        b.Entity<WorkBriefNote>().Property(x => x.Target).HasMaxLength(12);
        b.Entity<WorkBriefNote>().Property(x => x.ItemKey).HasMaxLength(96);
        b.Entity<WorkBriefNote>().Property(x => x.Text).HasMaxLength(500);
        b.Entity<WorkBriefNote>().HasIndex(x => new { x.Scope, x.Day });
        b.Entity<AgentLogEvent>().HasKey(x => x.EventId);
        b.Entity<AgentLogEvent>().Property(x => x.EventId).ValueGeneratedNever();
        b.Entity<AgentLogEvent>().HasIndex(x => new { x.TaskId, x.Status }).IsUnique().HasFilter("\"Status\" <> 'update'");
        b.Entity<AgentLogEvent>().HasIndex(x => x.OccurredAt);
        b.Entity<AgentLogEvent>().Property(x => x.Actor).HasMaxLength(60);
        b.Entity<AgentLogEvent>().Property(x => x.Note).HasMaxLength(300);
        b.Entity<AgentLogEvent>().Property(x => x.Status).HasMaxLength(8);
        b.Entity<AgentLogEvent>().HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId);
        b.Entity<AgentLogTask>().HasKey(x => x.TaskId);
        b.Entity<AgentLogTask>().Property(x => x.TaskId).ValueGeneratedNever();
        b.Entity<AgentLogTask>().HasIndex(x => new { x.Status, x.OccurredAt });
        b.Entity<AgentLogTask>().Property(x => x.Title).HasMaxLength(160);
        b.Entity<AgentLogTask>().Property(x => x.Agent).HasMaxLength(60);
        b.Entity<AgentLogTask>().Property(x => x.Actor).HasMaxLength(60);
        b.Entity<AgentLogTask>().Property(x => x.Note).HasMaxLength(300);
        b.Entity<AgentLogTask>().Property(x => x.Status).HasMaxLength(8);
        b.Entity<AgentLogTask>().Property(x => x.Ticket).HasMaxLength(48);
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
        b.Entity<SkillGoal>().Property(x => x.Placement).HasMaxLength(8).HasDefaultValue("backlog");
        b.Entity<SkillGoal>().Property(x => x.Horizon).HasMaxLength(8).HasDefaultValue("short");
        b.Entity<SkillGoal>().Property(x => x.PlanningTier).HasMaxLength(12).HasDefaultValue("trial");
        b.Entity<SkillGoal>().Property(x => x.RewardXp).HasDefaultValue(250);
        b.Entity<SkillGoal>().Property(x => x.CountUnit).HasMaxLength(40);
        b.Entity<SkillGoal>().Property(x => x.InvestedMinutes).HasColumnName("GoalPracticeMinutes");
        b.Entity<SkillGoal>().HasIndex(x => x.HabitId, "IX_SkillGoals_ActiveHabit").IsUnique()
            .HasFilter("\"DoneOn\" IS NULL AND \"Placement\" = 'focus'");
        b.Entity<SkillGoal>().HasOne<SkillGoal>().WithMany().HasForeignKey(x => x.ParentGoalId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<SkillGoal>().HasOne<Challenge>().WithMany().HasForeignKey(x => x.ChallengeId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<SkillGoal>().HasIndex(x => x.HabitId);
        b.Entity<SkillGoal>().HasOne(x => x.Habit).WithMany().HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SkillGoalStep>().Property(x => x.Title).HasMaxLength(120);
        b.Entity<SkillGoalStep>().HasOne<SkillGoal>().WithMany(g => g.Steps).HasForeignKey(x => x.SkillGoalId).OnDelete(DeleteBehavior.Cascade);

        // At most one running timer per habit; deleting the habit clears it.
        b.Entity<HabitTimer>().HasIndex(x => x.HabitId).IsUnique();
        b.Entity<HabitTimer>().Property(x => x.GoalTitle).HasMaxLength(120);
        b.Entity<HabitTimer>().HasOne<SkillGoal>().WithMany().HasForeignKey(x => x.SkillGoalId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<FocusSession>().Property(x => x.GoalTitle).HasMaxLength(120);
        b.Entity<FocusSession>().HasIndex(x => new { x.HabitId, x.EndedAt });
        b.Entity<FocusSession>().HasOne<Habit>().WithMany().HasForeignKey(x => x.HabitId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<FocusSession>().HasOne<SkillGoal>().WithMany().HasForeignKey(x => x.SkillGoalId).OnDelete(DeleteBehavior.SetNull);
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
        b.Entity<HourGoalPin>().HasKey(x => x.GoalId);
        b.Entity<HourGoalPin>().HasOne(x => x.Goal).WithMany().HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<OpenQuestionPromotion>().HasIndex(x => x.RequestId).IsUnique();
        b.Entity<OpenQuestionPromotion>().HasIndex(x => x.OpenQuestionId).IsUnique().HasFilter("\"ReversedAt\" IS NULL");
        b.Entity<OpenQuestionPromotion>().HasIndex(x => x.TodoItemId);
        b.Entity<OpenQuestionPromotion>().Property(x => x.CreatedTitle).HasMaxLength(280);
        b.Entity<OpenQuestionPromotion>().Property(x => x.CreatedScope).HasMaxLength(12);
        b.Entity<OpenQuestionPromotion>().Property(x => x.Outcome).HasMaxLength(24);
        b.Entity<OpenQuestionPromotion>().HasOne<OpenQuestion>().WithMany().HasForeignKey(x => x.OpenQuestionId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<TodoItem>().HasIndex(x => x.DueAt);
        b.Entity<TodoItem>().HasIndex(x => new { x.PlannedFor, x.IsPriority });
        b.Entity<TodoItem>().HasIndex(x => x.CompletedAt).HasFilter("\"CompletedAt\" IS NULL");
        b.Entity<TodoItem>().Property(x => x.Scope).HasMaxLength(12).HasDefaultValue("personal");
        b.Entity<DailyTodo>().Property(x => x.Scope).HasMaxLength(12).HasDefaultValue("personal");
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
        b.Entity<Alert>().HasIndex(x => new { x.Status, x.ForDate });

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
        b.Entity<Challenge>().Property(x => x.Kind).HasMaxLength(12).HasDefaultValue("do");
        b.Entity<ChallengeEntry>().HasIndex(x => new { x.ChallengeId, x.Date });
        b.Entity<ChallengeEntry>()
            .HasOne(x => x.Challenge).WithMany(c => c.Entries)
            .HasForeignKey(x => x.ChallengeId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<SongProject>().Property(x => x.Title).HasMaxLength(200);
        b.Entity<SongProject>().Property(x => x.Stage).HasMaxLength(20).HasDefaultValue("vault");
        b.Entity<SongProject>().HasIndex(x => new { x.InAnvil, x.Stage });
        b.Entity<SongProject>().Property(x => x.ClientId).HasMaxLength(80);
        b.Entity<SongProject>().HasIndex(x => x.ClientId).IsUnique(); // Postgres lets many rows share NULL
        b.Entity<SongProject>().HasIndex(x => x.Uid).IsUnique();

        b.Entity<OpenQuestion>().HasIndex(x => x.QuestionKey).IsUnique();
        b.Entity<OpenQuestion>().HasIndex(x => new { x.Status, x.AskedAt });
        b.Entity<OpenQuestion>().HasIndex(x => new { x.Provider, x.ThreadId });
        b.Entity<OpenQuestion>().Property(x => x.QuestionKey).HasMaxLength(160);
        b.Entity<OpenQuestion>().Property(x => x.Provider).HasMaxLength(24);
        b.Entity<OpenQuestion>().Property(x => x.Scope).HasMaxLength(16).HasDefaultValue("work");
        b.Entity<OpenQuestion>().Property(x => x.Kind).HasMaxLength(24).HasDefaultValue("question");
        b.Entity<OpenQuestion>().Property(x => x.Importance).HasMaxLength(16).HasDefaultValue("normal");
        b.Entity<OpenQuestion>().Property(x => x.AttentionType).HasMaxLength(24).HasDefaultValue("reply");
        b.Entity<OpenQuestion>().Property(x => x.EstimatedMinutes).HasDefaultValue(10);
        b.Entity<OpenQuestion>().Property(x => x.WhyMine).HasMaxLength(320);
        b.Entity<OpenQuestion>().Property(x => x.Status).HasMaxLength(24).HasDefaultValue("open");
        b.Entity<OpenQuestion>().Property(x => x.ChannelName).HasMaxLength(120);
        b.Entity<OpenQuestion>().Property(x => x.ThreadId).HasMaxLength(160);
        b.Entity<OpenQuestion>().Property(x => x.MessageId).HasMaxLength(160);
        b.Entity<OpenQuestion>().Property(x => x.SenderName).HasMaxLength(160);
        b.Entity<OpenQuestion>().Property(x => x.SenderId).HasMaxLength(160);
        b.Entity<OpenQuestion>().Property(x => x.Title).HasMaxLength(240);
        b.Entity<OpenQuestion>().Property(x => x.Summary).HasMaxLength(800);
        b.Entity<OpenQuestion>().Property(x => x.Quote).HasMaxLength(600);
        b.Entity<OpenQuestion>().Property(x => x.SourceUrl).HasMaxLength(600);
        b.Entity<OpenQuestion>().Property(x => x.OwnerAckNote).HasMaxLength(320);
        b.Entity<OpenQuestion>().Property(x => x.ResolutionReason).HasMaxLength(240);
        b.Entity<OpenQuestion>().Property(x => x.ReplyUrl).HasMaxLength(600);

        b.Entity<QuestionSyncCursor>().HasKey(x => x.Provider);
        b.Entity<QuestionSyncCursor>().Property(x => x.Provider).HasMaxLength(24);
        b.Entity<QuestionSyncCursor>().Property(x => x.CursorToken).HasMaxLength(240);
        b.Entity<QuestionSyncCursor>().Property(x => x.LastError).HasMaxLength(400);

        b.Entity<WhatsAppBufferedMessage>().HasIndex(x => x.ExternalId).IsUnique();
        b.Entity<WhatsAppBufferedMessage>().HasIndex(x => new { x.Processed, x.SentAt });
        b.Entity<WhatsAppBufferedMessage>().HasIndex(x => new { x.ChatJid, x.SentAt });
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.ExternalId).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.ChatJid).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.ChatName).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.SenderJid).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.SenderName).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.QuotedMessageId).HasMaxLength(160);
        b.Entity<WhatsAppBufferedMessage>().Property(x => x.Text).HasMaxLength(4000);

        b.Entity<OpenQuestionFeedback>().HasIndex(x => new { x.Active, x.CreatedAt });
        b.Entity<OpenQuestionFeedback>().Property(x => x.Kind).HasMaxLength(32);
        b.Entity<OpenQuestionFeedback>().Property(x => x.Provider).HasMaxLength(24);
        b.Entity<OpenQuestionFeedback>().Property(x => x.ChannelName).HasMaxLength(120);
        b.Entity<OpenQuestionFeedback>().Property(x => x.SenderName).HasMaxLength(160);
        b.Entity<OpenQuestionFeedback>().Property(x => x.RecipientRole).HasMaxLength(120);
        b.Entity<OpenQuestionFeedback>().Property(x => x.OriginalTitle).HasMaxLength(240);
        b.Entity<OpenQuestionFeedback>().Property(x => x.PatternSummary).HasMaxLength(400);
        b.Entity<OpenQuestionFeedback>().Property(x => x.ResolutionChannel).HasMaxLength(40);

        PractiseHubV2.PracticeModel.Configure(b);
    }
}
