using Microsoft.EntityFrameworkCore;
using Npgsql;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.WorkBrief;

internal static class AgentLogNotifications
{
    // One session per listening machine, never one per agent. Leave room in
    // the database pool for reads and writes even if clients reconnect often.
    private static readonly SemaphoreSlim Slots = new(8);

    internal static async Task<IResult> StreamAsync(HttpContext context, AppDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || !await Slots.WaitAsync(0, ct))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        try
        {
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                await db.Database.ExecuteSqlRawAsync("LISTEN agent_log_changed", ct);
                var response = context.Response;
                response.ContentType = "text/event-stream";
                response.Headers.CacheControl = "private, no-store, no-transform";
                response.Headers["X-Accel-Buffering"] = "no";
                // Subscribe before the initial refresh so no commit can fall
                // between taking a snapshot and listening for changes.
                await response.WriteAsync("data: ready\n\n", ct);
                await response.Body.FlushAsync(ct);
                var started = System.Diagnostics.Stopwatch.StartNew();
                while (started.Elapsed < TimeSpan.FromMinutes(10))
                {
                    var changed = await connection.WaitAsync(TimeSpan.FromSeconds(20), ct);
                    await response.WriteAsync(changed ? "data: changed\n\n" : ": keepalive\n\n", ct);
                    await response.Body.FlushAsync(ct);
                }
                // Reconnect periodically to recheck the writer's credentials.
                return Results.Empty;
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            Slots.Release();
        }
    }
}
