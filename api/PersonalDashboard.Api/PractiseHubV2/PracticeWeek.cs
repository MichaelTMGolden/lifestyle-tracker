using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Seven local dates including today: what Practise Hub recorded and what the dashboard credited,
/// side by side, with the reason whenever the two differ. Read-only; credit itself flows only
/// through habit minutes (and from there through the /api/goals aggregation).
/// </summary>
public static class PracticeWeek
{
    public sealed record SessionLine(Guid SessionId, string Instrument, int? RecordedSeconds, bool Estimated, int CreditedMinutes,
        string State, List<string> Reasons);
    public sealed record DayLine(DateOnly Date, int RecordedSeconds, int UnknownSessions, int CreditedMinutes, List<SessionLine> Sessions);
    public sealed record WeekView(DateOnly From, DateOnly To, int RecordedSeconds, int CreditedMinutes, List<DayLine> Days);

    public static async Task<WeekView> BuildAsync(AppDbContext db, Guid owner, DateOnly today, CancellationToken ct = default)
    {
        var from = today.AddDays(-6);
        var sessions = await db.PracticeSessionRecords.AsNoTracking()
            .Where(s => s.OwnerId == owner && s.LocalDate >= from && s.LocalDate <= today).ToListAsync(ct);
        var ids = sessions.Select(s => s.Id).ToList();
        var allocations = await db.PracticeAllocations.AsNoTracking().Where(a => a.OwnerId == owner && ids.Contains(a.SessionId)).ToListAsync(ct);
        var byId = allocations.ToLookup(a => a.SessionId);
        var days = new List<DayLine>();
        for (var d = from; d <= today; d = d.AddDays(1))
        {
            var lines = sessions.Where(s => s.LocalDate == d).OrderBy(s => s.CreatedAt).Select(s =>
            {
                var mine = byId[s.Id].ToList();
                var credited = s.State == "void" ? 0 : mine.Where(a => a.State == "credited").Sum(a => a.CreditedMinutes + a.WorkoutCoveredMinutes);
                var reasons = new List<string>();
                if (s.State == "void") reasons.Add("void");
                if (s.RecordedSeconds is null) reasons.Add("duration_unknown");
                if (s.Estimated) reasons.Add("estimated");
                reasons.AddRange(mine.Where(a => a.Reason is not null).Select(a => a.Reason!));
                return new SessionLine(s.Id, s.PrimaryInstrument, s.RecordedSeconds, s.Estimated, credited, s.State, reasons.Distinct().ToList());
            }).ToList();
            days.Add(new DayLine(d, lines.Where(l => l.State != "void").Sum(l => l.RecordedSeconds ?? 0),
                lines.Count(l => l.State != "void" && l.RecordedSeconds is null), lines.Sum(l => l.CreditedMinutes), lines));
        }
        return new WeekView(from, today, days.Sum(x => x.RecordedSeconds), days.Sum(x => x.CreditedMinutes), days);
    }
}
