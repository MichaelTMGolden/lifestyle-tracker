using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.DayPlanning;
using PersonalDashboard.Api.Integrations;

namespace PersonalDashboard.Api.Endpoints;

internal sealed record GhostTrack(string Instrument, string Habit, string? Goal, string? NextStep,
    int MinutesToday, int WeekMinutes, int? SuggestedMinutes = null, [property: JsonIgnore] int? HabitId = null);
internal sealed record GhostExercise(string Title, int Minutes, string Why, bool Done);
internal sealed record GhostHub(DateOnly Day, string Goals, string Focus, GhostExercise[] Plan);
internal sealed record GhostCommand(Guid Id, string Kind, string? Text = null);
internal sealed record GhostExchange(int Version, GhostHub? Hub = null, GhostCommand? Command = null);
internal sealed record GhostContext(bool Enabled, int Version, DateOnly Day, GhostTrack[] Tracks,
    string[] Memories, string? Recommendation, GhostHub? Hub);
internal sealed class GhostPracticeException(string message) : InvalidOperationException(message);

// One owner. The existing session uploader gets no read access unless the owner enables
// this specific key. Only the mapped practice habits (guitar, voice, writing) and explicitly shared fields cross.
internal static class GhostPractice
{
    internal const string StateKey = "practisehub.ghost.v1";
    private const string IngestKey = PractiseHubEndpoints.IngestKeySecret;
    private sealed record Receipt(Guid Id, string Hash);
    private sealed record State(string KeyHash, bool Enabled, string[] Memories, string? Recommendation,
        GhostHub? Hub, DateTimeOffset? ReceivedAt, Receipt[] Recent);
    private static GhostContext Off(DateOnly day) => new(false, 1, day, [], [], null, null);
    private static readonly Regex Credentials = new(
        @"(?:sk-|xox[baprs]-|github_pat_|gh[pousr]_|AIza|AKIA|ya29\.)[\w.-]{8,}|\bbearer\s+\S+|-----BEGIN [\w ]*PRIVATE KEY|\b(?:password|passphrase|passcode|secret|token|api[_ -]?key|authorization|cookie|pd_auth)\b[""']?\s*(?:[:=]|is\s+)\s*\S+|[\w=-]{42,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static async Task<(string? Key, State? Saved)> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.AppSecrets.AsNoTracking().Where(s => s.Key == IngestKey || s.Key == StateKey)
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        if (!rows.TryGetValue(IngestKey, out var key)) return (null, null);
        if (!rows.TryGetValue(StateKey, out var payload)) return (key, null);
        if (SecretCrypto.Decrypt(payload) is not string json) return (key, null);
        try
        {
            var state = JsonSerializer.Deserialize<State>(json);
            return (key, state?.KeyHash == key ? state : null);
        }
        catch (JsonException) { return (key, null); }
    }

    internal static async Task<(bool Enabled, DateTimeOffset? ReceivedAt)> StatusAsync(AppDbContext db, CancellationToken ct)
    {
        var (_, state) = await LoadAsync(db, ct);
        return state is { Enabled: true } ? (true, state.ReceivedAt) : (false, null);
    }

