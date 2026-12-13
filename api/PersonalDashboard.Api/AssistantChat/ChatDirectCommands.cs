using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatActions
{
    // A provider-selected tool call is always a preview. This separate parser only represents
    // the narrow commands whose entire intent and arguments can be read from the user's text.
    private sealed record DirectCommand(string Tool, JsonElement Args, string Receipt, bool InferMinutes = false);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static Match Full(string text, string pattern) => Regex.Match(text, @"\A(?:" + pattern + @")\z", Options);
    private const string Units = "one|two|three|four|five|six|seven|eight|nine";
    private const string Teens = "ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen";
    private const string Tens = "twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety";
    private const string Quantity = @"(?<minutes>[0-9]{1,4}|(?:" + Tens + ")(?:[- ](?:" + Units + "))?|" + Teens + "|" + Units + ")";
    private const string Amount = Quantity + @"\s*(?:minutes?|mins?|m)";

    private static int Minutes(string amount)
    {
        if (int.TryParse(amount, out int numeric)) return numeric;
        var words = amount.ToLowerInvariant().Split(' ', '-');
        var smaller = ("zero|" + Units + "|" + Teens).Split('|');
        var tens = Array.IndexOf(Tens.Split('|'), words[0]);
        if (tens < 0) return Array.IndexOf(smaller, words[0]);
        return (tens + 2) * 10 + (words.Length == 1 ? 0 : Array.IndexOf(smaller, words[1]));
    }

    // A standalone first-person practice report can mean "record this". In a discussion
    // about examples, corrections or an existing log, the same sentence needs interpretation.
    internal static bool IsPracticeReportInDiscussion(IReadOnlyList<ChatMessage> messages) =>
        messages.Count > 1 && Regex.IsMatch(messages[^1].Content.TrimStart(), @"^I\s+", Options) &&
        messages.SkipLast(1).TakeLast(2).Any(m => Regex.IsMatch(m.Content,
            @"\b(?:example|sample|quote|phrase|correction|correct(?:ing)?|already (?:logged|recorded)|yesterday|last week)\b", Options));

    internal async Task<ChatReply?> TryApplyDirectAsync(string message, Guid id, ClientClock clock, CancellationToken ct,
        string? previousReply = null, Guid? conversationId = null)
    {
        var text = message.Trim();
        if (text.Any(char.IsControl) || text.Length > 650) return null;
        var polite = Regex.Match(text, @"\A(?:(?:hey|hi)[, ]+)?(?:(?:can|could|would|will) you\s+)(?:please\s+)?", Options);
        if (text.EndsWith('?') && !polite.Success) return null;
        text = text[polite.Length..].TrimEnd('.', '!', '?').Trim();
        text = Regex.Replace(text, @"\Aplease\s+|[,]?\s+please\z", "", Options);
        if (text.IndexOfAny(['?', ';', '\n', '\r']) >= 0 ||
            Regex.IsMatch(text, @"\b(?:as an example|just (?:pretend|preview)|only (?:pretend|preview)|(?:do not|don['’]t|without) (?:actually )?(?:save|add|log|record|change|apply)|before (?:you )?(?:save|add|log|apply))\b", Options) ||
            Regex.IsMatch(text, @"\b(?:and|then|also)\s+(?:please\s+)?(?:add|log|mark|delete|move|send|confirm|save|remember|record|track)\b", Options))
            return null;

        var command = ParseDirect(text);
        if (command == null)
        {
            if (Full(text, @"(?:log|record)\s+" + Amount + "(?: today)?").Success)
                return new("Which habit should those minutes go to? Include its name and the number of minutes.");
            return null;
        }
        if (await db.AppliedRequests.AsNoTracking().AnyAsync(r => r.Id == id, ct))
            return new("This request was already saved.", AppliedKind: command.Tool);
        try
        {
            var preview = await ProposeAsync(command.Tool, command.Args, clock, ct, id, conversationId);
            if (command.InferMinutes && !preview.TracksTime)
                return new("This habit normally tracks completion. Did you mean to log minutes?", preview);
            // The previous turn can only add caution. An example or a correction may look like a new log.
            if (command.InferMinutes && previousReply != null && Regex.IsMatch(previousReply,
                @"\b(?:example|sample|correction|correcting|yesterday['’]s (?:log|entry))\b[^.!?]*\?", Options))
                return new("Should I add this as a new entry for today?", preview);
            var result = await ConfirmAsync(preview.Token, clock, ct);
            if (result is IStatusCodeHttpResult { StatusCode: 200 })
                return new(command.Tool == Log ? $"Logged {preview.Title["Log ".Length..]}." : command.Receipt,
                    AppliedKind: command.Tool);
            var details = JsonSerializer.SerializeToElement((result as IValueHttpResult)?.Value);
            if (details.ValueKind == JsonValueKind.Object)
                foreach (var field in new[] { "message", "error" })
                    if (details.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String)
                        return new(value.GetString()!);
            return new("The selected record changed. Check its current details and try again.");
        }
        catch (ChatException ex) when (ex.StatusCode is 422 or 409)
        {
            // Return a conversational clarification. Nothing has been applied.
            return new(ex.Message);
        }
    }

    private static DirectCommand? ParseDirect(string text)
    {
        var remember = Full(text, @"(?:remember\s+that\s+|remember\s*:\s*|save (?:this|my) preference\s*:\s*)(?<note>.+)");
        if (remember.Success)
        {
            var note = remember.Groups["note"].Value.Trim();
            if (IsPlaceholder(note)) return null;
            return new(Remember, JsonSerializer.SerializeToElement(new { text = note }), $"Saved your preference: “{note}”.");
        }

        // Qualified or speculative instructions need more context. In particular, do not
        // silently turn a scheduled request into an undated to-do or backdate today's log.
        if (Regex.IsMatch(text, @"\b(?:if|unless|maybe|perhaps|instead|without|whether|or|yesterday|tomorrow|later|last (?:night|week)|next week|on (?:mon|tues|wednes|thurs|fri|satur|sun)day)\b", Options))
            return null;
        const string endOfReport = @"(?:\s+(?:for )?today)?(?:\s+for me)?";
        var log = Full(text, @"(?:(?:log|record|add)|I (?:just )?(?:did|completed|spent))\s+" + Amount +
            @"\s+(?:(?:of|for|on|to|practi[cs]ing)\s+)?(?<habit>.+?)" + endOfReport);
        if (!log.Success)
            log = Full(text, @"(?:(?:log|record)|I (?:just )?practi[cs]ed)\s+(?<habit>.+?)\s+for\s+" + Amount + endOfReport);
        if (log.Success) return PracticeLog(log);

        var todo = Full(text, @"(?:add|put)\s+(?<title>.+?)\s+(?:to|on|in)\s+(?:my |the )?(?:to[ -]?do(?: list|s)?|plan inbox|long[ -]term (?:list|to[ -]?dos?))");
        if (!todo.Success)
            todo = Full(text, @"(?:add|create)\s+(?:a |an )?(?:long[ -]term )?(?:to[ -]?do|inbox task)\s*(?::\s*|\s+(?:to\s+)?)(?<title>.+)");
        if (todo.Success)
        {
            var title = todo.Groups["title"].Value.Trim(' ', '"', '“', '”');
            if (IsPlaceholder(title)) return null;
            if (Regex.IsMatch(title, @"\b(?:today|tonight|due|by (?:Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)|priority)\b", Options))
                return null;
            return new(Todo, JsonSerializer.SerializeToElement(new { title }), $"Added “{title}” to your Plan inbox.");
        }

        // Keep the destination explicit and let numeric to-do titles match their own command first.
        var shorthand = Full(text, @"(?:add|log|record)\s+" + Quantity + @"\s+to\s+(?<habit>.+?)" + endOfReport);
        if (shorthand.Success) return PracticeLog(shorthand, inferMinutes: true);

        var agent = Full(text, @"(?<action>start|finish|update)\s+(?:an? |the )?(?:shared |daily )?agent[ -]log task\s*:\s*(?<task>[^:]+?)(?:\s*:\s*(?<note>.+))?");
        if (!agent.Success) return null;
        var task = agent.Groups["task"].Value.Trim();
        var noteText = agent.Groups["note"].Success ? agent.Groups["note"].Value.Trim() : null;
        var status = agent.Groups["action"].Value.ToLowerInvariant() switch { "start" => "started", "finish" => "finished", _ => "update" };
        // A start mentioning a ticket may also intend a structured Jira link. Let the usual
        // preview show that association, rather than storing the ticket only in the title.
        if (status == "started" && Regex.IsMatch(task, @"\b[A-Z][A-Z0-9_]+-\d+\b")) return null;
        return new(AgentActivity, JsonSerializer.SerializeToElement(new { task, status, note = noteText, ticket = (string?)null }),
            $"Saved the {agent.Groups["action"].Value.ToLowerInvariant()} entry for “{task}” in the shared agent log.");
    }

    private static DirectCommand? PracticeLog(Match log, bool inferMinutes = false)
    {
        var habit = log.Groups["habit"].Value.Trim();
        if (habit.Equals("today", StringComparison.OrdinalIgnoreCase) || IsPlaceholder(habit)) return null;
        var minutes = Minutes(log.Groups["minutes"].Value);
        return new(Log, JsonSerializer.SerializeToElement(new { habit, minutes }), $"Logged {minutes} min of {habit}.", inferMinutes);
    }

    private static bool IsPlaceholder(string text) => Full(text,
        @"(?:this|that|it|these|those|them)(?: (?:one|item|task|preference|thing|question))?|what (?:I|you) (?:said|suggested)").Success;
}
