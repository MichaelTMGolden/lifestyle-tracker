using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddHabitGoalPlanning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ChallengeId",
                table: "SkillGoals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CountTarget",
                table: "SkillGoals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CountUnit",
                table: "SkillGoals",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CountValue",
                table: "SkillGoals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "GoalPracticeMinutes",
                table: "SkillGoals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Horizon",
                table: "SkillGoals",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "short");

            migrationBuilder.AddColumn<int>(
                name: "ParentGoalId",
                table: "SkillGoals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Placement",
                table: "SkillGoals",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "backlog");

            migrationBuilder.AddColumn<string>(
                name: "PlanningTier",
                table: "SkillGoals",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "trial");

            migrationBuilder.AddColumn<int>(
                name: "RewardXp",
                table: "SkillGoals",
                type: "integer",
                nullable: false,
                defaultValue: 250);

            // The previous Focus timer displayed the oldest unfinished goal for each habit.
            migrationBuilder.Sql("""
                UPDATE "SkillGoals" AS goal
                SET "Placement" = 'focus'
                FROM (
                    SELECT DISTINCT ON ("HabitId") "Id"
                    FROM "SkillGoals"
                    WHERE "DoneOn" IS NULL
                    ORDER BY "HabitId", "CreatedOn", "Id"
                ) AS lead
                WHERE goal."Id" = lead."Id";
                UPDATE "SkillGoals" SET "RewardXp" = 150 WHERE "DoneOn" IS NOT NULL;
                """);

            migrationBuilder.AddColumn<string>(
                name: "GoalTitle",
                table: "HabitTimers",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SkillGoalId",
                table: "HabitTimers",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FocusSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    HabitId = table.Column<int>(type: "integer", nullable: false),
                    SkillGoalId = table.Column<int>(type: "integer", nullable: true),
                    GoalTitle = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FocusSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FocusSessions_Habits_HabitId",
                        column: x => x.HabitId,
                        principalTable: "Habits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FocusSessions_SkillGoals_SkillGoalId",
                        column: x => x.SkillGoalId,
                        principalTable: "SkillGoals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SkillGoals_ActiveHabit",
                table: "SkillGoals",
                column: "HabitId",
                unique: true,
                filter: "\"DoneOn\" IS NULL AND \"Placement\" = 'focus'");

            migrationBuilder.CreateIndex(
                name: "IX_SkillGoals_ChallengeId",
                table: "SkillGoals",
                column: "ChallengeId");

            migrationBuilder.CreateIndex(
                name: "IX_SkillGoals_ParentGoalId",
                table: "SkillGoals",
                column: "ParentGoalId");

            migrationBuilder.CreateIndex(
                name: "IX_HabitTimers_SkillGoalId",
                table: "HabitTimers",
                column: "SkillGoalId");

            migrationBuilder.CreateIndex(
                name: "IX_FocusSessions_HabitId_EndedAt",
                table: "FocusSessions",
                columns: new[] { "HabitId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FocusSessions_SkillGoalId",
                table: "FocusSessions",
                column: "SkillGoalId");

            migrationBuilder.AddForeignKey(
                name: "FK_HabitTimers_SkillGoals_SkillGoalId",
                table: "HabitTimers",
                column: "SkillGoalId",
                principalTable: "SkillGoals",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_SkillGoals_Challenges_ChallengeId",
                table: "SkillGoals",
                column: "ChallengeId",
                principalTable: "Challenges",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_SkillGoals_SkillGoals_ParentGoalId",
                table: "SkillGoals",
                column: "ParentGoalId",
                principalTable: "SkillGoals",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HabitTimers_SkillGoals_SkillGoalId",
                table: "HabitTimers");

            migrationBuilder.DropForeignKey(
                name: "FK_SkillGoals_Challenges_ChallengeId",
                table: "SkillGoals");

            migrationBuilder.DropForeignKey(
                name: "FK_SkillGoals_SkillGoals_ParentGoalId",
                table: "SkillGoals");

            migrationBuilder.DropTable(
                name: "FocusSessions");

            migrationBuilder.DropIndex(
                name: "IX_SkillGoals_ActiveHabit",
                table: "SkillGoals");

            migrationBuilder.DropIndex(
                name: "IX_SkillGoals_ChallengeId",
                table: "SkillGoals");

            migrationBuilder.DropIndex(
                name: "IX_SkillGoals_ParentGoalId",
                table: "SkillGoals");

            migrationBuilder.DropIndex(
                name: "IX_HabitTimers_SkillGoalId",
                table: "HabitTimers");

            migrationBuilder.DropColumn(
                name: "ChallengeId",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "CountTarget",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "CountUnit",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "CountValue",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "GoalPracticeMinutes",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "Horizon",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "ParentGoalId",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "Placement",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "PlanningTier",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "RewardXp",
                table: "SkillGoals");

            migrationBuilder.DropColumn(
                name: "GoalTitle",
                table: "HabitTimers");

            migrationBuilder.DropColumn(
                name: "SkillGoalId",
                table: "HabitTimers");
        }
    }
}
