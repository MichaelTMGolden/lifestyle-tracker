using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenQuestionFeedbackLearning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OpenQuestionFeedbacks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuestionId = table.Column<int>(type: "integer", nullable: true),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Provider = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    ChannelName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    SenderName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    RecipientRole = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    OriginalTitle = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    PatternSummary = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    ResolutionChannel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenQuestionFeedbacks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestionFeedbacks_Active_CreatedAt",
                table: "OpenQuestionFeedbacks",
                columns: new[] { "Active", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OpenQuestionFeedbacks");
        }
    }
}
