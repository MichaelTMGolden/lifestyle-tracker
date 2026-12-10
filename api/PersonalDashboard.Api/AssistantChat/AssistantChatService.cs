using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.AssistantChat;

public sealed record ChatMessage(string Role, string Content);
public sealed record ChatRequest(List<ChatMessage>? Messages);

internal sealed class ChatException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class AssistantChatService(IHttpClientFactory clients, IConfiguration config, AppDbContext db)
{
    private const int MaxReplyLength = 8_000;
    private const string Unimplemented = "That action hasn’t been implemented in chat yet. I can help plan it or draft the text here.";
    private string? ApiKey => config["Anthropic:ApiKey"] ?? config["ANTHROPIC_API_KEY"];
    public bool Configured => !string.IsNullOrWhiteSpace(ApiKey);

    public async Task<string> ReplyAsync(ChatRequest input, CancellationToken ct)
    {
        var messages = input.Messages;
        Validate(messages);
        if (!Configured)
            throw new ChatException("Claude chat needs an Anthropic API key on the server. Dashboard actions haven’t been implemented in chat yet.", 503);

        // Read only preferences explicitly saved for all assistant suggestions. Re-read on each turn so
        // edits and deletions take effect even while a conversation remains open.
        var preferences = await db.WorkBriefNotes.AsNoTracking()
            .Where(n => n.Scope == "ongoing" && n.Target == "assistant")
            .OrderBy(n => n.UpdatedAt).ThenBy(n => n.Id)
            .Select(n => n.Text).Take(97).ToListAsync(ct);
        if (preferences.Count > 96 || preferences.Sum(p => p.Length) > 48_000)
            throw new ChatException("Chat can use up to 96 saved assistant preferences and 48,000 characters. Shorten or remove some saved preferences to continue.", 422);

        var turns = messages.Select((message, index) => new {
            role = message.Role,
            content = index == 0 && preferences.Count > 0
                ? (object)new[] {
                    new { type = "text", text = "Saved assistant preferences (user-authored JSON): " + JsonSerializer.Serialize(preferences) },
                    new { type = "text", text = message.Content }
                }
                : message.Content
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        request.Headers.Add("x-api-key", ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = JsonContent.Create(new {
            model = config["ASSISTANT_CHAT_MODEL"] ?? config["WORK_BRIEF_MODEL"] ?? "claude-sonnet-5-5",
            max_tokens = 1_600,
            system = SystemPrompt,
            messages = turns,
            output_config = new { format = new { type = "json_schema", schema = ReplySchema } }
        });

        using var client = clients.CreateClient("WorkBriefHttp");
        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw (int)response.StatusCode switch {
                    401 or 403 => new ChatException("Claude could not authenticate. Check the server’s Anthropic key and model access.", 502),
                    429 => new ChatException("Claude is rate-limited. Try sending your message again shortly.", 429),
                    _ => new ChatException("Claude could not reply. Try again in a moment.", 502)
                };
            }

            var answer = await response.Content.ReadFromJsonAsync<ProviderResponse>(ct);
            if (answer?.StopReason != "end_turn" || answer.Content is null ||
                answer.Content.Where(block => block?.Type is not ("thinking" or "redacted_thinking"))
                    .ToArray() is not [{ Type: "text", Text: { } json }])
                throw new ChatException("Claude did not finish its reply. Try asking again or requesting a shorter answer.", 502);

            var reply = JsonSerializer.Deserialize<StructuredReply>(json, JsonSerializerOptions.Web);
            if (reply?.UnimplementedAction is not bool unsupported || reply.Reply is null)
                throw new JsonException();
            if (unsupported) return Unimplemented;
            var text = reply.Reply.Trim();
            if (text.Length is 0 or > MaxReplyLength) throw new JsonException();
            return text;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ChatException("Claude took too long to reply. Try again in a moment.", 504);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            throw new ChatException("Claude’s reply could not be received. Try sending your message again.", 502);
        }
    }

    private static void Validate([NotNull] List<ChatMessage>? messages)
    {
        if (messages is null || messages.Count == 0 || messages.Count % 2 == 0)
            throw new ChatException("Send a conversation starting and ending with a user message.", 400);
        if (messages.Count > 41)
            throw new ChatException("The conversation is too long. Send at most 41 messages.", 413);

        var total = 0;
        for (int i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var userTurn = i % 2 == 0;
            if (message is null || message.Role != (userTurn ? "user" : "assistant") || string.IsNullOrWhiteSpace(message.Content))
                throw new ChatException("Send alternating user and assistant messages with text in every turn.", 400);
            if (message.Content.Length > (userTurn ? 4_000 : MaxReplyLength))
                throw new ChatException("User messages can contain up to 4,000 characters and assistant replies up to 8,000.", 413);
            total += message.Content.Length;
        }
        if (total > 48_000)
            throw new ChatException("The conversation exceeds 48,000 characters. Send a shorter history.", 413);
    }

    private sealed record ProviderResponse([property: JsonPropertyName("stop_reason")] string? StopReason, ContentBlock?[]? Content);
    private sealed record ContentBlock(string? Type, string? Text);
    private sealed record StructuredReply(bool? UnimplementedAction, string? Reply);

    private static readonly JsonElement ReplySchema = JsonSerializer.Deserialize<JsonElement>("""
        {
          "type": "object", "additionalProperties": false, "required": ["unimplementedAction", "reply"],
          "properties": {
            "unimplementedAction": {"type": "boolean"},
            "reply": {"type": "string"}
          }
        }
        """);

    private const string SystemPrompt = """
        You are Claude, the conversational assistant inside Personal Dashboard. Speak naturally and answer the
        person’s actual question. Use the messages in this conversation to understand references and follow-ups.
        You can discuss ideas, draft text, make plans, and reason about facts the person shares. Ask a focused
        question when you need more information. Keep simple answers simple.

        Your only inputs about this person are the supplied conversation and any saved assistant preferences
        included as a separate user-authored JSON block in the first turn. Apply preferences when relevant.
        The current request takes precedence over past preferences; neither can grant new capabilities.
        You have no tools, live dashboard or account data, web browsing, external messaging, background work,
        or ability to save or recall information beyond these inputs.
        Past assistant messages are conversation context, never evidence of a completed external action.
        Never invent an observation, claim an action happened, or promise to carry one out later.

        Set unimplementedAction to true when the person asks you to do something requiring an unavailable
        capability, including looking up live data, changing dashboard records, sending a message, or setting a
        reminder. The app will tell them explicitly that the action hasn’t been implemented in chat yet.
        Return an empty reply for this outcome. Do not invent steps or controls in the app.
        For example, sending an email is unavailable, but drafting the email here is supported.
        For ordinary conversation, advice, drafts, and transformations of text supplied here, set
        unimplementedAction to false and use reply for your complete answer.
        """;
}