    internal static async Task SetEnabledAsync(AppDbContext db, bool enabled, CancellationToken ct)
    {
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        var (key, saved) = await LoadAsync(db, ct);
        if (key == null) throw new GhostPracticeException("Connect Practise Hub first.");
        var state = saved ?? new State(key, false, [], null, null, null, []);
        if (state.Enabled != enabled)
            await StoreAsync(db, state with { Enabled = enabled, Hub = null, ReceivedAt = null }, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task StoreAsync(AppDbContext db, State state, CancellationToken ct)
    {
        var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(state));
        if (await db.AppSecrets.FindAsync([StateKey], ct) is { } row) row.Value = value;
        else db.AppSecrets.Add(new() { Key = StateKey, Value = value });
        await db.SaveChangesAsync(ct);
    }

    internal static async Task<GhostContext> ReadAsync(AppDbContext db, DateOnly day, CancellationToken ct)
    {
        var (_, state) = await LoadAsync(db, ct);
        return state is { Enabled: true } ? await BuildAsync(db, day, state, ct) : Off(day);
    }

    internal static async Task<GhostContext> ChangeAsync(AppDbContext db, DateOnly day, GhostCommand command, CancellationToken ct)
    {
        var result = await ExchangeAsync(db, day, new(1, Command: command), null, ct);
        if (!result.Enabled) throw new GhostPracticeException("Enable Shared Ghost in Settings → Connect → Practise Hub first.");
        return result;
    }

    internal static async Task<GhostContext> ExchangeAsync(AppDbContext db, DateOnly day, GhostExchange exchange,
        string? authenticatedKeyHash, CancellationToken ct)
    {
        if (exchange.Version != 1) throw new GhostPracticeException("Update Practise Hub to use Shared Ghost.");
        await using var tx = await SkillGoals.LockPlanningAsync(db);
        var (key, saved) = await LoadAsync(db, ct);
        if (saved is not { Enabled: true } || authenticatedKeyHash != null && authenticatedKeyHash != key)
            return Off(day);
        var state = saved;
        if (exchange.Hub is { } hub)
        {
            if (hub.Day != day || hub.Plan is not { Length: <= 8 })
                throw new GhostPracticeException("Send today's practice plan with up to eight exercises.");
            var clean = new GhostHub(day, Field(hub.Goals, 500), Field(hub.Focus, 240), hub.Plan.Select(e =>
                e is { Minutes: >= 1 and <= 240 }
                    ? new GhostExercise(Field(e.Title, 100, true), e.Minutes, Field(e.Why, 220), e.Done)
                    : throw new GhostPracticeException("Check the practice duration.")).ToArray());
            state = state with { Hub = clean, ReceivedAt = DateTimeOffset.UtcNow };
        }
        if (exchange.Command is { } command) state = Apply(state, command);
        if (state != saved) await StoreAsync(db, state, ct);
        var result = await BuildAsync(db, day, state, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static string Field(string? input, int limit, bool required = false)
    {
        var text = input?.Trim() ?? "";
        if (text.Length > limit || required && text.Length == 0)
            throw new GhostPracticeException($"Enter up to {limit} characters of practice text.");
        if (Credentials.IsMatch(text) || text.Any(c => char.IsControl(c) && !char.IsWhiteSpace(c)))
            throw new GhostPracticeException("Remove credentials and special control characters before sharing.");
        return Regex.Replace(text, @"\s+", " ");
    }

    private static State Apply(State state, GhostCommand command)
    {
        if (command.Id == Guid.Empty) throw new GhostPracticeException("Send a valid request ID.");
        var text = Field(command.Text, 300, command.Kind != "clear");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command)));
        if (state.Recent.FirstOrDefault(r => r.Id == command.Id) is { } prior)
            return prior.Hash == hash ? state : throw new GhostPracticeException("That request ID was already used.");
        var saved = state.Memories.Contains(text, StringComparer.OrdinalIgnoreCase);
        var next = command.Kind switch {
            "remember" when saved => state,
            "remember" when state.Memories.Length < 20 => state with { Memories = [.. state.Memories, text] },
            "remember" => throw new GhostPracticeException("Ghost has 20 practice memories. Forget one before adding another."),
            "forget" when saved => state with { Memories = state.Memories.Where(m =>
                !m.Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray() },
            "forget" => throw new GhostPracticeException("Use the exact practice memory from “Show my practice plan”."),
            "recommend" => state with { Recommendation = text },
            "clear" when text.Length == 0 => state with { Recommendation = null },
            _ => throw new GhostPracticeException("Unknown shared practice command.")
        };
        return next with { Recent = [new(command.Id, hash), .. state.Recent.Take(63)] };
    }

    private static async Task<GhostContext> BuildAsync(AppDbContext db, DateOnly day, State state, CancellationToken ct)
    {
        static string? Safe(string? text) => text == null || Credentials.IsMatch(text) ? null : text;
        var mapping = await PractiseHubEndpoints.ResolvedHabitsAsync(db);
        var ids = new[] { mapping.Guitar, mapping.Voice, mapping.Writing }.OfType<int>().Distinct().ToArray();
        var start = day.AddDays(-6);
        var habits = await db.Habits.AsNoTracking().Where(h => ids.Contains(h.Id) && !h.Archived)
            .Select(h => new {
                h.Id, h.Name,
                Today = h.Logs.Where(l => l.Date == day).Sum(l => (int?)l.Minutes) ?? 0,
                Done = h.Logs.Any(l => l.Date == day && l.Completed),
                Week = h.Logs.Where(l => l.Date >= start && l.Date <= day).Sum(l => (int?)l.Minutes) ?? 0
            }).ToListAsync(ct);
        var goals = await db.SkillGoals.AsNoTracking().Where(g => ids.Contains(g.HabitId) && g.Placement == "focus" && g.DoneOn == null)
            .Select(g => new { g.HabitId, g.Title, Step = g.Steps.Where(s => s.DoneOn == null)
                .OrderBy(s => s.Position).ThenBy(s => s.Id).Select(s => s.Title).FirstOrDefault() })
            .ToDictionaryAsync(g => g.HabitId, ct);
        // Never send the calendar, the brief or generated plan reasons to the desktop.
        // Only project the duration and ordering for these particular habits.
        var plan = await DayPlanService.ReadSavedAsync(db, day, ct);
        var order = new[] { plan.Selected }.Concat(plan.Pins).Concat(plan.Picks.Select(p => p.Id)).ToList();
        var tracks = new List<(int Rank, GhostTrack Track)>();
        foreach (var (instrument, id) in new[] { ("guitar", mapping.Guitar), ("voice", mapping.Voice), ("writing", mapping.Writing) })
        {
            if (id == null || habits.FirstOrDefault(h => h.Id == id) is not { } habit) continue;
            goals.TryGetValue(habit.Id, out var goal);
            var key = $"habit-{id}";
            var rank = habit.Done || plan.Deferred.Contains(key) ? -1 : order.IndexOf(key);
            var minutes = rank < 0 ? null : plan.Picks.FirstOrDefault(p => p.Id == key)?.Minutes;
            tracks.Add((rank < 0 ? int.MaxValue : rank, new(instrument, Safe(habit.Name) ?? instrument, Safe(goal?.Title), Safe(goal?.Step),
                habit.Today, habit.Week, minutes, habit.Id)));
        }
        var hub = state.Hub;
        if (hub != null && hub.Day != day) hub = hub with { Focus = "", Plan = [] };
        return new(true, 1, day, tracks.OrderBy(t => t.Rank).Select(t => t.Track).ToArray(),
            state.Memories, state.Recommendation, hub);
    }
}
