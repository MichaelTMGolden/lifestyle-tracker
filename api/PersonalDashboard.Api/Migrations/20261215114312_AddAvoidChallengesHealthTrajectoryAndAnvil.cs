using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAvoidChallengesHealthTrajectoryAndAnvil : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "TodoItems",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "personal");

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
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "personal");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Challenges",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "do");

            migrationBuilder.AddColumn<bool>(
                name: "IsSlip",
                table: "ChallengeEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SongProjects",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "vault"),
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

            migrationBuilder.CreateIndex(
                name: "IX_SongProjects_InAnvil_Stage",
                table: "SongProjects",
                columns: new[] { "InAnvil", "Stage" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SongProjects");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "TodoItems");

            migrationBuilder.DropColumn(
                name: "BaselineHrvMs",
                table: "DashboardSettings");

            migrationBuilder.DropColumn(
                name: "BaselineRestingHr",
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

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "IsSlip",
                table: "ChallengeEntries");
        }
    }
}
