using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Contracts.PractiseHubV2;
using PersonalDashboard.Api.PractiseHubV2;

namespace PersonalDashboard.Api.AssistantChat;

/// <summary>
/// An explicit writing-challenge completion is not a generic minute log. It completes the
/// current step of the active Practise Hub run through the same command handler the phone
/// and Hub buttons use (step.complete), whichever confirmation path the owner takes.
/// </summary>
public sealed partial class ChatActions
{
    internal const string ChallengeStep = "propose_complete_challenge_step";
    internal const string ChatDeviceId = "dashboard-chat";
    // Properties, not fields: ToolDefinitions in another partial file reads them during static init.
    static string[] ChallengeModes => ["typed", "paper", "obsidian", "listening"];

    internal sealed record ChallengeIntent(string? Mode, int? Minutes, int? RequestedDay = null);
    sealed record ChallengeTarget(Guid RunId, string Purpose, string ProgrammeId, string RunKind, Guid StepId, int StepRevision, int Generation, int Position, int Total, string Area, int StepMinutes, string PromptRef);

    internal static object ChallengeStepDefinition => Tool(ChallengeStep,
        "Preview completing the current step of the owner's active writing challenge. Use only when the owner explicitly says they finished or did today's challenge, prompt or step; " +
        "a general writing log is propose_log_minutes. mode is how they did it.", new {
            mode = new { type = "string", @enum = ChallengeModes },
            minutes = new { type = new[] { "integer", "null" }, description = "Minutes the owner reported, or null when they did not say." }
        }, "mode", "minutes");

    /// <summary>
    /// Recognises a literal, first-person challenge completion such as "I finished today's writing
    /// challenge on paper" or "mark my challenge step done". It must name the challenge (or its
    /// prompt/step) and a completion; anything else falls through to the usual routing.
    /// </summary>
    internal static ChallengeIntent? ParseChallenge(string text)
    {
        text = Regex.Replace(text.Trim(), @"\s+", " ");
        if (text.Length is 0 or > 240 || text.Any(char.IsControl) || text.Contains('?')) return null;
        text = Regex.Replace(text.TrimEnd('.', '!').Trim(), @"\A(?:please,? )|,? please\z", "", Options);
        if (Regex.IsMatch(text, @"\b(?:if|unless|maybe|yesterday|tomorrow|later|not|didn['’]t|haven['’]t|undo|start|new|next|skip|pause|archive)\b", Options))
            return null;
        const string subject = @"(?:(?:today['’]s|my|the|this) )?(?:(?:writing|songwriting|lyric) )?(?:challenge(?: (?:day|step|prompt)(?: (?<day>[0-9]{1,2}))?)?|challenge|prompt for today|today['’]s prompt)";
        const string how = @"(?: (?:on paper|in obsidian|typed(?: it)?(?: up)?|by typing|as a listening day|by listening))?";
        const string spent = @"(?: (?:in|for) " + Amount + ")?";
        var m = Full(text, @"I (?:just )?(?:finished|completed|did|done) " + subject + how + spent + how + @"(?: today)?");
        if (!m.Success) m = Full(text, @"I (?:just )?(?:spent|did) " + Amount + @" (?:on|of|for) " + subject + how + @"(?: today)?");
        if (!m.Success) m = Full(text, @"(?:mark|tick) (?:off )?" + subject + @"(?: as)? (?:done|complete|completed|finished)" + how + spent);
        if (!m.Success) m = Full(text, @"(?:complete|finish) " + subject + how + spent);
        if (!m.Success) m = Full(text, subject + @" (?:is )?(?:done|complete|completed|finished)" + how + spent);
        if (!m.Success) return null;
        string? mode = Regex.IsMatch(text, @"\bon paper\b", Options) ? "paper"
            : Regex.IsMatch(text, @"\bin obsidian\b", Options) ? "obsidian"
            : Regex.IsMatch(text, @"\b(?:typed|by typing)\b", Options) ? "typed"
            : Regex.IsMatch(text, @"\b(?:listening day|by listening)\b", Options) ? "listening" : null;
        int? minutes = m.Groups["minutes"].Success ? Minutes(m.Groups["minutes"].Value) : null;
        if (minutes is < 1 or > 1440) return null;
        int? requestedDay = m.Groups["day"].Success && int.TryParse(m.Groups["day"].Value, out var d) ? d : null;
        return new(mode, minutes, requestedDay);
    }

    internal static bool IsWritingProgressQuestion(string text)
    {
        text = Regex.Replace(text.Trim(), @"\s+", " ");
        if (text.Length is 0 or > 200 || text.Any(char.IsControl)) return false;
        return Regex.IsMatch(text,
            @"\A(?:please )?(?:where am i up to (?:in|with|on) (?:my )?(?:ghostie )?(?:writing|songwriting)(?: challenge)?|show (?:me )?(?:my )?(?:ghostie )?writing (?:challenge|progress)|what(?:['’]s| is) my (?:current |next )?(?:ghostie )?writing (?:challenge|step|prompt)(?: today)?)[.!?]?\z",
            Options);
    }

