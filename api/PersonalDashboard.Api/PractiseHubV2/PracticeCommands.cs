using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>The HTTP status and receipt for one command.</summary>
public sealed record CommandResult(int HttpStatus, CommandReceipt? Receipt, ProtocolError? Error = null);

/// <summary>
/// The one entry point for every typed practice command, used by the phone, the paired Hub
/// and both chat confirmation paths. Authorise first; then, inside one database transaction,
/// check the operation, preconditions and domain rules, write the records, the change rows and
/// the receipt. A replay with the same body returns the original receipt; a reused id with a
/// changed body is a conflict. Device timestamps never decide precedence: revisions do.
/// </summary>
public static partial class PracticeCommands
{
    static readonly Regex DevicePattern = new("^[A-Za-z0-9._:-]{1,80}$", RegexOptions.Compiled);

    /// <summary>Which scope a command writes; a pairing needs that scope granted.</summary>
    static string ScopeFor(string kind) => kind switch
    {
        "run.start" or "run.pivot" or "run.archive" or "step.complete" or "step.undo" or "book.checkpoint" => "writing_progress",
        "response.save" => "writing_progress",
        "session.save" or "session.correct" or "session.void" => "session_time",
        "plan.publish" or "focus.park" or "focus.resume" or "preference.set" or "preference.forget" => "coaching_summaries",
        "commitment.agree" or "commitment.revise" or "commitment.resolve" => "commitments",
        "candidate.send" or "candidate.decide" => "candidates",
        "song.save" or "song.archive" or "song.restore" => "songs",
        _ => "profile_summaries",
    };

    public static async Task<CommandResult> ExecuteAsync(AppDbContext db, PracticeAccess access, CommandEnvelope? env, DateTimeOffset now,
        CancellationToken ct = default)
    {
        if (env is null) return Problem(400, "bad_request", "Send one command.");
        if (env.ProtocolVersion != V2Protocol.Version)
            return Problem(426, "unsupported_version", "Update Practise Hub: this Dashboard speaks protocol version 2.");
        if (env.GrantVersion != access.GrantVersion)
            return Problem(409, "grant_changed", "Permissions changed. Refresh capabilities; pending work is kept.");
        if (!V2Protocol.CommandKinds.Contains(env.Kind))
            return Problem(422, "unsupported_command", $"Unknown command kind '{env.Kind}'.");
        if (!access.Allows(ScopeFor(env.Kind)))
            return Problem(403, "scope_not_granted", "This connection is not allowed to send that command.");

        var errors = new List<FieldError>();
        if (env.OperationId == Guid.Empty) errors.Add(new("operationId", "required", "Send a UUID operation id."));
        if (env.EntityId == Guid.Empty) errors.Add(new("entityId", "required", "Send a UUID entity id."));
        if (env.DeviceId is null || !DevicePattern.IsMatch(env.DeviceId)) errors.Add(new("deviceId", "format", "1-80 letters, digits or . _ : -"));
        if (env.ExpectedRevision < 0) errors.Add(new("expectedRevision", "range", "A create expects revision 0."));
        if (!TryDate(env.LocalDate, out var localDate)) errors.Add(new("localDate", "format", "Use YYYY-MM-DD."));
        if (!ValidZone(env.TimeZone)) errors.Add(new("timeZone", "iana", "Use an IANA time zone such as Europe/Dublin."));
        if (env.Payload.ValueKind != JsonValueKind.Object) errors.Add(new("payload", "required", "Send a typed payload object."));
        if (errors.Count > 0 && (env.OperationId == Guid.Empty || env.EntityId == Guid.Empty))
            return new(422, Receipt(env, now, Outcome.Rejected(errors)));

        var hash = BodyHash(env);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOwnerAsync(db, access.OwnerId, ct);

        var prior = await db.PracticeOperations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.OwnerId == access.OwnerId && o.OperationId == env.OperationId, ct);
        if (prior is not null) return Replay(prior, hash, env, now);

        Outcome outcome;
        if (errors.Count > 0) outcome = Outcome.Rejected(errors);
        else
        {
            var cmd = new Cmd(db, access, env, localDate, now, ct);
            try { outcome = await DispatchAsync(cmd); }
            catch (JsonException e) { outcome = Outcome.Reject("payload", "type", "Check the payload fields: " + e.Message); }
            catch (DbUpdateException)
            {
                // A concurrent request changed the same records first: answer from its receipt, or ask for a retry.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return await WinnerAsync(db, access, env, hash, now, ct)
                    ?? new(409, Receipt(env, now, Outcome.Conflicted("concurrent_change", null, null, env.Payload)));
            }
        }

