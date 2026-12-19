using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.PersonalInbox;
using PersonalDashboard.Api.Schedule;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

public sealed record ChatActionPreview(string Token, string Title, string[] Details, string ConfirmLabel, string Kind)
{
    // Only the server's resolved habit can establish the unit for a shorthand request.
    internal bool TracksTime { get; init; }
}
public sealed record ConfirmChatAction(string Token, int[]? Selected = null);

public static class ChatActionEndpoints
{
    public static void MapChatActionConfirmation(this RouteGroupBuilder group)
    {
        group.MapPost("/actions/confirm", async (ConfirmChatAction body, HttpRequest req, ChatActions actions, ChatAudit audit, CancellationToken ct) =>
        {
            try
            {
                var result = await actions.ConfirmAsync(body.Token, ClientClock.From(req), ct, body.Selected);
                await audit.ConfirmAsync(body.Token, result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 });
                return result;
            }
            catch (ChatException ex)
            {
                await audit.ConfirmAsync(body.Token, false);
                return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
            }
        }).WithMetadata(new RequestSizeLimitAttribute(96_000));
    }
}

public sealed partial class ChatActions(AppDbContext db, IDataProtectionProvider protection, IConfiguration? config = null,
    GmailInbox? personalGmail = null)
{
    const string Todo = "propose_add_todo", Log = "propose_log_minutes", Lighten = "propose_lighten_today";
    const string Remember = "propose_remember_feedback";
    readonly IDataProtector tokens = protection.CreateProtector("dashboard-assistant.action-preview.v1");
    public static bool Supports(string name) => name is Todo or Log or Lighten or Remember or AgentActivity or ChatOpenQuestions.TriageActionName or ChallengeStep;

    public static readonly object[] ToolDefinitions = [
        AgentActivityDefinition,
        ChatOpenQuestions.TriageActionDefinition,
        ChallengeStepDefinition,
        Tool(Todo, "Preview adding one general life/admin to-do to the unscheduled Plan Inbox.", new {
            title = new { type = "string", description = "The to-do title requested by the user." }
        }, "title"),
        Tool(Log, "Preview logging completed minutes today for one existing habit. Use its name as stated by the user.", new {
            habit = new { type = "string" }, minutes = new { type = "integer" }
        }, "habit", "minutes"),
        Tool(Lighten, "Preview moving flexible tasks to tomorrow and replacing upcoming optional training/music with recovery time today.", new { }),
        Tool(Remember, "Preview remembering a preference only when the user explicitly asks to save it for future suggestions.", new {
            text = new { type = "string", description = "The user's standing preference, up to 500 characters." }
        }, "text")
    ];

    internal static object Tool(string name, string description, object properties, params string[] required) => new {
        type = "function",
        function = new { name, description, strict = true, parameters = new { type = "object", properties, required, additionalProperties = false } }
    };

    sealed record TaskChoice(long Id, string Title, DateOnly? Day = null);
    sealed record BlockChoice(int Id, string Activity, int Start, int? Duration, DateOnly? Day = null);
    sealed record Proposal(Guid Id, string Tool, DateOnly Day, DateTime CreatedUtc, string? Title = null,
        int HabitId = 0, int Minutes = 0, int? GoalId = null, TaskChoice[]? Tasks = null, BlockChoice[]? Blocks = null,
        AgentChange? AgentChange = null, LightWindow? LightWindow = null, ArchivePlan? Archive = null,
        Guid? ConversationId = null, QuestionTriagePlan? QuestionTriage = null, ChallengeStepChoice? Challenge = null);

    public async Task<ChatActionPreview> ProposeAsync(string tool, JsonElement input, ClientClock clock, CancellationToken ct,
        Guid? requestId = null, Guid? conversationId = null)
    {
        if (input.ValueKind != JsonValueKind.Object || !Supports(tool))
            throw new ChatException("This chat action is unavailable.", 422);
        var proposal = new Proposal(requestId ?? Guid.NewGuid(), tool, clock.Today, clock.UtcNow);
        switch (tool)
        {
            case AgentActivity:
                return await ProposeAgentChangeAsync(proposal, input, ct);
            case ChatOpenQuestions.TriageActionName:
                return await ProposeQuestionTriageAsync(proposal, input, clock, ct);
            case ChallengeStep:
                return await ProposeChallengeStepAsync(proposal, input, ct);
            case Todo:
                var title = ReadText(input, "title", 300);
                return Preview(proposal with { Title = title }, "Add to Plan inbox", [title], "Add to-do");
            case Remember:
                var preference = ReadText(input, "text", 500);
                return Preview(proposal with { Title = preference }, "Remember for future suggestions", [preference], "Save preference");
            case Log:
                var name = ReadText(input, "habit", 200);
                if (!input.TryGetProperty("minutes", out var value) || value.ValueKind != JsonValueKind.Number ||
                    !value.TryGetInt32(out int minutes) || minutes is < 1 or > 1440)
                    throw new ChatException("Choose 1 to 1,440 minutes to log.", 422);
                var active = await db.Habits.AsNoTracking().Where(h => !h.Archived)
                    .OrderBy(h => h.Name).Select(h => new { h.Id, h.Name, h.TracksTime }).ToListAsync(ct);
                var matches = active.Where(h => string.Equals(h.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0)
                {
                    // "Guitar" can identify a habit named "Play guitar" or "Guitar practice".
                    // General terms must still resolve to exactly one recorded name.
                    var alias = HabitAlias(name);
                    var aliases = active.Where(h => alias.Length != 0 && HabitAlias(h.Name) == alias).ToList();
                    if (aliases.Count == 1) matches = aliases;
                }
                if (matches.Count == 0)
                {
                    var near = active.Where(h => h.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).Take(5).Select(h => $"“{h.Name}”").ToArray();
                    throw new ChatException(near.Length > 0
                        ? $"Which habit did you mean? {string.Join(", ", near)}. Use its full name with the minutes to log."
                        : $"There’s no active habit named “{name}”. Which habit should I log the minutes against?", 422);
                }
                if (matches.Count > 1)
                    throw new ChatException($"More than one habit is named “{name}”. Give them distinct names before logging from chat.", 422);
                var habit = matches[0];
                if (await db.HabitTimers.AnyAsync(t => t.HabitId == habit.Id, ct))
                    throw new ChatException("Stop the running timer for this habit before logging minutes.", 409);
                var goal = await db.SkillGoals.AsNoTracking().Where(g => g.HabitId == habit.Id &&
                    g.Placement == "focus" && g.DoneOn == null).Select(g => new { g.Id, g.Title }).SingleOrDefaultAsync(ct);
                return Preview(proposal with { HabitId = habit.Id, Minutes = minutes, GoalId = goal?.Id, ConversationId = conversationId },
                    $"Log {minutes} min of {habit.Name}", [goal == null ? $"General practice · {clock.Today:dd MMM}"
                        : $"{goal.Title} · {clock.Today:dd MMM}"], "Log minutes") with { TracksTime = habit.TracksTime };
            default:
                return await ProposeLightDayAsync("light", clock.Today, clock.Today, clock, ct, proposal.Id);
        }
    }

    ChatActionPreview Preview(Proposal proposal, string title, string[] details, string confirmLabel) =>
        new(tokens.Protect(JsonSerializer.Serialize(proposal)), title, details, confirmLabel, proposal.Tool);

    static string HabitAlias(string name)
    {
        var plain = Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+", " ").Trim();
        return Regex.Replace(plain, @"^(?:play|playing|practice|practise) | (?:practice|practise)$", "").Trim();
    }

    static string ReadText(JsonElement input, string field, int max)
    {
        var text = input.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
        if (string.IsNullOrEmpty(text) || text.Length > max)
            throw new ChatException($"Supply a {field} of 1 to {max} characters.", 422);
        return text;
    }

    public async Task<IResult> ConfirmAsync(string? token, ClientClock clock, CancellationToken ct, int[]? selected = null)
    {
        Proposal p;
        try
        {
            if (string.IsNullOrEmpty(token) || token.Length > 90_000) throw new CryptographicException();
            p = JsonSerializer.Deserialize<Proposal>(tokens.Unprotect(token)) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            throw new ChatException("This preview is no longer valid. Ask for a new one.", 409);
        }
        if (p.Tool == PersonalArchive) return await ConfirmPersonalArchiveAsync(p, selected, clock, ct);
        if (await db.AppliedRequests.AnyAsync(r => r.Id == p.Id, ct)) return Saved(p.Tool);
        if (clock.Today != p.Day || clock.UtcNow - p.CreatedUtc > TimeSpan.FromMinutes(15))
            throw new ChatException("This preview has expired. Ask for a fresh one.", 409);
        if (p.Tool == ChallengeStep) return await ConfirmChallengeStepAsync(p, clock, ct);
        if (p.Tool == Log)
        {
            var result = await FocusPractice.LogAsync(db, p.HabitId, new(p.Minutes, p.Id, p.GoalId),
                new DateTimeOffset(clock.UtcNow, TimeSpan.Zero), p.Day,
                async (session, before) => {
                    await RememberPracticeAsync(p, session, before, ct);
                    await RecordDashboardWorkAsync(p, clock.UtcNow, ct);
                });
            return result is IStatusCodeHttpResult { StatusCode: 204 } ? Saved(Log) : result;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520901)", ct);
        if (await db.AppliedRequests.AnyAsync(r => r.Id == p.Id, ct)) return Saved(p.Tool);
        if (p.Tool == Todo) await ApiEndpoints.CreateInboxTodoAsync(db, new TodoItem { Title = p.Title! }, ct);
        else if (p.Tool == Remember)
        {
            var note = new FeedbackRequest("ongoing", "assistant", null, p.Title, null);
            var result = await WorkBriefEndpoints.SaveNote(null, note, db, ct);
            if (result is not IStatusCodeHttpResult { StatusCode: 200 }) return result;
        }
        else if (p.Tool == AgentActivity)
            await ApplyAgentChangeAsync(p, ct);
        else if (p.Tool == ChatOpenQuestions.TriageActionName)
            await ApplyQuestionTriageAsync(p, clock, ct);
        else await ApplyLighterDayAsync(p, clock, ct);
        if (p.Tool != AgentActivity) await RecordDashboardWorkAsync(p, clock.UtcNow, ct);
        db.AppliedRequests.Add(new AppliedRequest { Id = p.Id, AppliedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Saved(p.Tool);
    }

    static IResult Saved(string tool) => Results.Ok(new { message = tool switch {
        Todo => "Added to your Plan inbox.", Log => "Practice minutes logged.", Remember => "Preference saved.",
        AgentActivity => "Saved to the shared daily agent log.",
        ChatOpenQuestions.TriageActionName => "Open question updated.",
        _ => "Your lighter day is saved."
    } });
}
