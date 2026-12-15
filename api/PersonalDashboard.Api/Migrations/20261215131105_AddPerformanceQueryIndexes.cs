using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPerformanceQueryIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_TodoItems_CompletedAt",
                table: "TodoItems",
                column: "CompletedAt",
                filter: "\"CompletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PractiseSessions_Instrument_RecordedAt",
                table: "PractiseSessions",
                columns: new[] { "Instrument", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_HabitLogs_Date",
                table: "HabitLogs",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_AppliedRequests_AppliedAt",
                table: "AppliedRequests",
                column: "AppliedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Alerts_Status_ForDate",
                table: "Alerts",
                columns: new[] { "Status", "ForDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TodoItems_CompletedAt",
                table: "TodoItems");

            migrationBuilder.DropIndex(
                name: "IX_PractiseSessions_Instrument_RecordedAt",
                table: "PractiseSessions");

            migrationBuilder.DropIndex(
                name: "IX_HabitLogs_Date",
                table: "HabitLogs");

            migrationBuilder.DropIndex(
                name: "IX_AppliedRequests_AppliedAt",
                table: "AppliedRequests");

            migrationBuilder.DropIndex(
                name: "IX_Alerts_Status_ForDate",
                table: "Alerts");
        }
    }
}
