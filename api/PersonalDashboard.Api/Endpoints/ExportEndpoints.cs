using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Endpoints;

/// <summary>
/// "Download my data": a complete JSON copy of every table, so the data never
/// depends on this app (or Render) to be readable.
///
/// It is driven by the EF model, not a hand-kept list, so a table added later is
/// exported automatically. Each row is Postgres's own <c>row_to_json</c> of the
/// table row, so every column is included, shadow properties too, with no DTO
/// to forget a field. Table names come from the EF model, never from the request.
/// Credentials and the short-lived chat audit are excluded from the user data export.
/// </summary>
public static class ExportEndpoints
{
    public const int FormatVersion = 1;

    static readonly HashSet<Type> Excluded = [
        typeof(AppSecret), typeof(WorkBriefConnection), typeof(ChatAuditRow), typeof(ChatReviewState),
        typeof(OpenQuestion), typeof(QuestionSyncCursor), typeof(WhatsAppBufferedMessage), typeof(OpenQuestionFeedback),
        // Undo snapshots retain private provider details, including earlier owner notes.
        typeof(OpenQuestionPromotion)
    ];

    public static void MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/export", async (AppDbContext db, HttpContext ctx) =>
        {
            // This app also supports a password-free mode. Work feedback belongs to the signed-in dashboard.
            var tables = ExportTables(db, includeWorkNotes: !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("APP_PASSWORD")));
            ctx.Response.Headers.CacheControl = "private, no-store";
            var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"dashboard-export-{stamp}.json\"";

            await using var json = new Utf8JsonWriter(ctx.Response.Body, new JsonWriterOptions { Indented = false });
            await WriteExportAsync(db, tables, json, ctx.RequestAborted);
        });
    }

    /// <summary>Every mapped table except the excluded ones, in a stable order.</summary>
    public static IReadOnlyList<string> ExportTables(AppDbContext db, bool includeWorkNotes = true) =>
        db.Model.GetEntityTypes()
            .Where(t => !t.IsOwned() && !Excluded.Contains(t.ClrType) && (includeWorkNotes || t.ClrType != typeof(WorkBriefNote)))
            .Select(t => t.GetTableName())
            .OfType<string>()
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    public static async Task WriteExportAsync(AppDbContext db, IReadOnlyList<string> tables, Utf8JsonWriter json, CancellationToken ct)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);

        // One read-only REPEATABLE READ transaction: every table is read from the
        // same snapshot, so an edit made mid-download (e.g. deleting a habit after
        // its logs were written) can't leave the file internally inconsistent.
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        await using (var ro = conn.CreateCommand())
        {
            ro.Transaction = tx;
            ro.CommandText = "SET TRANSACTION READ ONLY";
            await ro.ExecuteNonQueryAsync(ct);
        }

        string? lastMigration;
        await using (var mig = conn.CreateCommand())
        {
            mig.Transaction = tx;
            mig.CommandText = "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1";
            lastMigration = await mig.ExecuteScalarAsync(ct) as string;
        }
        var counts = new Dictionary<string, long>();

        json.WriteStartObject();
        json.WriteNumber("formatVersion", FormatVersion);
        json.WriteString("exportedAt", DateTimeOffset.UtcNow);
        json.WriteString("schemaMigration", lastMigration);
        json.WriteStartObject("tables");
        foreach (var table in tables)
        {
            json.WritePropertyName(table);
            json.WriteStartArray();
            long n = 0;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"SELECT row_to_json(t)::text FROM {Quote(table)} t";
                await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    json.WriteRawValue(reader.GetString(0), skipInputValidation: true);
                    if (++n % 500 == 0) await json.FlushAsync(ct);
                }
            }
            json.WriteEndArray();
            counts[table] = n;
            await json.FlushAsync(ct);
        }
        json.WriteEndObject();

        // Counts last, so the file says what it holds and a reader can check it.
        json.WriteStartObject("rowCounts");
        foreach (var (table, n) in counts) json.WriteNumber(table, n);
        json.WriteEndObject();
        json.WriteEndObject();
        await json.FlushAsync(ct);
        await tx.CommitAsync(ct);
    }

    static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
