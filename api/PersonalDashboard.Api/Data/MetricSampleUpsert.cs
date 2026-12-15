using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Data;

/// <summary>
/// Idempotent batched upsert for incremental syncs (Garmin, Spotify, etc.).
/// Keyed on the unique index (DataSourceId, MetricKey, RecordedAt) — re-pulling
/// overlapping windows updates the existing row instead of double-counting.
/// </summary>
public static class MetricSampleUpsert
{
    private const int BatchSize = 200;

    public static async Task UpsertAsync(AppDbContext db, IEnumerable<MetricSample> samples)
    {
        // Deduplicate within the incoming payload so a single multi-row VALUES statement
        // never hits Postgres "ON CONFLICT DO UPDATE command cannot affect row a second time".
        var deduped = samples
            .GroupBy(s => (s.DataSourceId, s.MetricKey, UtcAt: s.RecordedAt.ToUniversalTime()))
            .Select(g => g.Last())
            .ToList();
        if (deduped.Count == 0) return;

        if (!db.Database.IsNpgsql())
        {
            foreach (var s in deduped)
            {
                var utc = s.RecordedAt.ToUniversalTime();
                var existing = await db.MetricSamples.FirstOrDefaultAsync(
                    m => m.DataSourceId == s.DataSourceId && m.MetricKey == s.MetricKey && m.RecordedAt == utc);
                if (existing is null)
                {
                    db.MetricSamples.Add(new MetricSample
                    {
                        DataSourceId = s.DataSourceId,
                        MetricKey = s.MetricKey,
                        RecordedAt = utc,
                        Value = s.Value,
                        Unit = s.Unit,
                    });
                }
                else
                {
                    existing.Value = s.Value;
                    existing.Unit = s.Unit;
                }
            }
            await db.SaveChangesAsync();
            return;
        }

        var hasAmbientTx = db.Database.CurrentTransaction is not null;
        await using var tx = hasAmbientTx ? null : await db.Database.BeginTransactionAsync();

        for (var offset = 0; offset < deduped.Count; offset += BatchSize)
        {
            var chunk = deduped.Skip(offset).Take(BatchSize).ToList();
            var sql = new StringBuilder(chunk.Count * 48 + 220);
            sql.Append("INSERT INTO \"MetricSamples\" (\"DataSourceId\", \"MetricKey\", \"RecordedAt\", \"Value\", \"Unit\") VALUES ");
            var parameters = new object[chunk.Count * 5];

            for (var i = 0; i < chunk.Count; i++)
            {
                if (i > 0) sql.Append(", ");
                var p = i * 5;
                sql.Append($"(@p{p}, @p{p + 1}, @p{p + 2}, @p{p + 3}, @p{p + 4})");
                var s = chunk[i];
                parameters[p] = new NpgsqlParameter($"p{p}", s.DataSourceId);
                parameters[p + 1] = new NpgsqlParameter($"p{p + 1}", s.MetricKey);
                parameters[p + 2] = new NpgsqlParameter($"p{p + 2}", s.RecordedAt.ToUniversalTime());
                parameters[p + 3] = new NpgsqlParameter($"p{p + 3}", s.Value);
                parameters[p + 4] = new NpgsqlParameter($"p{p + 4}", (object?)s.Unit ?? DBNull.Value);
            }

            sql.Append(" ON CONFLICT (\"DataSourceId\", \"MetricKey\", \"RecordedAt\") DO UPDATE SET \"Value\" = EXCLUDED.\"Value\", \"Unit\" = EXCLUDED.\"Unit\"");
            await db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters);
        }

        if (tx is not null) await tx.CommitAsync();
    }
}
