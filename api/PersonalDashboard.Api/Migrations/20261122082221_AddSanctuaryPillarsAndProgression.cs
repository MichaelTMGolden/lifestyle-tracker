using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddSanctuaryPillarsAndProgression : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "TodoItems",
                type: "text",
                nullable: false,
                defaultValue: "personal");

            migrationBuilder.AddColumn<int>(
                name: "InvestedMinutes",
                table: "SkillGoals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SpokeKey",
                table: "SkillGoals",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tier",
                table: "SkillGoals",
                type: "text",
                nullable: false,
                defaultValue: "trial");

            migrationBuilder.AddColumn<string>(
                name: "PillarKey",
                table: "Habits",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActiveSeasonFocus",
                table: "DashboardSettings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "BaselineHrvMs",
                table: "DashboardSettings",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "BaselineRestingHr",
                table: "DashboardSettings",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "FallbackBodyweightKg",
                table: "DashboardSettings",
                type: "double precision",
                nullable: false,
                defaultValue: 75.0);

            migrationBuilder.AddColumn<bool>(
                name: "ShowHourlyTimetable",
                table: "DashboardSettings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "TargetHrvMs",
                table: "DashboardSettings",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "TargetRestingHr",
                table: "DashboardSettings",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "DailyTodos",
                type: "text",
                nullable: false,
                defaultValue: "personal");

            migrationBuilder.CreateTable(
                name: "ExerciseClassifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NormalizedName = table.Column<string>(type: "text", nullable: false),
                    MovementBucket = table.Column<string>(type: "text", nullable: false),
                    PplGroup = table.Column<string>(type: "text", nullable: false),
                    IsCompound = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExerciseClassifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SkillLadderPasses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PillarKey = table.Column<string>(type: "text", nullable: false),
                    SpokeKey = table.Column<string>(type: "text", nullable: false),
                    TierCode = table.Column<string>(type: "text", nullable: false),
                    PassedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillLadderPasses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SkillTelemetryRecords",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    ExternalId = table.Column<string>(type: "text", nullable: true),
                    PillarKey = table.Column<string>(type: "text", nullable: false),
                    SpokeKey = table.Column<string>(type: "text", nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    ExerciseName = table.Column<string>(type: "text", nullable: true),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: true),
                    MetricsJson = table.Column<string>(type: "text", nullable: true),
                    RecordedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillTelemetryRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SongProjects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Stage = table.Column<string>(type: "text", nullable: false),
                    InAnvil = table.Column<bool>(type: "boolean", nullable: false),
                    InCampaign = table.Column<bool>(type: "boolean", nullable: false),
                    BandLocked = table.Column<bool>(type: "boolean", nullable: false),
                    InitialDraftText = table.Column<string>(type: "text", nullable: false),
                    CurrentLyricsText = table.Column<string>(type: "text", nullable: false),
                    CentralLine = table.Column<string>(type: "text", nullable: true),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    DeterministicScore = table.Column<double>(type: "double precision", nullable: true),
                    CriticScore = table.Column<double>(type: "double precision", nullable: true),
                    CriticFeedback = table.Column<string>(type: "text", nullable: true),
                    MetricsJson = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ShippedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SongProjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SpokePracticeLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PillarKey = table.Column<string>(type: "text", nullable: false),
                    SpokeKey = table.Column<string>(type: "text", nullable: false),
                    HabitId = table.Column<int>(type: "integer", nullable: true),
                    SkillGoalId = table.Column<int>(type: "integer", nullable: true),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    LoggedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpokePracticeLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SpokePracticeLogs_Habits_HabitId",
                        column: x => x.HabitId,
                        principalTable: "Habits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SpokePracticeLogs_SkillGoals_SkillGoalId",
                        column: x => x.SkillGoalId,
                        principalTable: "SkillGoals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "WeeklyDeckTemplateItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Title = table.Column<string>(type: "text", nullable: false),
                    PillarKey = table.Column<string>(type: "text", nullable: true),
                    HabitId = table.Column<int>(type: "integer", nullable: true),
                    AutoMatchKind = table.Column<string>(type: "text", nullable: false),
                    TargetCount = table.Column<int>(type: "integer", nullable: false),
                    TargetMinutes = table.Column<int>(type: "integer", nullable: false),
                    TravelTargetCount = table.Column<int>(type: "integer", nullable: false),
                    DeloadTargetCount = table.Column<int>(type: "integer", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeeklyDeckTemplateItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WeeklyDeckTemplateItems_Habits_HabitId",
                        column: x => x.HabitId,
                        principalTable: "Habits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "WeeklyDeckWeeks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WeekStart = table.Column<DateOnly>(type: "date", nullable: false),
                    Mode = table.Column<string>(type: "text", nullable: false),
                    ManualClaimsJson = table.Column<string>(type: "text", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeeklyDeckWeeks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExerciseClassifications_NormalizedName",
                table: "ExerciseClassifications",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SkillLadderPasses_PillarKey_SpokeKey",
                table: "SkillLadderPasses",
                columns: new[] { "PillarKey", "SpokeKey" });

            migrationBuilder.CreateIndex(
                name: "IX_SkillLadderPasses_TierCode_PassedOn",
                table: "SkillLadderPasses",
                columns: new[] { "TierCode", "PassedOn" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SkillTelemetryRecords_PillarKey_SpokeKey_RecordedOn",
                table: "SkillTelemetryRecords",
                columns: new[] { "PillarKey", "SpokeKey", "RecordedOn" });

            migrationBuilder.CreateIndex(
                name: "IX_SkillTelemetryRecords_Source_ExternalId",
                table: "SkillTelemetryRecords",
                columns: new[] { "Source", "ExternalId" },
                unique: true,
                filter: "\"ExternalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SongProjects_InAnvil_Stage",
                table: "SongProjects",
                columns: new[] { "InAnvil", "Stage" });

            migrationBuilder.CreateIndex(
                name: "IX_SpokePracticeLogs_HabitId",
                table: "SpokePracticeLogs",
                column: "HabitId");

            migrationBuilder.CreateIndex(
                name: "IX_SpokePracticeLogs_PillarKey_Date",
                table: "SpokePracticeLogs",
                columns: new[] { "PillarKey", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_SpokePracticeLogs_SkillGoalId",
                table: "SpokePracticeLogs",
                column: "SkillGoalId");

            migrationBuilder.CreateIndex(
                name: "IX_WeeklyDeckTemplateItems_HabitId",
                table: "WeeklyDeckTemplateItems",
                column: "HabitId");

            migrationBuilder.CreateIndex(
                name: "IX_WeeklyDeckTemplateItems_IsActive_SortOrder",
                table: "WeeklyDeckTemplateItems",
                columns: new[] { "IsActive", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_WeeklyDeckWeeks_WeekStart",
                table: "WeeklyDeckWeeks",
                column: "WeekStart",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExerciseClassifications");

            migrationBuilder.DropTable(
                name: "SkillLadderPasses");

            migrationBuilder.DropTable(
                name: "SkillTelemetryRecords");

            migrationBuilder.DropTable(
                name: "SongProjects");

            migrationBuilder.DropTable(
                name: "SpokePracticeLogs");

            migrationBuilder.DropTable(
                name: "WeeklyDeckTemplateItems");

            migrationBuilder.DropTable(
                name: "WeeklyDeckWeeks");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "TodoItems");

            migrationBuilder.DropColumn(
                name: "InvestedMinutes",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "SpokeKey",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "Tier",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "PillarKey",
                table: "Habits");

            migrationBuilder.DropColumn(
                name: "ActiveSeasonFocus",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "BaselineHrvMs",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "BaselineRestingHr",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "FallbackBodyweightKg",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "ShowHourlyTimetable",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "TargetHrvMs",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "TargetRestingHr",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "DailyTodos");
        }
    }
}
