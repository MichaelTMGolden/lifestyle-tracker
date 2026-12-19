using System.Text.Json;
using System.Text.RegularExpressions;
using PersonalDashboard.Api.Endpoints;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class AssistantChatService
{
    private const RegexOptions GhostOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Sharing is an explicit user command, separate from ordinary dashboard preferences.
    // Never infer a cross-app write from chat history, a model reply or a retrieved record.
    private async Task<ChatReply?> TryGhostPracticeAsync(ChatRequest input, ClientClock clock, CancellationToken ct)
    {
        var text = input.Messages![^1].Content.Trim();
        if (Regex.IsMatch(text, @"\A(?:please )?show (?:me )?(?:my )?practi[cs]e plan[.!?]?\z", GhostOptions))
        {
            var snapshot = await GhostPractice.ReadAsync(db, clock.Today, ct);
            return new(snapshot.Enabled ? PracticeSummary(snapshot)
                : "Enable Shared Ghost in Settings → Connect → Practise Hub first.");
        }

        var match = Regex.Match(text, @"\A(?:please )?(?:(?<kind>remember|recommend) for practi[cs]e|(?<kind>forget) practi[cs]e memory) *: *(?<note>.*)\z",
            GhostOptions | RegexOptions.Singleline);
        var clear = Regex.IsMatch(text, @"\A(?:please )?clear (?:my )?practi[cs]e recommendation[.!]?\z", GhostOptions);
        if (!match.Success && !clear) return null;
        if (input.RequestId is not Guid id) return new("Reopen chat and send this practice change again.");
        var kind = clear ? "clear" : match.Groups["kind"].Value.ToLowerInvariant();
        var note = clear ? null : match.Groups["note"].Value.Trim();
        if (note != null && (note.Length is 0 or > 300 || note.Any(char.IsControl)))
            return new("Use one line of practice text, up to 300 characters.");
        try
        {
            await GhostPractice.ChangeAsync(db, clock.Today, new(id, kind, note), ct);
            return new(kind switch {
                "remember" => "Saved that practice memory for Ghost in both apps.",
                "forget" => "Removed that shared practice memory.",
                "recommend" => "Saved your practice recommendation for Ghost in both apps.",
                _ => "Cleared your shared practice recommendation."
            }, AppliedKind: "ghost_practice");
        }
        catch (GhostPracticeException ex) { return new(ex.Message); }
    }

    private static string PracticeSummary(GhostContext snapshot)
    {
        var lines = new List<string>();
        if (snapshot.Recommendation is { } recommendation) lines.Add($"Your recommendation · {recommendation}");
        foreach (var t in snapshot.Tracks)
        {
            var goal = t.Goal ?? "No focused goal";
            var next = t.NextStep == null ? "" : $" → {t.NextStep}";
            var suggested = t.SuggestedMinutes is > 0 ? $" · {t.SuggestedMinutes} min suggested" : "";
            lines.Add($"{t.Habit} · {goal}{next}\n{t.MinutesToday} min logged today{suggested}");
        }
        if (snapshot.Hub is { Goals.Length: > 0 } hub) lines.Add($"Practise Hub goals · {hub.Goals}");
        if (snapshot.Hub is { } today && today.Day == snapshot.Day)
        {
            if (today.Focus.Length > 0) lines.Add($"Hub focus · {today.Focus}");
            var remaining = today.Plan.Where(e => !e.Done).ToArray();
            if (remaining.Length > 0)
                lines.Add($"{remaining.Sum(e => e.Minutes)} min left in today’s Hub plan\n" +
                    string.Join("\n", remaining.Select(e => $"• {e.Title} · {e.Minutes} min")));
            else if (today.Plan.Length > 0) lines.Add("All of today’s Hub exercises are done.");
            else lines.Add("No exercises planned in Practise Hub today.");
        }
        else lines.Add("Today’s Practise Hub plan hasn’t synced yet.");

        // Keep every exact memory accessible for the forget command, including at the storage limit.
        var memories = snapshot.Memories.Length == 0 ? "" : "\n\nShared practice memories\n• " + string.Join("\n• ", snapshot.Memories);
        return ChatDashboardArea.Clip(string.Join("\n\n", lines), MaxReplyLength - memories.Length - 1) + memories;
    }

    // Include shared data on one relevant read per turn, after tool selection, with actions disabled.
    private static bool UsesGhostPractice(ToolCall call, string question)
    {
        bool music = Regex.IsMatch(question, @"\b(?:practi[cs](?:e|ing)|guitar|voice|vocals?|singing|music|writing|songwriting|lyrics?)\b", GhostOptions);
        if (call.Function.Name is DayTool or NextActivityTool)
        {
            if (music) return true;
            if (Regex.IsMatch(question, @"\b(?:work(?! on)|jira|slack|gmail|github|agents?|emails?|brief|follow[- ]?ups?)\b", GhostOptions))
                return false;
            return Regex.IsMatch(question, @"\b(?:my day|the day|whole day|overview|plan today|today['’]s plan|today look like)\b", GhostOptions)
                || call.Function.Name == NextActivityTool && !Regex.IsMatch(question, @"\bmeetings?\b", GhostOptions);
        }
        if (call.Function.Name != ChatDashboardArea.ToolName) return false;
        var args = ParseArguments(call);
        if (!args.TryGetProperty("area", out var area) || area.ValueKind != JsonValueKind.String) return false;
        return area.GetString() switch {
            "practise_hub" or "practise_progress" or "writing" => true,
            "goal_steps" or "focus" => music,
            "goals" => music || !args.TryGetProperty("query", out var query) || query.ValueKind == JsonValueKind.Null
                || query.ValueKind == JsonValueKind.String && query.GetString() is "" or "focus" or "focused",
            _ => false
        };
    }

    private async Task<object?> ReadGhostPracticeAsync(ClientClock clock, CancellationToken ct, int? habitId = null)
    {
        var shared = await GhostPractice.ReadAsync(db, clock.Today, ct);
        if (!shared.Enabled) return null;
        var tracks = shared.Tracks.Where(t => habitId == null || t.HabitId == habitId).ToArray();
        if (habitId.HasValue && tracks.Length == 0) return null;
        return new { shared.Day, tracks, shared.Memories, shared.Recommendation, shared.Hub };
    }
}
