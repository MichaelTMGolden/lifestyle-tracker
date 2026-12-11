using Microsoft.AspNetCore.Mvc;

namespace PersonalDashboard.Api.AssistantChat;

public static class AssistantChatEndpoints
{
    public static void MapAssistantChat(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/assistant");
        group.MapGet("/status", (AssistantChatService chat) => Results.Ok(new {
            configured = chat.Configured,
            capabilities = chat.Configured ? new[] { "chat", AssistantChatService.DayTool, AssistantChatService.NextActivityTool, ChatDashboardArea.ToolName,
                ChatWorkItems.Name, AssistantChatService.MeetingTool, AssistantChatService.AgentLogTool, "action_previews" } : Array.Empty<string>()
        }));
        // Allows the full 48,000-character history even if every UTF-16 unit is JSON-escaped.
        group.MapPost("/chat", Reply).WithMetadata(new RequestSizeLimitAttribute(300_000));
        group.MapChatActionConfirmation();
    }

    private static async Task<IResult> Reply(ChatRequest input, AssistantChatService chat, HttpRequest request, CancellationToken ct)
    {
        try
        {
            return Results.Ok(await chat.ReplyAsync(input, ClientClock.From(request), ct));
        }
        catch (ChatException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
    }
}
