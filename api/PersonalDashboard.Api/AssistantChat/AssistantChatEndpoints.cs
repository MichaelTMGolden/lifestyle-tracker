using Microsoft.AspNetCore.Mvc;

namespace PersonalDashboard.Api.AssistantChat;

public static class AssistantChatEndpoints
{
    public static void MapAssistantChat(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/assistant");
        group.MapGet("/status", (AssistantChatService chat) => Results.Ok(new {
            configured = chat.Configured,
            capabilities = chat.Configured ? new[] { "chat", AssistantChatService.MeetingTool } : Array.Empty<string>()
        }));
        // Allows the full 48,000-character history even if every UTF-16 unit is JSON-escaped.
        group.MapPost("/chat", Reply).WithMetadata(new RequestSizeLimitAttribute(300_000));
    }

    private static async Task<IResult> Reply(ChatRequest input, AssistantChatService chat, CancellationToken ct)
    {
        try
        {
            return Results.Ok(new { reply = await chat.ReplyAsync(input, ct) });
        }
        catch (ChatException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
    }
}