        var receipt = Receipt(env, now, outcome);
        var op = new PracticeOperation
        {
            OwnerId = access.OwnerId, OperationId = env.OperationId, Kind = env.Kind, EntityId = env.EntityId, BodyHash = hash,
            Status = receipt.Status, HttpStatus = outcome.Http, ReceiptJson = JsonSerializer.Serialize(receipt, JsonSerializerOptions.Web),
            DeviceId = env.DeviceId, PairingId = access.PairingId, CreatedAt = now,
        };

        if (outcome.Http == 200)
        {
            db.PracticeOperations.Add(op);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return new(200, receipt);
            }
            catch (DbUpdateException)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return await WinnerAsync(db, access, env, hash, now, ct) ?? throw new InvalidOperationException("Practice command could not be saved.");
            }
        }

        // Rejected or conflicting: nothing the handler touched is kept; the receipt is durable.
        db.ChangeTracker.Clear();
        await tx.RollbackAsync(ct);
        db.PracticeOperations.Add(op);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return await WinnerAsync(db, access, env, hash, now, ct) ?? new(outcome.Http, receipt);
        }
        return new(outcome.Http, receipt);
    }

    /// <summary>A concurrent request with the same operation id committed first: answer from its receipt.</summary>
    static async Task<CommandResult?> WinnerAsync(AppDbContext db, PracticeAccess access, CommandEnvelope env, string hash, DateTimeOffset now, CancellationToken ct)
    {
        var winner = await db.PracticeOperations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.OwnerId == access.OwnerId && o.OperationId == env.OperationId, ct);
        return winner is null ? null : Replay(winner, hash, env, now);
    }

    static CommandResult Replay(PracticeOperation prior, string hash, CommandEnvelope env, DateTimeOffset now)
    {
        if (prior.BodyHash != hash)
            return new(409, Receipt(env, now, Outcome.Conflicted("operation_reused", null, null, env.Payload)));
        var original = JsonSerializer.Deserialize<CommandReceipt>(prior.ReceiptJson, JsonSerializerOptions.Web)!;
        return new(prior.HttpStatus, prior.HttpStatus == 200 ? original with { Status = V2Protocol.Status.Duplicate } : original);
    }

    static CommandResult Problem(int status, string error, string message) => new(status, null, new ProtocolError(error, message));

    static CommandReceipt Receipt(CommandEnvelope env, DateTimeOffset now, Outcome o) =>
        new(env.OperationId, o.EntityId ?? env.EntityId, o.Status, o.Revision, o.Changed, now, o.Completion, o.Session, o.Credit, o.Conflict,
            o.Errors is { Count: > 0 } ? o.Errors : null);

    /// <summary>Canonical body hash: the parsed envelope re-serialised compactly.</summary>
    internal static string BodyHash(CommandEnvelope env) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(env, JsonSerializerOptions.Web)));

    /// <summary>Serialise commands per owner so a race resolves to one winner.</summary>
    static async Task LockOwnerAsync(AppDbContext db, Guid owner, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        var key = BitConverter.ToInt64(owner.ToByteArray(), 0) ^ 0x5072616374697365; // "Practise"
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", ct);
    }

    internal static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    internal static bool ValidZone(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone) || zone.Length > 64) return false;
        if (zone == "UTC") return true;
        return TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _) && zone.Contains('/');
    }

    static Task<Outcome> DispatchAsync(Cmd c) => c.Env.Kind switch
    {
        "run.start" => RunStartAsync(c),
        "run.pivot" => RunPivotAsync(c),
        "run.archive" => RunArchiveAsync(c),
        "response.save" => ResponseSaveAsync(c),
        "step.complete" => StepCompleteAsync(c),
        "step.undo" => StepUndoAsync(c),
        "session.save" => SessionSaveAsync(c),
        "session.correct" => SessionCorrectAsync(c),
        "session.void" => SessionVoidAsync(c),
        "plan.publish" => PlanPublishAsync(c),
        "focus.park" => FocusParkAsync(c),
        "focus.resume" => FocusResumeAsync(c),
        "preference.set" => PreferenceSetAsync(c),
        "preference.forget" => PreferenceForgetAsync(c),
        "commitment.agree" => CommitmentAgreeAsync(c),
        "commitment.revise" => CommitmentReviseAsync(c),
        "commitment.resolve" => CommitmentResolveAsync(c),
        "book.checkpoint" => BookCheckpointAsync(c),
        "candidate.send" => CandidateSendAsync(c),
        "candidate.decide" => CandidateDecideAsync(c),
        "song.save" => SongSaveAsync(c),
        "song.archive" => SongArchiveAsync(c, archive: true),
        "song.restore" => SongArchiveAsync(c, archive: false),
        "evidence.publish" => EvidencePublishAsync(c, "evidence"),
        "profile.publish" => EvidencePublishAsync(c, "profile"),
        _ => Task.FromResult(Outcome.Reject("kind", "unsupported", "Unknown command.")),
    };

    /// <summary>One command being handled.</summary>
    internal sealed record Cmd(AppDbContext Db, PracticeAccess Access, CommandEnvelope Env, DateOnly LocalDate, DateTimeOffset Now, CancellationToken Ct)
    {
        public Guid Owner => Access.OwnerId;
        public Guid Id => Env.EntityId;
        public int Expected => Env.ExpectedRevision;

        public T? Payload<T>() where T : class => Env.Payload.Deserialize<T>(JsonSerializerOptions.Web);

        public void Emit(string scope, string kind, Guid id, int revision, object? data, bool removed = false) =>
            PracticeChangeFeed.Emit(Db, Owner, scope, kind, id, revision, data, Now, removed);

        public int? RelatedRevision(string kind, Guid id) =>
            Env.Related?.FirstOrDefault(r => r.Kind == kind && r.EntityId == id)?.Revision;

        /// <summary>The standard create/update precondition for a revisioned entity (null current = absent).</summary>
        public Outcome? CheckRevision(int? current, Func<object?>? currentView = null)
        {
            if (Expected == 0 && current is not null)
                return Outcome.Conflicted("already_exists", current, currentView?.Invoke(), Env.Payload);
            if (Expected > 0 && current is null) return Outcome.Reject("entityId", "not_found", "Nothing with this id to change.");
            if (current is not null && Expected != current)
                return Outcome.Conflicted("stale_revision", current, currentView?.Invoke(), Env.Payload);
            return null;
        }
    }

    /// <summary>A handler's result before it becomes a receipt.</summary>
    internal sealed class Outcome
    {
        public required string Status { get; init; }
        public int Http { get; init; } = 200;
        public Guid? EntityId { get; init; }
        public int? Revision { get; init; }
        public List<Guid> Changed { get; init; } = [];
        public CompletionReceipt? Completion { get; init; }
        public SessionReceipt? Session { get; init; }
        public CreditReceipt? Credit { get; init; }
        public ConflictReceipt? Conflict { get; init; }
        public List<FieldError>? Errors { get; init; }

        public static Outcome Applied(int revision, params Guid[] changed) =>
            new() { Status = V2Protocol.Status.Applied, Revision = revision, Changed = [.. changed] };

        public static Outcome Rejected(List<FieldError> errors) => new() { Status = V2Protocol.Status.Rejected, Http = 422, Errors = errors };

        public static Outcome Reject(string field, string rule, string message) => Rejected([new(field, rule, message)]);

        public static Outcome Conflicted(string reason, int? currentRevision, object? current, object? submitted) => new()
        {
            Status = V2Protocol.Status.Conflict, Http = 409, Revision = currentRevision,
            Conflict = new ConflictReceipt(reason, currentRevision, ToElement(current), ToElement(submitted)),
        };
    }

    internal static JsonElement? ToElement(object? value) => value switch
    {
        null => null,
        JsonElement e => e.Clone(),
        _ => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web),
    };

    internal static string Json(object value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    internal static T FromJson<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;

    static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);

    /// <summary>Collects field errors; empty means valid.</summary>
    internal sealed class Checks
    {
        public List<FieldError> Errors { get; } = [];
        public Checks Text(string field, string? value, int max, bool required = true)
        {
            if (required && Blank(value)) Errors.Add(new(field, "required", "Required."));
            else if (value is not null && value.Length > max) Errors.Add(new(field, "max_length", $"At most {max} characters."));
            return this;
        }
        public Checks OneOf(string field, string? value, params string[] allowed)
        {
            if (value is null || !allowed.Contains(value)) Errors.Add(new(field, "one_of", "One of: " + string.Join(", ", allowed) + "."));
            return this;
        }
        public Checks Range(string field, int? value, int min, int max, bool required = false)
        {
            if (value is null) { if (required) Errors.Add(new(field, "required", "Required.")); }
            else if (value < min || value > max) Errors.Add(new(field, "range", $"Between {min} and {max}."));
            return this;
        }
        public Checks Rule(bool ok, string field, string rule, string message)
        {
            if (!ok) Errors.Add(new(field, rule, message));
            return this;
        }
        public Outcome? Result() => Errors.Count == 0 ? null : Outcome.Rejected(Errors);
    }
}
