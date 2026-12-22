using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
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
    const string Acknowledgement = "Added to today";

    public static async Task<PromotionReceipt?> PromoteAsync(
        AppDbContext db, int questionId, PromoteTodayRequest req, DateOnly day, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new ArgumentException("A request id is required.");
        await using var tx = await BeginAsync(db, ct);
        var existingRequest = await db.OpenQuestionPromotions.FirstOrDefaultAsync(p => p.RequestId == req.RequestId, ct);
        if (existingRequest != null)
        {
            if (existingRequest.OpenQuestionId != questionId)
                throw new PromotionConflictException("This request already belongs to a different follow-up.");
            return await ReceiptAsync(db, existingRequest, ct);
        }

        await LockQuestionAsync(db, questionId, ct);
        var row = await db.OpenQuestions.FirstOrDefaultAsync(q => q.Id == questionId, ct);
        if (row == null) return null;

        var active = await db.OpenQuestionPromotions
            .FirstOrDefaultAsync(p => p.OpenQuestionId == questionId && p.ReversedAt == null, ct);
        if (active != null)
            return await ReceiptAsync(db, active, ct);

        if (req.ExpectedUpdatedAt is DateTimeOffset expected && row.UpdatedAt != expected)
            throw new PromotionConflictException("This follow-up changed on another device. Refresh it and try again.");
        if (!Eligible(row, day))
            throw new ArgumentException("This follow-up is not waiting for a task.");

        // Match PostgreSQL timestamp precision when a receipt is reused in this context.
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10));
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
            CreatedSortOrder = todo.SortOrder,
            PreviousOwnerAckAt = row.OwnerAckAt,
            PreviousOwnerAckNote = row.OwnerAckNote,
            PreviousSnoozedUntil = row.SnoozedUntil,
        };
        db.OpenQuestionPromotions.Add(promotion);
        row.Status = "promised_followup";
        row.OwnerAckAt ??= now;
        row.SnoozedUntil = null;
        row.ResolvedAt = null;
        row.OwnerAckNote = Acknowledgement;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return new PromotionReceipt("created", row.Id, todo.Id, day, row.Status);
    }

    public static async Task<PromotionReceipt?> UndoAsync(AppDbContext db, int questionId, CancellationToken ct,
        long? expectedTodoId = null)
    {
        await using var tx = await BeginAsync(db, ct);
        var promotion = await db.OpenQuestionPromotions
            .Where(p => p.OpenQuestionId == questionId && p.ReversedAt == null)
            .OrderByDescending(p => p.Id)
            .FirstOrDefaultAsync(ct);
        if (promotion == null) return null;
        if (expectedTodoId.HasValue && promotion.TodoItemId != expectedTodoId)
            throw new PromotionConflictException("This follow-up now has a different task. Refresh before undoing.");
        await LockQuestionAsync(db, questionId, ct);
        var todo = promotion.TodoItemId is long id ? await LockTaskAsync(db, id, ct) : null;
        if (todo != null && !Untouched(todo, promotion))
            throw new PromotionConflictException("The task changed or its original state could not be verified, so it was kept.");

        if (todo != null) db.TodoItems.Remove(todo);
        var receipt = await ReverseAsync(db, promotion, ct);
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return receipt;
    }

    // An explicit delete in Plan is also a removal of this link. Keep the receipt
    // so a delayed retry cannot recreate the task after the owner deleted it.
    internal static async Task<bool> DeleteTaskAsync(AppDbContext db, long id, CancellationToken ct)
    {
        await using var tx = await BeginAsync(db, ct);
        var promotion = await db.OpenQuestionPromotions
            .SingleOrDefaultAsync(p => p.TodoItemId == id && p.ReversedAt == null, ct);
        if (promotion != null) await LockQuestionAsync(db, promotion.OpenQuestionId, ct);
        var todo = await LockTaskAsync(db, id, ct);
        if (todo == null) return false;
        db.TodoItems.Remove(todo);
        if (promotion != null) await ReverseAsync(db, promotion, ct);
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return true;
    }

    // A previous server may have removed the task without knowing about the
    // association. Reconcile only on explicit owner action, never on a read.
    internal static async Task ReconcileDeletedAsync(AppDbContext db, int questionId, CancellationToken ct)
    {
        var missing = await db.OpenQuestionPromotions.FirstOrDefaultAsync(
            p => p.OpenQuestionId == questionId && p.ReversedAt == null
                && !db.TodoItems.Any(t => t.Id == p.TodoItemId), ct);
        if (missing != null) await ReverseAsync(db, missing, ct);
    }

    static async Task<PromotionReceipt> ReverseAsync(AppDbContext db, OpenQuestionPromotion promotion, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        promotion.ReversedAt = now;
        promotion.Outcome = "reversed";
        promotion.TodoItemId = null;
        var row = await db.OpenQuestions.FirstOrDefaultAsync(q => q.Id == promotion.OpenQuestionId, ct);
        // Never undo a later acknowledgement or resolution. A synthetic owner
        // acknowledgement would make a subsequent snooze wake as a promise.
        if (row != null && row.OwnerAckAt == (promotion.PreviousOwnerAckAt ?? promotion.CreatedAt))
        {
            if (row.Status == "promised_followup" && row.OwnerAckNote == Acknowledgement
                && row.UpdatedAt == promotion.CreatedAt && row.ResolvedAt == null)
            {
                row.Status = "open";
                row.SnoozedUntil = promotion.PreviousSnoozedUntil;
            }
            if (row.Status != "promised_followup")
            {
                row.OwnerAckAt = promotion.PreviousOwnerAckAt;
                if (row.OwnerAckNote == Acknowledgement) row.OwnerAckNote = promotion.PreviousOwnerAckNote;
                row.UpdatedAt = now;
            }
        }
        return new PromotionReceipt("reversed", promotion.OpenQuestionId, null, promotion.PlannedFor, row?.Status);
    }

    internal static async Task<IDbContextTransaction?> BeginAsync(AppDbContext db, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null;
        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Share the planning lock with other task writes during create and undo.
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520901)", ct);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    // Provider refreshes and older clients do not take the planning advisory
    // lock. Lock their rows before comparing and hold through commit.
    internal static async Task LockQuestionAsync(AppDbContext db, int id, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM "OpenQuestions" WHERE "Id" = {id} FOR UPDATE""", ct);
        if (db.OpenQuestions.Local.FirstOrDefault(q => q.Id == id) is { } tracked)
            await db.Entry(tracked).ReloadAsync(ct);
    }

    static async Task<TodoItem?> LockTaskAsync(AppDbContext db, long id, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""SELECT "Id" FROM "TodoItems" WHERE "Id" = {id} FOR UPDATE""", ct);
            if (db.TodoItems.Local.FirstOrDefault(t => t.Id == id) is { } tracked)
                await db.Entry(tracked).ReloadAsync(ct);
        }
        return await db.TodoItems.FirstOrDefaultAsync(t => t.Id == id, ct);
    }

    static bool Eligible(OpenQuestion row, DateOnly day) =>
        row.Status == "open" && row.ResolvedAt == null && (row.SnoozedUntil == null || row.SnoozedUntil <= day);

    static bool Untouched(TodoItem todo, OpenQuestionPromotion promotion) =>
        todo.CompletedAt == null
        && todo.DueAt == null
        && !todo.IsPriority
        && todo.CreatedAt == promotion.CreatedAt
        && todo.SortOrder == promotion.CreatedSortOrder
        && todo.PlannedFor == promotion.PlannedFor
        && todo.Title == promotion.CreatedTitle
        && todo.Notes == promotion.CreatedNotes
        && todo.Priority == promotion.CreatedPriority
        && todo.Scope == promotion.CreatedScope;

    static async Task<PromotionReceipt> ReceiptAsync(AppDbContext db, OpenQuestionPromotion promotion, CancellationToken ct)
    {
        if (promotion.ReversedAt == null && !await db.TodoItems.AnyAsync(t => t.Id == promotion.TodoItemId, ct))
            throw new PromotionConflictException("The linked task was deleted. Refresh the follow-up before making changes.");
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
