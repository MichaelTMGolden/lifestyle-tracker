using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class PreservePromotionUndoState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CreatedSortOrder",
                table: "OpenQuestionPromotions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PreviousOwnerAckAt",
                table: "OpenQuestionPromotions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousOwnerAckNote",
                table: "OpenQuestionPromotions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "PreviousSnoozedUntil",
                table: "OpenQuestionPromotions",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreatedSortOrder",
                table: "OpenQuestionPromotions");

            migrationBuilder.DropColumn(
                name: "PreviousOwnerAckAt",
                table: "OpenQuestionPromotions");

            migrationBuilder.DropColumn(
                name: "PreviousOwnerAckNote",
                table: "OpenQuestionPromotions");

            migrationBuilder.DropColumn(
                name: "PreviousSnoozedUntil",
                table: "OpenQuestionPromotions");
        }
    }
}
