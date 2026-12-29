using System.Security.Cryptography;
using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.WorkBrief;

internal sealed record AgentLogEntry(Guid TaskId, string Title, string Agent, string Status, string? Ticket,
    DateTimeOffset OccurredAt, DateTimeOffset? StartedAt = null, string? Note = null, string? Actor = null);

internal sealed record AgentLogInput(Guid EventId, Guid TaskId, string Title, string Agent, string Status,
    string? Ticket, DateTimeOffset OccurredAt, string? Note = null, string? Actor = null);
internal sealed record AgentLogDay(DateOnly Day, List<AgentLogEntry> Tasks, List<AgentLogInput> Events, bool Truncated);
internal sealed record AgentLogWriteResult(int StatusCode, string? Error = null);

internal static class AgentLogStore
{
    internal const string IngestPath = "/api/ingest/agent-log";
    internal const string TodayPath = IngestPath + "/today";
    internal const int MaxBodyBytes = 8192;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Input(Guid EventId, Guid TaskId, string? Title, string? Agent, string? Status,
        string? Ticket, JsonElement OccurredAt, string? Note, string? Actor);

    internal static void MapIngest(WebApplication app)
    {
        app.MapPost(IngestPath, Ingest);
        app.MapGet(TodayPath, ReadToday);
    }

