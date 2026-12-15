using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalDashboard.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddOpenQuestionsLedgerAndWhatsAppBuffer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OpenQuestions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    QuestionKey = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Provider = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "work"),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "question"),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "open"),
                    ChannelName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    ThreadId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    MessageId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    SenderName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SenderId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    Title = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    Summary = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: false),
                    Quote = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    SourceUrl = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    PriorityChannel = table.Column<bool>(type: "boolean", nullable: false),
                    AskedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OwnerAckAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OwnerAckNote = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    SnoozedUntil = table.Column<DateOnly>(type: "date", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolutionReason = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    ReplyUrl = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenQuestions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QuestionSyncCursors",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    WatermarkUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CursorToken = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastFullSweepAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastDeltaCount = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionSyncCursors", x => x.Provider);
                });

            migrationBuilder.CreateTable(
                name: "WhatsAppBufferedMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExternalId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    ChatJid = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    ChatName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SenderJid = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SenderName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    IsFromMe = table.Column<bool>(type: "boolean", nullable: false),
                    IsGroup = table.Column<bool>(type: "boolean", nullable: false),
                    QuotedMessageId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    Text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Processed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WhatsAppBufferedMessages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestions_Provider_ThreadId",
                table: "OpenQuestions",
                columns: new[] { "Provider", "ThreadId" });

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestions_QuestionKey",
                table: "OpenQuestions",
                column: "QuestionKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpenQuestions_Status_AskedAt",
                table: "OpenQuestions",
                columns: new[] { "Status", "AskedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppBufferedMessages_ChatJid_SentAt",
                table: "WhatsAppBufferedMessages",
                columns: new[] { "ChatJid", "SentAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppBufferedMessages_ExternalId",
                table: "WhatsAppBufferedMessages",
                column: "ExternalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WhatsAppBufferedMessages_Processed_SentAt",
                table: "WhatsAppBufferedMessages",
                columns: new[] { "Processed", "SentAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OpenQuestions");

            migrationBuilder.DropTable(
                name: "QuestionSyncCursors");

            migrationBuilder.DropTable(
                name: "WhatsAppBufferedMessages");
        }
    }
}
