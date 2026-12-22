using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.OpenQuestions;

public record PromoteTodayRequest(Guid RequestId, DateTimeOffset? ExpectedUpdatedAt);

public record PromotionReceipt(
    string Outcome,
    int QuestionId,
    long? TodoId,
    DateOnly? PlannedFor,
    string? QuestionStatus);

public static class OpenQuestionPromotionService
{
    public static async Task<PromotionReceipt?> PromoteAsync(
        AppDbContext db, int questionId, PromoteTodayRequest req, DateOnly day, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new ArgumentException("A request id is required.");
        await using var tx = await BeginAsync(db, ct);
        var existingRequest = await db.OpenQuestionPromotions.FirstOrDefaultAsync(p => p.RequestId == req.RequestId, ct);
        if (existingRequest != null)
        {
            await CommitAsync(tx, ct);
            return await ReceiptAsync(db, existingRequest, ct);
        }

        var row = await db.OpenQuestions.FirstOrDefaultAsync(q => q.Id == questionId, ct);
        if (row == null) return null;
        if (req.ExpectedUpdatedAt is DateTimeOffset expected && row.UpdatedAt != expected)
            throw new PromotionConflictException("This follow-up changed on another device. Refresh it and try again.");

        var active = await db.OpenQuestionPromotions
            .FirstOrDefaultAsync(p => p.OpenQuestionId == questionId && p.ReversedAt == null, ct);
        if (active != null)
        {
            await CommitAsync(tx, ct);
            return await ReceiptAsync(db, active, ct);
        }

        if (!Eligible(row, day))
            throw new ArgumentException("This follow-up is not waiting for a task.");

        var now = DateTimeOffset.UtcNow;
        var title = Clip(string.IsNullOrWhiteSpace(row.Title) ? "Follow up" : row.Title.Trim(), 280);
        var scope = string.Equals(row.Scope, "personal", StringComparison.OrdinalIgnoreCase) ? "personal" : "work";
        var sort = (await db.TodoItems.MaxAsync(t => (int?)t.SortOrder, ct) ?? 0) + 1;
        var todo = new TodoItem
        {
            Title = title,
            Notes = row.SourceUrl,
            Priority = 2,
            CreatedAt = now,
            PlannedFor = day,
            Scope = scope,
            SortOrder = sort,
        };
        db.TodoItems.Add(todo);
        await db.SaveChangesAsync(ct);
        var promotion = new OpenQuestionPromotion
        {
            OpenQuestionId = row.Id,
            TodoItemId = todo.Id,
            RequestId = req.RequestId,
            PlannedFor = day,
            CreatedAt = now,
            Outcome = "created",
            CreatedTitle = title,
            CreatedNotes = todo.Notes,
            CreatedPriority = 2,
            CreatedScope = scope,
        };
        db.OpenQuestionPromotions.Add(promotion);
        row.Status = "promised_followup";
        row.OwnerAckAt ??= now;
        row.SnoozedUntil = null;
        row.ResolvedAt = null;
        row.OwnerAckNote = "Added to today";
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await CommitAsync(tx, ct);
        return new PromotionReceipt("created", row.Id, todo.Id, day, row.Status);
    }

    public static async Task<PromotionReceipt?> UndoAsync(AppDbContext db, int questionId, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct);
        var promotion = await db.OpenQuestionPromotions
            .Where(p => p.OpenQuestionId == questionId && p.ReversedAt == null)
            .OrderByDescending(p => p.Id)
            .FirstOrDefaultAsync(ct);
        if (promotion == null) return null;
        var todo = promotion.TodoItemId is long id ? await db.TodoItems.FirstOrDefaultAsync(t => t.Id == id, ct) : null;
        if (todo != null && !Untouched(todo, promotion))
            throw new PromotionConflictException("The task has been edited, so it was kept.");

        var now = DateTimeOffset.UtcNow;
        if (todo != null) db.TodoItems.Remove(todo);
        promotion.ReversedAt = now;
        promotion.Outcome = "reversed";
        promotion.TodoItemId = null;
        var row = await db.OpenQuestions.FirstOrDefaultAsync(q => q.Id == questionId, ct);
        if (row != null && row.Status == "promised_followup" && row.OwnerAckNote == "Added to today" && row.ResolvedAt == null)
        {
            row.Status = "open";
            row.OwnerAckNote = null;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
        await CommitAsync(tx, ct);
        return new PromotionReceipt("reversed", questionId, null, promotion.PlannedFor, row?.Status);
    }

    static async Task<IAsyncDisposable?> BeginAsync(AppDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null;
        return await db.Database.BeginTransactionAsync(ct);
    }

    static async Task CommitAsync(IAsyncDisposable? tx, CancellationToken ct)
    {
        if (tx is Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
            await transaction.CommitAsync(ct);
    }

    static bool Eligible(OpenQuestion row, DateOnly day) =>
        row.Status == "open" && (row.SnoozedUntil == null || row.SnoozedUntil <= day);

    static bool Untouched(TodoItem todo, OpenQuestionPromotion promotion) =>
        todo.CompletedAt == null
        && todo.PlannedFor == promotion.PlannedFor
        && todo.Title == promotion.CreatedTitle
        && todo.Notes == promotion.CreatedNotes
        && todo.Priority == promotion.CreatedPriority
        && todo.Scope == promotion.CreatedScope;

    static async Task<PromotionReceipt> ReceiptAsync(AppDbContext db, OpenQuestionPromotion promotion, CancellationToken ct)
    {
        var status = await db.OpenQuestions.AsNoTracking()
            .Where(q => q.Id == promotion.OpenQuestionId)
            .Select(q => q.Status)
            .FirstOrDefaultAsync(ct);
        return new PromotionReceipt(
            promotion.ReversedAt == null ? "existing" : "reversed",
            promotion.OpenQuestionId,
            promotion.TodoItemId,
            promotion.PlannedFor,
            status);
    }

    static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}

public sealed class PromotionConflictException(string message) : Exception(message);
