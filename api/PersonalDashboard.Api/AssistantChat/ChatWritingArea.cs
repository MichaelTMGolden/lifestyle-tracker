using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.PractiseHubV2;

namespace PersonalDashboard.Api.AssistantChat;

/// <summary>
/// The scoped writing read for get_dashboard_details: active challenge runs with their current
/// step, the writing week (recorded vs credited) and open commitment reviews. Never the
/// owner's written responses, private preferences, evidence or profile content.
/// </summary>
internal static class ChatWritingArea
{
    internal static async Task<object> ReadAsync(AppDbContext db, ClientClock clock, CancellationToken ct)
    {
        var owner = (await PracticeOwner.OwnerAccessAsync(db, ct)).OwnerId;
        var runs = await db.PracticeRuns.AsNoTracking().Where(r => r.OwnerId == owner && r.State == "active")
            .OrderBy(r => r.RunKind != "programme").ThenBy(r => r.CreatedAt).Take(5).ToListAsync(ct);
        var runIds = runs.Select(r => r.Id).ToList();
        var steps = await db.PracticeStepSnapshots.AsNoTracking().Where(s => runIds.Contains(s.RunId) && s.State != "superseded").ToListAsync(ct);
        var challenges = runs.Select(r =>
        {
            var mine = steps.Where(s => s.RunId == r.Id).OrderBy(s => s.Position).ToList();
            var next = mine.FirstOrDefault(s => s.State == "open");
            return new
            {
                programme = r.ProgrammeId, r.Purpose, kind = r.RunKind, started = r.CreatedAt,
                stepsDone = mine.Count(s => s.State == "completed"), stepsTotal = mine.Count,
                currentStep = next is null ? null : new
                {
                    number = next.Position + 1, next.Area, next.Minutes, stoppingRule = ChatDashboardArea.Clip(next.StoppingRule, 300),
                    reviewGate = ChatDashboardArea.Clip(next.ReviewGate, 200), prompt = ChatDashboardArea.Clip(next.PromptText, 600) ?? next.PromptRef,
                },
            };
        }).ToList();

        var week = await PracticeWeek.BuildAsync(db, owner, clock.Today, ct);
        var writingWeek = week.Days.Select(d =>
        {
            var w = d.Sessions.Where(s => s.Instrument == "writing" && s.State != "void").ToList();
            return new
            {
                d.Date, recordedMinutes = w.Sum(s => s.RecordedSeconds ?? 0) / 60, untimedSessions = w.Count(s => s.RecordedSeconds is null),
                creditedMinutes = w.Sum(s => s.CreditedMinutes), sessions = w.Count,
                reasons = w.SelectMany(s => s.Reasons).Distinct().ToList(),
            };
        }).ToList();

        var reviews = await db.PracticeCommitments.AsNoTracking()
            .Where(c => c.OwnerId == owner && (c.State == "agreed" || c.State == "deferred"))
            .OrderBy(c => c.DueUtc).Take(5)
            .Select(c => new { c.DueUtc, c.State, deliverable = c.Deliverable, nextAction = c.NextAction }).ToListAsync(ct);

        return new
        {
            challenges, week = writingWeek,
            note = "Recorded and credited time are separate; credited minutes are already in the writing habit. Never add them together.",
            commitmentReviews = reviews.Select(c => new { c.DueUtc, c.State, deliverable = ChatDashboardArea.Clip(c.deliverable), nextAction = ChatDashboardArea.Clip(c.nextAction) }),
        };
    }
}
