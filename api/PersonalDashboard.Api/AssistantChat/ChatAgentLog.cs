using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatActions
{
    const string AgentActivity = "propose_agent_log_entry", DashboardAgent = "Dashboard assistant";
    sealed record AgentChange(Guid TaskId, string Owner, string Status, string? Ticket, string? Note);

    static object AgentActivityDefinition => Tool(AgentActivity,
        "Preview a shared agent log start, handoff update, or finish requested by the user. For an existing task use its ID, exact title, or unique Jira key.",
        new {
            status = new { type = "string", @enum = new[] { "started", "update", "finished" } },
            task = new { type = "string", description = "New task title for started; identifier of the existing task otherwise." },
            ticket = new { type = new[] { "string", "null" }, description = "Explicit Jira key for new tasks, otherwise null." },
            note = new { type = new[] { "string", "null" }, description = "Brief work outcome or next step, maximum 300 characters. Required for update." }
        }, "status", "task", "ticket", "note");

    async Task<ChatActionPreview> ProposeAgentChangeAsync(Proposal p, JsonElement input, CancellationToken ct)
    {
        var status = ReadText(input, "status", 8);
        var task = ReadText(input, "task", 160);
        string? Optional(string name, int max) =>
            input.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? ReadText(input, name, max) : null;
        var note = Optional("note", 300);
        var ticket = Optional("ticket", 48)?.ToUpperInvariant();
        if (status is not ("started" or "update" or "finished") || task.Any(char.IsControl) ||
            note?.Any(char.IsControl) == true || (status == "update" && note == null) ||
            (ticket != null && !Regex.IsMatch(ticket, @"\A[A-Z][A-Z0-9_]*-[1-9][0-9]*\z")))
            throw new ChatException("Give a short task title and a valid status. Include a one-line handoff when posting an update.", 422);

        var owner = DashboardAgent;
        var taskId = p.Id;
        if (status != "started")
        {
            var isId = Guid.TryParse(task, out var id);
            var matches = await db.AgentLogTasks.AsNoTracking().Where(e => e.Status == "started" &&
                (e.TaskId == id && isId || e.Title.ToLower() == task.ToLower() || e.Ticket == task.ToUpper()))
                .Take(2).ToListAsync(ct);
            if (matches.Count != 1)
                throw new ChatException(matches.Count == 0 ? "No open log task matches that reference. Use its exact title, Jira key or task ID." :
                    "Several open log tasks match. Use the specific task ID from the agent log.", 422);
            var match = matches[0];
            (taskId, task, owner, ticket) = (match.TaskId, match.Title, match.Agent, match.Ticket);
        }

        var change = new AgentChange(taskId, owner, status, ticket, note);
        var details = new List<string> { task, $"Owner · {owner}" };
        if (ticket != null) details.Add(ticket);
        if (note != null) details.Add(note);
        var label = status switch { "started" => "Start task", "update" => "Post handoff", _ => "Finish task" };
        return Preview(p with { AgentChange = change, Title = task }, label + " in the shared log", details.ToArray(), label);
    }

    async Task ApplyAgentChangeAsync(Proposal p, CancellationToken ct)
    {
        var change = p.AgentChange ?? throw new ChatException("Ask for a fresh agent log preview.", 409);
        await WriteLogAsync(new(p.Id, change.TaskId, p.Title!, change.Owner, change.Status, change.Ticket,
            DateTimeOffset.UtcNow, change.Note, DashboardAgent), ct, requireOpen: change.Status != "started");
    }

    async Task RecordDashboardWorkAsync(Proposal p, DateTime started, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(config?["AGENT_LOG_KEY_SHA256"])) return;
        // Keep the content of private to-dos, preferences and health or habit details out of the shared note.
        var title = p.Tool switch {
            Todo => "Add a to-do to the dashboard inbox", Log => "Record a dashboard practice session",
            EditLog => "Correct a dashboard practice entry",
            Remember => "Save a dashboard assistant preference", Lighten => "Adjust the dashboard schedule",
            _ => throw new InvalidOperationException("Unknown dashboard action.")
        };
        await WriteLogAsync(new(Guid.NewGuid(), p.Id, title, DashboardAgent, "started", null,
            new DateTimeOffset(started, TimeSpan.Zero), null, DashboardAgent), ct);
        await WriteLogAsync(new(Guid.NewGuid(), p.Id, title, DashboardAgent, "finished", null,
            DateTimeOffset.UtcNow, null, DashboardAgent), ct);
    }

    async Task WriteLogAsync(AgentLogInput input, CancellationToken ct, bool requireOpen = false)
    {
        var result = await AgentLogStore.RecordAsync(db, input, ct, requireOpen);
        if (result.StatusCode != 204) throw new ChatException(result.Error ?? "Could not record this log event.", result.StatusCode);
    }
}