    internal static async Task<IResult> ReadToday(HttpRequest req, IConfiguration config, AppDbContext db,
        CancellationToken ct)
    {
        var response = req.HttpContext.Response;
        response.Headers.CacheControl = "private, no-store";
        if (!Authorized(req.Headers.Authorization.ToString(), config["AGENT_LOG_KEY_SHA256"]))
            return Results.Unauthorized();
        if (req.Headers.Accept.ToString() == "text/event-stream")
            return await AgentLogNotifications.StreamAsync(req.HttpContext, db, ct);

        // Hash the snapshot we actually send, including its Dublin date. A weak tag
        // lets compressed and uncompressed clients validate the same content.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(await TodayAsync(db, ct), Json);
        var tag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))}\"", isWeak: true);
        response.GetTypedHeaders().ETag = tag;
        if (req.GetTypedHeaders().IfNoneMatch?.Any(candidate =>
                candidate.Equals(EntityTagHeaderValue.Any) || candidate.Compare(tag, useStrongComparison: false)) == true)
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Text(bytes, "application/json; charset=utf-8");
    }

    internal static Task<int> RevisionAsync(AppDbContext db, CancellationToken ct) => db.AgentLogEvents.CountAsync(ct);

    internal static Task<List<AgentLogEntry>> LatestAsync(AppDbContext db, CancellationToken ct,
        DateTimeOffset? finishedSince = null, IReadOnlyCollection<string>? relevantTickets = null)
    {
        var tickets = relevantTickets?.ToArray() ?? [];
        var current = db.AgentLogTasks.AsNoTracking();
        if (finishedSince.HasValue)
            current = current.Where(e => e.Status == "started" || e.OccurredAt >= finishedSince.Value ||
                (e.Ticket != null && tickets.Contains(e.Ticket)));
        return Entries(current).ToListAsync(ct);
    }

    private static IQueryable<AgentLogEntry> Entries(IQueryable<AgentLogTask> tasks) =>
        tasks.OrderByDescending(t => t.OccurredAt).ThenBy(t => t.TaskId)
            .Select(t => new AgentLogEntry(t.TaskId, t.Title, t.Agent, t.Status, t.Ticket, t.OccurredAt,
                t.StartedAt, t.Note, t.Actor));

    internal static async Task<AgentLogDay> TodayAsync(AppDbContext db, CancellationToken ct)
    {
        const int maxTasks = 250, maxEvents = 500;
        var day = WorkBriefGenerator.Today;
        var since = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin);
        var until = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), WorkCalendar.Dublin);
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct) : null;
        var tasks = await Entries(db.AgentLogTasks.AsNoTracking().Where(t => t.Status == "started" ||
            (t.OccurredAt >= since && t.OccurredAt < until))).Take(maxTasks + 1).ToListAsync(ct);
        var events = await db.AgentLogEvents.AsNoTracking().Where(e => e.OccurredAt >= since && e.OccurredAt < until)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.EventId)
            .Select(e => new AgentLogInput(e.EventId, e.TaskId, e.Task.Title, e.Task.Agent, e.Status,
                e.Task.Ticket, e.OccurredAt, e.Note, e.Actor)).Take(maxEvents + 1).ToListAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        bool truncated = tasks.Count > maxTasks || events.Count > maxEvents;
        if (tasks.Count > maxTasks) tasks.RemoveAt(maxTasks);
        if (events.Count > maxEvents) events.RemoveAt(maxEvents);
        events.Reverse();
        return new(day, tasks, events, truncated);
    }

    internal static async Task<IResult> Ingest(HttpRequest request, IConfiguration config, AppDbContext db,
        CancellationToken ct)
    {
        request.HttpContext.Response.Headers.CacheControl = "private, no-store";
        if (!Authorized(request.Headers.Authorization.ToString(), config["AGENT_LOG_KEY_SHA256"]))
            return Results.Unauthorized();
        if (!request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (request.ContentLength > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var buffer = new byte[MaxBodyBytes + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (length > MaxBodyBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        Input? input;
        try { input = JsonSerializer.Deserialize<Input>(buffer.AsSpan(0, length), Json); }
        catch (JsonException) { return Results.BadRequest(new { error = "Invalid agent log event JSON." }); }

        if (input?.OccurredAt.ValueKind != JsonValueKind.String ||
            !Regex.IsMatch(input.OccurredAt.GetString()!, @"(?:Z|[+-]\d{2}:\d{2})\z") ||
            !input.OccurredAt.TryGetDateTimeOffset(out var when))
            return Results.BadRequest(new { error = "Include an ISO 8601 timestamp with UTC offset." });
        var result = await RecordAsync(db, new(input.EventId, input.TaskId, input.Title ?? "", input.Agent ?? "",
            input.Status ?? "", input.Ticket, when, input.Note, input.Actor), ct);
        return result.StatusCode == 204 ? Results.NoContent() : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
    }

    internal static async Task<AgentLogWriteResult> RecordAsync(AppDbContext db, AgentLogInput input, CancellationToken ct,
        bool requireOpen = false)
    {
        var title = input.Title?.Trim();
        var agent = input.Agent?.Trim();
        var actor = input.Actor?.Trim() ?? agent;
        var ticket = input.Ticket?.Trim().ToUpperInvariant();
        var note = input.Note?.Trim();
        if (string.IsNullOrEmpty(note)) note = null;
        if (input.EventId == Guid.Empty || input.TaskId == Guid.Empty || input.OccurredAt == default ||
            !ValidText(title, 160) || !ValidText(agent, 60) || !ValidText(actor, 60) ||
            input.Status is not ("started" or "update" or "finished") || (note != null && !ValidText(note, 300)) ||
            (ticket != null && (ticket.Length > 48 || !Regex.IsMatch(ticket, @"\A[A-Z][A-Z0-9_]*-[1-9][0-9]*\z"))))
            return new(400, "Provide valid task details, a timestamp, and started, update or finished status. Handoff notes can contain up to 300 characters on one line.");
        // PostgreSQL timestamps have microsecond precision. Compare replayed values at storage precision.
        var utc = new DateTimeOffset(input.OccurredAt.UtcTicks - input.OccurredAt.UtcTicks % 10, TimeSpan.Zero);
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520915)", ct);
        // A chat can reuse its DbContext across actions. Read through the transaction
        // lock even if EF still tracks a task that another writer has since finished.
        var task = db.AgentLogTasks.Local.FirstOrDefault(t => t.TaskId == input.TaskId);
        if (task != null) await db.Entry(task).ReloadAsync(ct);
        else task = await db.AgentLogTasks.SingleOrDefaultAsync(t => t.TaskId == input.TaskId, ct);
        if (task != null && (task.Title != title || task.Agent != agent || task.Ticket != ticket))
            return new(409, "The task ID already belongs to different task details.");
        var replay = await db.AgentLogEvents.AsNoTracking().SingleOrDefaultAsync(e => e.EventId == input.EventId, ct);
        if (replay != null)
            return replay.TaskId == input.TaskId && replay.Status == input.Status && replay.OccurredAt == utc &&
                replay.Note == note && replay.Actor == actor ? new(204) : new(409, "The event ID already belongs to another event.");
        if (requireOpen && task?.Status != "started")
            return new(409, "This task is no longer open. Check the current agent log.");
        var history = db.AgentLogEvents.AsNoTracking().Where(e => e.TaskId == input.TaskId);
        if (input.Status != "update" && await history.AnyAsync(e => e.Status == input.Status, ct))
            return new(409, "This task already has that status event. Retry using the original event ID.");
        if (task == null)
        {
            task = new() { TaskId = input.TaskId, Title = title!, Agent = agent!, Ticket = ticket };
            db.AgentLogTasks.Add(task);
        }
        db.AgentLogEvents.Add(new AgentLogEvent { EventId = input.EventId, Task = task, TaskId = input.TaskId,
            Actor = actor!, Status = input.Status, Note = note, OccurredAt = utc });
        // Both saves are in the same transaction. Use event timestamps so an offline writer
        // can replay its queue in any order, including a start delivered after the finish.
        await db.SaveChangesAsync(ct);
        var ordered = history.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Status == "update")
            .ThenByDescending(e => e.EventId);
        var latest = await history.FirstOrDefaultAsync(e => e.Status == "finished", ct) ?? await ordered.FirstAsync(ct);
        task.Status = latest.Status == "finished" ? "finished" : "started";
        task.OccurredAt = latest.OccurredAt;
        if (input.Status == "started") task.StartedAt = utc;
        var handoff = latest.Note != null ? latest :
            await ordered.FirstOrDefaultAsync(e => e.Note != null && e.OccurredAt <= latest.OccurredAt, ct);
        task.Note = handoff?.Note;
        task.Actor = handoff?.Actor ?? latest.Actor;
        await db.SaveChangesAsync(ct);
        // PostgreSQL sends the notification only after the enclosing transaction commits.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("NOTIFY agent_log_changed", ct);
        if (tx != null) await tx.CommitAsync(ct);
        return new(204);
    }

    private static bool ValidText(string? value, int limit) =>
        value is { Length: > 0 } && value.Length <= limit && !value.Any(char.IsControl);

    internal static bool Authorized(string authorization, string? configuredDigests)
    {
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || authorization.Length <= 7 ||
            string.IsNullOrWhiteSpace(configuredDigests)) return false;
        var digests = configuredDigests.Split(',', StringSplitOptions.TrimEntries);
        if (digests.Length > 32 || digests.Any(d => d.Length != 64 || !d.All(char.IsAsciiHexDigit))) return false;
        var offered = SHA256.HashData(Encoding.UTF8.GetBytes(authorization[7..]));
        var accepted = false;
        foreach (var digest in digests)
            accepted |= CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest), offered);
        return accepted;
    }
}