    async Task<List<ChallengeTarget>> CandidateChallengeStepsAsync(Guid owner, CancellationToken ct)
    {
        var runs = await db.PracticeRuns.AsNoTracking()
            .Where(r => r.OwnerId == owner && r.State == "active")
            .OrderBy(r => r.RunKind != "programme").ThenBy(r => r.CreatedAt)
            .ToListAsync(ct);
        if (runs.Count == 0) return [];
        var runIds = runs.Select(r => r.Id).ToList();
        var allSteps = await db.PracticeStepSnapshots.AsNoTracking()
            .Where(s => runIds.Contains(s.RunId) && s.State != "superseded")
            .ToListAsync(ct);
        var targets = new List<ChallengeTarget>();
        foreach (var run in runs)
        {
            var steps = allSteps.Where(s => s.RunId == run.Id).ToList();
            var step = steps.Where(s => s.State == "open").OrderBy(s => s.Position).FirstOrDefault();
            if (step is not null)
                targets.Add(new(run.Id, run.Purpose, run.ProgrammeId, run.RunKind, step.StepId, step.Revision, step.Generation, step.Position, steps.Count, step.Area, step.Minutes, step.PromptRef));
        }
        return targets;
    }

    internal async Task<ChatReply> ReadWritingStatusAsync(ClientClock clock, CancellationToken ct)
    {
        var owner = (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId;
        var runs = await db.PracticeRuns.AsNoTracking()
            .Where(r => r.OwnerId == owner && r.State == "active")
            .OrderBy(r => r.RunKind != "programme").ThenBy(r => r.CreatedAt)
            .ToListAsync(ct);
        var history = await PracticeWritingHistory.BuildAsync(db, owner, clock.Today, ct);
        if (runs.Count == 0)
            return new($"No writing challenge is active right now. History: {history.Summary.Headline}.");

        var primary = runs[0];
        var steps = await db.PracticeStepSnapshots.AsNoTracking()
            .Where(s => s.RunId == primary.Id && s.State != "superseded")
            .OrderBy(s => s.Position)
            .ToListAsync(ct);
        var done = steps.Count(s => s.State == "completed");
        var next = steps.FirstOrDefault(s => s.State == "open");
        var nextTitle = next is null ? null : (WritingCatalogue.FindStep(next.PromptRef)?.Title ?? next.PromptRef);
        var stepLine = next is null
            ? $"All {steps.Count} steps in {primary.Purpose} are complete."
            : $"You’ve finished {done} of {steps.Count} days in {primary.Purpose}. Day {next.Position + 1} of {steps.Count} is next: {nextTitle} ({next.Minutes} min).";
        return new($"{stepLine} Record: {history.Summary.Headline} ({history.Summary.CreditedMinutes} min credited).");
    }

    static Guid Derived(Guid operation, byte n)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData([.. operation.ToByteArray(), n]);
        return new Guid(bytes.AsSpan(0, 16));
    }

    static string ChatZone(ClientClock clock) =>
        clock.DeviceZone is { } z && PracticeCommands.ValidZone(z.Id) ? z.Id : "Etc/UTC";

