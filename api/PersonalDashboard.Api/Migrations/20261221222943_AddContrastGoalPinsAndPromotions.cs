using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddContrastGoalPinsAndPromotions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HourGoalPins",
                columns: table => new
                {
                    GoalId = table.Column<int>(type: "integer", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HourGoalPins", x => x.GoalId);
                    table.ForeignKey(
                        name: "FK_HourGoalPins_Goals_GoalId",
                        column: x => x.GoalId,
                        principalTable: "Goals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpenQuestionPromotions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OpenQuestionId = table.Column<int>(type: "integer", nullable: false),
                    TodoItemId = table.Column<long>(type: "bigint", nullable: true),
                    RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlannedFor = table.Column<DateOnly>(type: "date", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReversedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    CreatedTitle = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: false),
                    CreatedNotes = table.Column<string>(type: "text", nullable: true),
                    CreatedPriority = table.Column<int>(type: "integer", nullable: false),
                    CreatedScope = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenQuestionPromotions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpenQuestionPromotions_OpenQuestions_OpenQuestionId",
                        column: x => x.OpenQuestionId,
                        principalTable: "OpenQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestionPromotions_OpenQuestionId",
                table: "OpenQuestionPromotions",
                column: "OpenQuestionId",
                unique: true,
                filter: "\"ReversedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestionPromotions_RequestId",
                table: "OpenQuestionPromotions",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestionPromotions_TodoItemId",
                table: "OpenQuestionPromotions",
                column: "TodoItemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HourGoalPins");

            migrationBuilder.DropTable(
                name: "OpenQuestionPromotions");
        }
    }
}
