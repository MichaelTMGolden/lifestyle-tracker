using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.AssistantChat;

public sealed partial class ChatActions
{
    // One encrypted pointer for this single-owner dashboard. Keep it in the same transaction
    // as the practice write. Neither transcript text nor a model can select a session to edit.
    private const string LastPracticeKey = "assistant.latest-practice.v1";
    private const string EditLog = "edit_practice";
    private sealed record LastPractice(Guid ConversationId, Guid RequestId, int SessionId, int HabitId,
        int? GoalId, DateOnly Day, long LogId, int PriorTotal, bool? PriorDone, int Minutes,
        int? BeforeCorrection = null, Guid? EditedRequest = null, int? RequestedMinutes = null);

    private static string ProtectPractice(LastPractice receipt) =>
        SecretCrypto.Encrypt(JsonSerializer.Serialize(receipt));

    private async Task RememberPracticeAsync(Proposal p, FocusSession session, HabitLog? before, CancellationToken ct)
    {
        if (p.ConversationId is not Guid chat || chat == Guid.Empty) return;
        var logId = before?.Id ?? await db.HabitLogs.AsNoTracking()
            .Where(l => l.HabitId == p.HabitId && l.Date == p.Day).Select(l => l.Id).SingleAsync(ct);
        var value = ProtectPractice(new(chat, p.Id, session.Id, p.HabitId, p.GoalId, p.Day, logId,
            before?.Minutes ?? 0, before?.Completed, session.Minutes));
        var row = await db.AppSecrets.FindAsync([LastPracticeKey], ct);
        if (row == null) db.AppSecrets.Add(new() { Key = LastPracticeKey, Value = value });
        else row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    internal async Task<ChatReply> EditPracticeAsync(ChatRequest input, PracticeEdit edit, ClientClock clock, CancellationToken ct)
    {
        const string noTarget = "I can only change a practice entry right after you log it in this chat. Nothing changed.";
        const string stale = "That practice entry has changed or is no longer the latest. Check the habit’s entries before editing it. Nothing changed.";
        if (input.RequestId is not Guid requestId || input.PreviousRequestId is not Guid target ||
            input.ConversationId is not Guid chat || chat == Guid.Empty || target == Guid.Empty ||
            requestId == target || input.Messages is not { Count: >= 3 }) return new(noTarget);
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        var row = await db.AppSecrets.FindAsync([LastPracticeKey], ct);
        if (row == null || SecretCrypto.Decrypt(row.Value) is not string json ||
            JsonSerializer.Deserialize<LastPractice>(json) is not { } last || last.ConversationId != chat)
            return new(noTarget);
        if (last.RequestId == requestId && last.EditedRequest == target && last.RequestedMinutes == edit.Minutes)
            return new("That practice change was already saved.", AppliedKind: Log);
        if (last.RequestId != target || last.Minutes == 0 || last.Day != clock.Today) return new(noTarget);
        if (edit.Minutes == null && last.EditedRequest != null && last.RequestedMinutes == null)
            return new("I already undid the correction. I left the original session in place.");
        // A validation error keeps the previous turn selected so the user can fix the draft.
        if (edit.Minutes is < 1 or > 1440)
            throw new ChatException("Choose 1 to 1,440 minutes, or say “undo that” to reverse the last change.", 422);
        if (await db.AppliedRequests.AnyAsync(r => r.Id == requestId, ct)) return new(stale);

        var habit = await db.Habits.AsNoTracking().SingleOrDefaultAsync(h => h.Id == last.HabitId && !h.Archived, ct);
        if (habit == null || await db.FocusSessions.AnyAsync(s => s.Id > last.SessionId, ct)) return new(stale);
        if (await db.HabitTimers.AnyAsync(t => t.HabitId == last.HabitId, ct))
            return new("There’s a timer running for this habit. I left the previous session unchanged.");
        var session = await db.FocusSessions.SingleOrDefaultAsync(s => s.Id == last.SessionId, ct);
        if (session == null || session.StartedAt != null || session.HabitId != last.HabitId ||
            session.SkillGoalId != last.GoalId || session.Minutes != last.Minutes) return new(stale);
        var log = await FocusPractice.ReadDayForUpdateAsync(db, last.HabitId, last.Day, ct);
        if (log == null || log.Id != last.LogId || !log.Completed || log.Minutes != last.PriorTotal + last.Minutes)
            return new(stale);

        var minutes = edit.Minutes ?? last.BeforeCorrection ?? 0;
        var delta = minutes - last.Minutes;
        if (delta == 0) return new($"That {habit.Name} session is already {minutes} min. Nothing changed.");
        if (last.GoalId is int goalId)
        {
            var goal = await db.SkillGoals.SingleOrDefaultAsync(g => g.Id == goalId && g.HabitId == last.HabitId, ct);
            if (goal == null || goal.InvestedMinutes < last.Minutes) return new(stale);
            goal.InvestedMinutes += delta;
        }
        if (minutes == 0)
        {
            db.FocusSessions.Remove(session);
            if (last.PriorDone == null) db.HabitLogs.Remove(log);
            else (log.Minutes, log.Completed) = (last.PriorTotal, last.PriorDone.Value);
        }
        else
        {
            session.Minutes = minutes;
            log.Minutes = last.PriorTotal + minutes;
        }
        row.Value = ProtectPractice(last with {
            RequestId = requestId, EditedRequest = target, RequestedMinutes = edit.Minutes, Minutes = minutes,
            BeforeCorrection = edit.Minutes == null ? null : last.Minutes
        });
        db.AppliedRequests.Add(new() { Id = requestId, AppliedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        await RecordDashboardWorkAsync(new(requestId, EditLog, last.Day, clock.UtcNow), clock.UtcNow, ct);
        await tx.CommitAsync(ct);
        var reply = minutes == 0 ? $"Removed the {last.Minutes} min {habit.Name} entry." :
            edit.Minutes == null ? $"Undid the correction. {habit.Name} is back to {minutes} min for that session." :
            $"Changed {habit.Name} from {last.Minutes} to {minutes} min for that session.";
        return new($"{reply} Today’s total is {last.PriorTotal + minutes} min.", AppliedKind: Log);
    }
}
