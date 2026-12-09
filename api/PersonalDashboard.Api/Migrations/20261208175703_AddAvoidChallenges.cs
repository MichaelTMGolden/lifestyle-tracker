using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddAvoidChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Challenges",
                type: "text",
                nullable: false,
                defaultValue: "do");

            migrationBuilder.AddColumn<bool>(
                name: "IsSlip",
                table: "ChallengeEntries",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Challenges");

            migrationBuilder.DropColumn(
                name: "IsSlip",
                table: "ChallengeEntries");
        }
    }
}
