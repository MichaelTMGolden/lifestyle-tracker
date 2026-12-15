using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenQuestionJudgmentFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AttentionType",
                table: "OpenQuestions",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "reply");

            migrationBuilder.AddColumn<int>(
                name: "EstimatedMinutes",
                table: "OpenQuestions",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<string>(
                name: "Importance",
                table: "OpenQuestions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "normal");

            migrationBuilder.AddColumn<string>(
                name: "WhyMine",
                table: "OpenQuestions",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AttentionType",
                table: "OpenQuestions");

            migrationBuilder.DropColumn(
                name: "EstimatedMinutes",
                table: "OpenQuestions");

            migrationBuilder.DropColumn(
                name: "Importance",
                table: "OpenQuestions");

            migrationBuilder.DropColumn(
                name: "WhyMine",
                table: "OpenQuestions");
        }
    }
}