    /// <summary>Both chat paths end here: the same step.complete command the buttons send.</summary>
    async Task<CommandResult> CompleteStepAsync(Guid operationId, ChallengeTarget t, string mode, int? minutes, ClientClock clock, CancellationToken ct)
    {
        var access = await PracticeOwner.OwnerAccessAsync(db, ct);
        // A repeated chat request or confirm returns the stored receipt rather than a second effect.
        if (await db.PracticeOperations.AsNoTracking().FirstOrDefaultAsync(o => o.OwnerId == access.OwnerId && o.OperationId == operationId, ct) is { } done)
        {
            var stored = JsonSerializer.Deserialize<CommandReceipt>(done.ReceiptJson, JsonSerializerOptions.Web)!;
            return new CommandResult(done.HttpStatus, stored.Status == V2Protocol.Status.Applied ? stored with { Status = V2Protocol.Status.Duplicate } : stored, null);
        }
        var session = minutes is int m ? new SessionContribution(Derived(operationId, 1), Derived(operationId, 2), m * 60, false) : null;
        var payload = new StepCompletePayload(t.RunId, t.StepId, t.StepRevision, t.Generation, mode, null, session);
        var env = new CommandEnvelope(operationId, ChatDeviceId, V2Protocol.Version, access.GrantVersion, "step.complete", operationId, 0,
            new DateTimeOffset(clock.UtcNow, TimeSpan.Zero), clock.Today.ToString("yyyy-MM-dd"), ChatZone(clock),
            JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web), null);
        return await PracticeCommands.ExecuteAsync(db, access, env, new DateTimeOffset(clock.UtcNow, TimeSpan.Zero), ct);
    }

    static string Describe(CommandResult r, ChallengeTarget t) => r.Receipt?.Status switch
    {
        V2Protocol.Status.Applied => $"Marked step {t.Position + 1} of {t.Total} done in your writing challenge." +
            (r.Receipt.Credit is { } c
                ? $" {c.Allocations.Sum(a => a.CreditedMinutes)} min credited." + (c.Reasons.Count > 0 ? $" Not fully credited: {string.Join(", ", c.Reasons)}." : "")
                : ""),
        V2Protocol.Status.Duplicate => "That challenge step was already marked done.",
        V2Protocol.Status.Conflict => "That challenge step changed since this was prepared. Open Ghostie Writing to see the current step.",
        _ => r.Error?.Message ?? r.Receipt?.Errors?.FirstOrDefault()?.Message ?? "That challenge step couldn’t be saved.",
    };

    /// <summary>A literal challenge completion on this turn, applied at once (the request ID is the operation ID).</summary>
    internal async Task<ChatReply> CompleteChallengeAsync(ChallengeIntent intent, Guid requestId, ClientClock clock, CancellationToken ct)
    {
        var owner = (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId;
        var candidates = await CandidateChallengeStepsAsync(owner, ct);
        if (candidates.Count == 0)
            return new("There’s no active writing challenge step to mark done. To log general writing time, say “log 10 minutes of writing”.");
        if (candidates.Count > 1)
        {
            var options = string.Join("; ", candidates.Select((c, i) => $"{i + 1}) {c.Purpose} — step {c.Position + 1} of {c.Total} ({WritingCatalogue.FindStep(c.PromptRef)?.Title ?? c.PromptRef}, {c.StepMinutes} min)"));
            return new($"More than one writing exercise is open, so nothing was changed: {options}. Open Ghostie Writing to complete the exact step.");
        }
        var target = candidates[0];
        if (intent.RequestedDay is int d && d != target.Position + 1)
            return new($"Step {target.Position + 1} of {target.Total} is the current open step in {target.Purpose} (you named day {d}), so nothing was changed. Open Ghostie Writing or confirm step {target.Position + 1}.");
        if (intent.Mode is null)
            return new($"Step {target.Position + 1} of {target.Total} is next. How did you do it: typed, on paper, in Obsidian, or as a listening day? Say, for example, “I finished today’s challenge on paper”.");
        var result = await CompleteStepAsync(requestId, target, intent.Mode, intent.Minutes, clock, ct);
        var applied = result.Receipt?.Status is V2Protocol.Status.Applied or V2Protocol.Status.Duplicate;
        return new(Describe(result, target), AppliedKind: applied ? ChallengeStep : null);
    }

    async Task<ChatActionPreview> ProposeChallengeStepAsync(Proposal proposal, JsonElement input, CancellationToken ct)
    {
        var mode = ReadText(input, "mode", 16);
        if (!ChallengeModes.Contains(mode)) throw new ChatException("Choose typed, paper, obsidian or listening.", 422);
        int? minutes = null;
        if (input.TryGetProperty("minutes", out var value) && value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetInt32(out var m) || m is < 1 or > 1440) throw new ChatException("Choose 1 to 1,440 minutes.", 422);
            minutes = m;
        }
        var owner = (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId;
        var candidates = await CandidateChallengeStepsAsync(owner, ct);
        if (candidates.Count == 0) throw new ChatException("There’s no active writing challenge step to mark done.", 422);
        if (candidates.Count > 1)
        {
            var options = string.Join("; ", candidates.Select(c => $"{c.Purpose} (step {c.Position + 1} of {c.Total})"));
            throw new ChatException($"More than one writing exercise is open ({options}). Open Ghostie Writing to choose which step to complete.", 409);
        }
        var t = candidates[0];
        var step = new ChallengeStepChoice(t.RunId, t.StepId, t.StepRevision, t.Generation, t.Position, t.Total, t.Area, t.StepMinutes, mode, minutes);
        return Preview(proposal with { Challenge = step }, $"Mark challenge step {t.Position + 1} of {t.Total} done",
            [$"{mode} · {(minutes is int mm ? $"{mm} min reported" : "no time reported")}"], "Mark done");
    }

    sealed record ChallengeStepChoice(Guid RunId, Guid StepId, int StepRevision, int Generation, int Position, int Total, string Area, int StepMinutes,
        string Mode, int? Minutes);

    async Task<IResult> ConfirmChallengeStepAsync(Proposal p, ClientClock clock, CancellationToken ct)
    {
        var c = p.Challenge ?? throw new ChatException("This preview is no longer valid. Ask for a new one.", 409);
        var target = new ChallengeTarget(c.RunId, "", "", "programme", c.StepId, c.StepRevision, c.Generation, c.Position, c.Total, c.Area, c.StepMinutes, "");
        var result = await CompleteStepAsync(p.Id, target, c.Mode, c.Minutes, clock, ct);
        return result.Receipt?.Status is V2Protocol.Status.Applied or V2Protocol.Status.Duplicate
            ? Results.Ok(new { message = Describe(result, target) })
            : Results.Json(new { error = Describe(result, target) }, statusCode: result.HttpStatus is >= 400 ? result.HttpStatus : 409);
    }
}
