namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// Pure time-credit arithmetic (Ghostie Practice Time §3 rules 1-2). Recorded time is the
/// union of timed segments plus untimed contributions; an explicit edited total supersedes
/// the segments; credit rounds half up to whole minutes; unknown time is not zero.
/// </summary>
public static class PracticeCredit
{
    public sealed record Piece(DateTimeOffset? StartUtc, DateTimeOffset? EndUtc, int? Seconds);

    /// <summary>Recorded seconds, or null when nothing about the duration is known.</summary>
    public static int? RecordedSeconds(IEnumerable<Piece> pieces, int? editedTotalSeconds)
    {
        if (editedTotalSeconds is int edited) return Math.Max(0, edited);
        var known = false;
        long untimed = 0;
        var spans = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var p in pieces)
        {
            if (p.StartUtc is { } s && p.EndUtc is { } e && e >= s) { spans.Add((s, e)); known = true; }
            else if (p.Seconds is int secs) { untimed += Math.Max(0, secs); known = true; }
        }
        if (!known) return null;
        long timed = 0;
        DateTimeOffset? curStart = null, curEnd = null;
        foreach (var (s, e) in spans.OrderBy(x => x.Start))
        {
            if (curEnd is null || s > curEnd) { if (curEnd is not null) timed += (long)(curEnd.Value - curStart!.Value).TotalSeconds; (curStart, curEnd) = (s, e); }
            else if (e > curEnd) curEnd = e;
        }
        if (curEnd is not null) timed += (long)(curEnd.Value - curStart!.Value).TotalSeconds;
        return (int)Math.Min(int.MaxValue, timed + untimed);
    }

    /// <summary>Whole minutes, half up: 29 s → 0, 30 s → 1, 89 s → 1, 90 s → 2. Unknown credits nothing.</summary>
    public static int CreditedMinutes(int? recordedSeconds) => recordedSeconds is int s ? (s + 30) / 60 : 0;
}
