using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.OpenQuestions;

namespace PersonalDashboard.Api.WorkBrief;

public sealed record FeedbackRequest(string? Scope, string? Target, string? ItemKey, string? Text, DateOnly? Day);

public static class WorkBriefEndpoints
{
    public static void MapWorkBrief(this RouteGroupBuilder api)
    {
        var brief = api.MapGroup("/work-brief");
        brief.MapGet("/status", (WorkBriefGenerator generator, IConfiguration config) => Results.Ok(new {
            assistantConfigured = generator.Configured,
            trackerSetup = new {
                github = WorkTrackerLookup.IsGitHubConfigured(config),
                jira = WorkTrackerLookup.IsJiraConfigured(config)
            }
        }));
        brief.MapPost("/generate", Generate);
        brief.MapPost("/questions/{key}/done", WorkQuestionCompletion.MarkDoneAsync);
        brief.MapPost("/items/{key}/done", WorkQuestionCompletion.MarkItemDoneAsync);
        brief.MapGet("/owe/{key}", async (string key, AppDbContext db, IHttpClientFactory clients, IConfiguration config, CancellationToken ct) =>
            await WorkOweItems.ReadAsync(key, db, ct, clients, config) is { } detail ? Results.Ok(detail) : WorkOweItems.Missing());
        brief.MapPost("/owe/{key}/handled", WorkOweItems.HandleAsync);
        brief.MapPost("/owe/{key}/promises", WorkOweItems.TrackAsync);
        brief.MapPost("/promises/{id}/done", WorkOweItems.CompletePromiseAsync);
        brief.MapPost("/tracked-links/{id}/done", WorkTrackedLinks.CompleteAsync);
        brief.MapDelete("/items/{key}/done", WorkQuestionCompletion.UndoAsync);
        brief.MapGet("/agent-log/revision", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(await AgentLogStore.RevisionAsync(db, ct)));
        brief.MapGet("/latest", async (IHttpClientFactory clients,
            AppDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var result = await ReadLatestAsync(db, clients, config, ct);
            return result == null ? Results.NoContent() : Results.Ok(result);
        });
        brief.MapGet("/feedback", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(await db.WorkBriefNotes.AsNoTracking().OrderByDescending(n => n.UpdatedAt)
                .ThenByDescending(n => n.Id).ToListAsync(ct)));
        brief.MapPost("/feedback", (FeedbackRequest input, AppDbContext db, CancellationToken ct) =>
            SaveNote(null, input, db, ct));
        brief.MapPut("/feedback/{id:int}", (int id, FeedbackRequest input, AppDbContext db, CancellationToken ct) =>
            SaveNote(id, input, db, ct));
        brief.MapDelete("/feedback/{id:int}", async (int id, AppDbContext db, CancellationToken ct) =>
        {
            var deleted = await db.WorkBriefNotes.Where(n => n.Id == id).ExecuteDeleteAsync(ct);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    internal static async Task<WorkBriefResult?> ReadLatestAsync(AppDbContext db, IHttpClientFactory clients,
        IConfiguration config, CancellationToken ct, TimeSpan? trackerTimeout = null)
    {
        var saved = await DailyBriefRefresh.ReadSnapshotAsync(db, ct);
        var result = saved?.Brief;
        if (result != null)
            result = await BriefActionStatus.RecheckAsync(result, clients, config, ct, trackerTimeout);
        return await VisibleAsync(result, db, ct);
    }

    internal static async Task<WorkBriefResult?> VisibleAsync(WorkBriefResult? brief, AppDbContext db, CancellationToken ct)
    {
        var visible = await WorkQuestionCompletion.FilterAsync(await AgentBriefOverlay.ReadAsync(brief, db, ct), db, ct);
        visible = await WorkBriefOpenQuestionBridge.FilterResolvedAsync(visible, db, ct);
        var promises = await WorkOweItems.OpenPromisesAsync(db, ct);
        var trackedLinks = await WorkTrackedLinks.OpenAsync(db, ct);
        if (visible == null && promises.Count == 0 && trackedLinks.Count == 0) return null;
        var result = visible ?? new WorkBriefResult(WorkBriefGenerator.Today, null, [], [], []);
        if (result.Personal != null && result.Day == WorkBriefGenerator.Today &&
            await Schedule.LightDayPlan.ReadModeAsync(db, result.Day, ct) != null)
            result = result with { Personal = await PersonalBrief.RefreshTodosAsync(db, result.Personal, result.Day, ct) };
        return result with { Promises = promises, TrackedLinks = trackedLinks };
    }

    private static async Task<IResult> Generate(DailyBriefRefresh refresh, AppDbContext db, CancellationToken ct)
    {
        try
        {
            var saved = await refresh.RefreshAsync(scheduled: false, ct);
            return Results.Ok(await VisibleAsync(saved, db, ct));
        }
        catch (WorkBriefException e)
        {
            return Results.Json(new {error = e.Message}, statusCode: e.StatusCode);
        }
    }

    internal static IQueryable<BriefFeedbackInput> ActiveFeedback(AppDbContext db, DateOnly day) =>
        db.WorkBriefNotes.AsNoTracking().Where(n => n.Scope == "ongoing" || (n.Scope == "once" && n.Day == day))
            .OrderBy(n => n.UpdatedAt).ThenBy(n => n.Id)
            .Select(n => new BriefFeedbackInput(n.Scope, n.Target, n.ItemKey, n.Text));

    internal static async Task<IResult> SaveNote(int? id, FeedbackRequest input, AppDbContext db, CancellationToken ct)
    {
        var text = input.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 500)
            return Results.BadRequest(new {error = "Enter 1 to 500 characters of feedback."});
        if (input.Scope is not ("once" or "ongoing") || input.Target is not ("brief" or "assistant" or "item"))
            return Results.BadRequest(new {error = "Choose a feedback scope and target."});
        if (input.Target == "assistant" && input.Scope != "ongoing")
            return Results.BadRequest(new {error = "Dashboard-wide preferences apply to future suggestions."});
        var key = input.ItemKey?.Trim();
        if (input.Target == "item" && (string.IsNullOrEmpty(key) || key.Length > 96 ||
                !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
            return Results.BadRequest(new {error = "Choose the work item this feedback applies to."});
        if (input.Day > WorkBriefGenerator.Today)
            return Results.BadRequest(new {error = "Feedback must refer to a current or previous brief."});

        var note = id is null ? new WorkBriefNote() : await db.WorkBriefNotes.FindAsync([id.Value], ct);
        if (note is null) return Results.NotFound();
        note.Scope = input.Scope;
        note.Target = input.Target;
        note.ItemKey = input.Target == "item" ? key : null;
        note.Text = text;
        note.Day = input.Day ?? (id is null ? WorkBriefGenerator.Today : note.Day);
        note.UpdatedAt = DateTimeOffset.UtcNow;
        if (id is null) db.WorkBriefNotes.Add(note);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) when (id.HasValue) { return Results.NotFound(); }
        return Results.Ok(note);
    }
}
