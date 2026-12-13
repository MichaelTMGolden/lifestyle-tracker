using Microsoft.AspNetCore.Mvc;
using PersonalDashboard.Api.Data;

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
        group.MapGet("/weekly-review", async (ChatReviewSchedule schedule, AppDbContext db,
            bool? summary, CancellationToken ct) =>
        {
            try { return Results.Ok(await schedule.ViewAsync(db, summary == true, ct)); }
            catch (InvalidDataException)
            {
                return Results.Json(new { error = "Couldn’t open the encrypted assistant review." }, statusCode: 503);
            }
        });
        group.MapGet("/audit", async (ChatAudit audit, AppDbContext db, long? before, int? limit, CancellationToken ct) =>
        {
            if (before is <= 0 || limit is < 1 or > 100)
                return Results.BadRequest(new { error = "Use a valid audit cursor and a page size between 1 and 100." });
            try { return Results.Ok(await audit.ReadAsync(db, before, limit ?? 50, ct)); }
            catch (InvalidDataException)
            {
                return Results.Json(new { error = "Couldn’t open the encrypted audit. Check the dashboard encryption key." }, statusCode: 503);
            }
        });
        group.MapChatActionConfirmation();
    }

    private static async Task<IResult> Reply(ChatRequest input, AssistantChatService chat, ChatAudit audit,
        HttpRequest request, CancellationToken ct)
    {
        try
        {
            var reply = await chat.ReplyAsync(input, ClientClock.From(request), ct);
            await audit.CaptureAsync(input, reply);
            return Results.Ok(reply);
        }
        catch (ChatException ex)
        {
            await audit.CaptureAsync(input, null, ex.Message);
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
        catch
        {
            await audit.CaptureAsync(input, null);
            throw;
        }
    }
}
