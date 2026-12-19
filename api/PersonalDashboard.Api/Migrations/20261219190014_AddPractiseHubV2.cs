using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPractiseHubV2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DossierJson",
                table: "SongProjects",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DossierRevision",
                table: "SongProjects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Revision",
                table: "SongProjects",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "Uid",
                table: "SongProjects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "SetupPending",
                table: "Goals",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "PracticeAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    HabitId = table.Column<int>(type: "integer", nullable: false),
                    LocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    CreditedMinutes = table.Column<int>(type: "integer", nullable: false),
                    WorkoutCoveredMinutes = table.Column<int>(type: "integer", nullable: false),
                    WorkoutRef = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    FocusSessionId = table.Column<int>(type: "integer", nullable: true),
                    SkillGoalId = table.Column<int>(type: "integer", nullable: true),
                    CreatedLog = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeAllocations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeBookCheckpoints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    BookId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Unit = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Stage = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Field = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    RemainingSeconds = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeBookCheckpoints", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeCandidates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    IdeaId = table.Column<Guid>(type: "uuid", nullable: false),
                    Passage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    IntendedEffect = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    SourceRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceStepId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetSongId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetSongRevision = table.Column<int>(type: "integer", nullable: true),
                    Section = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    State = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    DecisionNote = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeCandidates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeChanges",
                columns: table => new
                {
                    Seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EntityKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Removed = table.Column<bool>(type: "boolean", nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeChanges", x => x.Seq);
                });

            migrationBuilder.CreateTable(
                name: "PracticeCommitments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    OutcomeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Deliverable = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    ProofRequested = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    NextAction = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    DueUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    OutcomeNote = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    EvidenceJson = table.Column<string>(type: "text", nullable: false),
                    ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeCommitments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeCompletions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepRevision = table.Column<int>(type: "integer", nullable: false),
                    Generation = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ResponseId = table.Column<Guid>(type: "uuid", nullable: true),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    SegmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    DeviceId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UndoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeCompletions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PayloadJson = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeEvidence", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeOperations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    BodyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    HttpStatus = table.Column<int>(type: "integer", nullable: false),
                    ReceiptJson = table.Column<string>(type: "text", nullable: false),
                    DeviceId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    PairingId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeOperations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticePairings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    DeviceId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    DestinationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Verifier = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Salt = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ScopesJson = table.Column<string>(type: "text", nullable: false),
                    ChoicesJson = table.Column<string>(type: "text", nullable: false),
                    SongIdsJson = table.Column<string>(type: "text", nullable: false),
                    GrantVersion = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticePairings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeParks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Scope = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    DecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    NextAction = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    ParkedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeParks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticePlans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Scope = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Priority = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    TaskId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TaskRevision = table.Column<int>(type: "integer", nullable: false),
                    DecisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAction = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Minutes = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticePlans", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticePreferences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Value = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Consented = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticePreferences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticePreviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    UsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticePreviews", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeReminderDeliveries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommitmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommitmentRevision = table.Column<int>(type: "integer", nullable: false),
                    ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ScheduledFor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AnsweredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeReminderDeliveries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeResponses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepRevision = table.Column<int>(type: "integer", nullable: false),
                    FieldId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Text = table.Column<string>(type: "text", nullable: true),
                    NoteRef = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    Favourite = table.Column<bool>(type: "boolean", nullable: false),
                    DeviceId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeResponses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeReviews",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectRevision = table.Column<int>(type: "integer", nullable: false),
                    SubjectRef = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DetailJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeReviews", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    ProgrammeId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    ProgrammeVersion = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    RunKind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    State = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    ArchiveReason = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeSegments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeviceId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    StartUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Seconds = table.Column<int>(type: "integer", nullable: true),
                    Estimated = table.Column<bool>(type: "boolean", nullable: false),
                    LocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceRef = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    AddedInRevision = table.Column<int>(type: "integer", nullable: false),
                    Withdrawn = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeSegments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeSessionRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    PrimaryInstrument = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TagsJson = table.Column<string>(type: "text", nullable: false),
                    LocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EditedTotalSeconds = table.Column<int>(type: "integer", nullable: true),
                    Estimated = table.Column<bool>(type: "boolean", nullable: false),
                    RecordedSeconds = table.Column<int>(type: "integer", nullable: true),
                    CreditedMinutes = table.Column<int>(type: "integer", nullable: false),
                    SplitJson = table.Column<string>(type: "text", nullable: true),
                    OriginRefsJson = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeSessionRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeSessionRevisions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeSessionRevisions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeSongRevisions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SongUid = table.Column<Guid>(type: "uuid", nullable: false),
                    SongProjectId = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "text", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeSongRevisions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeStepSnapshots",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Area = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    StoppingRule = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    ReviewGate = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    EquipmentJson = table.Column<string>(type: "text", nullable: false),
                    PromptRef = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    PromptText = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Generation = table.Column<int>(type: "integer", nullable: false),
                    PreviewId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeStepSnapshots", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SongProjects_Uid",
                table: "SongProjects",
                column: "Uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeAllocations_OwnerId_HabitId_LocalDate",
                table: "PracticeAllocations",
                columns: new[] { "OwnerId", "HabitId", "LocalDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeAllocations_SessionId_HabitId",
                table: "PracticeAllocations",
                columns: new[] { "SessionId", "HabitId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeAllocations_WorkoutRef",
                table: "PracticeAllocations",
                column: "WorkoutRef");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeCandidates_OwnerId_State",
                table: "PracticeCandidates",
                columns: new[] { "OwnerId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeChanges_OwnerId_Scope_EntityKind_EntityId_Seq",
                table: "PracticeChanges",
                columns: new[] { "OwnerId", "Scope", "EntityKind", "EntityId", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeChanges_OwnerId_Scope_Seq",
                table: "PracticeChanges",
                columns: new[] { "OwnerId", "Scope", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeCommitments_OwnerId_State_DueUtc",
                table: "PracticeCommitments",
                columns: new[] { "OwnerId", "State", "DueUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeCompletions_OwnerId_RunId_StepId_StepRevision_Gener~",
                table: "PracticeCompletions",
                columns: new[] { "OwnerId", "RunId", "StepId", "StepRevision", "Generation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeOperations_OwnerId_OperationId",
                table: "PracticeOperations",
                columns: new[] { "OwnerId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticePairings_OwnerId",
                table: "PracticePairings",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeParks_OwnerId_Scope",
                table: "PracticeParks",
                columns: new[] { "OwnerId", "Scope" },
                unique: true,
                filter: "\"State\" = 'parked'");

            migrationBuilder.CreateIndex(
                name: "IX_PracticePlans_OwnerId_Scope",
                table: "PracticePlans",
                columns: new[] { "OwnerId", "Scope" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticePreferences_OwnerId_Kind_State",
                table: "PracticePreferences",
                columns: new[] { "OwnerId", "Kind", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeReminderDeliveries_CommitmentId_CommitmentRevision",
                table: "PracticeReminderDeliveries",
                columns: new[] { "CommitmentId", "CommitmentRevision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeResponses_OwnerId_RunId_StepId",
                table: "PracticeResponses",
                columns: new[] { "OwnerId", "RunId", "StepId" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeReviews_OwnerId_Kind_SubjectId_SubjectRevision_Subj~",
                table: "PracticeReviews",
                columns: new[] { "OwnerId", "Kind", "SubjectId", "SubjectRevision", "SubjectRef" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeReviews_OwnerId_State",
                table: "PracticeReviews",
                columns: new[] { "OwnerId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeRuns_OwnerId_State_RunKind",
                table: "PracticeRuns",
                columns: new[] { "OwnerId", "State", "RunKind" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeSegments_SessionId",
                table: "PracticeSegments",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeSegments_SourceRef",
                table: "PracticeSegments",
                column: "SourceRef");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeSessionRecords_OwnerId_LocalDate",
                table: "PracticeSessionRecords",
                columns: new[] { "OwnerId", "LocalDate" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeSessionRevisions_SessionId_Revision",
                table: "PracticeSessionRevisions",
                columns: new[] { "SessionId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeSongRevisions_SongUid_Revision",
                table: "PracticeSongRevisions",
                columns: new[] { "SongUid", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeStepSnapshots_OwnerId_RunId_State",
                table: "PracticeStepSnapshots",
                columns: new[] { "OwnerId", "RunId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_PracticeStepSnapshots_RunId_StepId_Revision",
                table: "PracticeStepSnapshots",
                columns: new[] { "RunId", "StepId", "Revision" },
                unique: true);

            // Existing songs get their opaque shared id now; their first revision is recorded on the first songs read.
            migrationBuilder.Sql("UPDATE \"SongProjects\" SET \"Uid\" = gen_random_uuid() WHERE \"Uid\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PracticeAllocations");

            migrationBuilder.DropTable(
                name: "PracticeBookCheckpoints");

            migrationBuilder.DropTable(
                name: "PracticeCandidates");

            migrationBuilder.DropTable(
                name: "PracticeChanges");

            migrationBuilder.DropTable(
                name: "PracticeCommitments");

            migrationBuilder.DropTable(
                name: "PracticeCompletions");

            migrationBuilder.DropTable(
                name: "PracticeEvidence");

            migrationBuilder.DropTable(
                name: "PracticeOperations");

            migrationBuilder.DropTable(
                name: "PracticePairings");

            migrationBuilder.DropTable(
                name: "PracticeParks");

            migrationBuilder.DropTable(
                name: "PracticePlans");

            migrationBuilder.DropTable(
                name: "PracticePreferences");

            migrationBuilder.DropTable(
                name: "PracticePreviews");

            migrationBuilder.DropTable(
                name: "PracticeReminderDeliveries");

            migrationBuilder.DropTable(
                name: "PracticeResponses");

            migrationBuilder.DropTable(
                name: "PracticeReviews");

            migrationBuilder.DropTable(
                name: "PracticeRuns");

            migrationBuilder.DropTable(
                name: "PracticeSegments");

            migrationBuilder.DropTable(
                name: "PracticeSessionRecords");

            migrationBuilder.DropTable(
                name: "PracticeSessionRevisions");

            migrationBuilder.DropTable(
                name: "PracticeSongRevisions");

            migrationBuilder.DropTable(
                name: "PracticeStepSnapshots");

            migrationBuilder.DropIndex(
                name: "IX_SongProjects_Uid",
                table: "SongProjects");

            migrationBuilder.DropColumn(
                name: "DossierJson",
                table: "SongProjects");

            migrationBuilder.DropColumn(
                name: "DossierRevision",
                table: "SongProjects");

            migrationBuilder.DropColumn(
                name: "Revision",
                table: "SongProjects");

            migrationBuilder.DropColumn(
                name: "Uid",
                table: "SongProjects");

            migrationBuilder.DropColumn(
                name: "SetupPending",
                table: "Goals");
        }
    }
}
