using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.Pillars;

namespace PersonalDashboard.Api.Endpoints;

public record DeckModeInput(string Mode, DateOnly? WeekStart = null, string? Notes = null);
public record DeckClaimInput(int TemplateId, int Delta = 1, DateOnly? WeekStart = null);
public record DeckTemplateInput(
    string Title,
    string? PillarKey = null,
    int? HabitId = null,
    string AutoMatchKind = "manual",
    int TargetCount = 1,
    int TargetMinutes = 30,
    int TravelTargetCount = 1,
    int DeloadTargetCount = 1,
    int SortOrder = 10);

public record DeckCardView(
    int Id,
    string Title,
    string? PillarKey,
    int? HabitId,
    string AutoMatchKind,
    int TargetCount,
    int EffectiveTarget,
    int TargetMinutes,
    int AutoClaimedCount,
    int ManualClaimedCount,
    int CompletedCount,
    bool IsComplete,
    bool InSeason);

public record WeeklyDeckResponse(
    DateOnly WeekStart,
    DateOnly WeekEnd,
    string Mode,
    string? Notes,
    int CompletedSessions,
    int TotalTargetSessions,
    List<DeckCardView> Cards);

/// <summary>
/// Nomad-proof Monday-resetting Weekly Session Deck replacing rigid hourly timetables.
/// Auto-claims Push/Pull/Legs workouts (Hevy), Runs (Garmin/Strava), and Habit logs, with 1-tap Normal | Travel | Deload modes.
/// </summary>
public static class WeeklyDeckEndpoints
{
    public static void MapWeeklyDeckEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/deck/week", async (AppDbContext db, HttpRequest req, DateOnly? weekStart = null) =>
        {
            var today = ClientClock.From(req).Today;
            var ws = weekStart ?? HabitCadencePolicy.WeekStart(today);
            var dayOf = await WorkoutStore.UserDayAsync(db, ClientClock.From(req).OffsetMinutes);
            return Results.Ok(await BuildDeckAsync(db, HabitCadencePolicy.WeekStart(ws), dayOf));
        });

        api.MapPut("/deck/week/mode", async (DeckModeInput body, AppDbContext db, HttpRequest req) =>
        {
            var mode = (body.Mode ?? "").Trim().ToLowerInvariant();
            if (mode is not ("normal" or "travel" or "deload"))
                return Results.BadRequest(new { message = "Mode must be normal, travel, or deload." });

            var today = ClientClock.From(req).Today;
            var ws = HabitCadencePolicy.WeekStart(body.WeekStart ?? today);
            var row = await db.WeeklyDeckWeeks.FirstOrDefaultAsync(w => w.WeekStart == ws);
            if (row is null)
            {
                row = new WeeklyDeckWeek { WeekStart = ws };
                db.WeeklyDeckWeeks.Add(row);
            }
            row.Mode = mode;
            if (body.Notes is not null) row.Notes = body.Notes.Trim();
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var dayOf = await WorkoutStore.UserDayAsync(db, ClientClock.From(req).OffsetMinutes);
            return Results.Ok(await BuildDeckAsync(db, ws, dayOf));
        });

        api.MapPost("/deck/week/claim", async (DeckClaimInput body, AppDbContext db, HttpRequest req) =>
        {
            var today = ClientClock.From(req).Today;
            var ws = HabitCadencePolicy.WeekStart(body.WeekStart ?? today);
            var row = await db.WeeklyDeckWeeks.FirstOrDefaultAsync(w => w.WeekStart == ws);
            if (row is null)
            {
                row = new WeeklyDeckWeek { WeekStart = ws, Mode = "normal", ManualClaimsJson = "{}" };
                db.WeeklyDeckWeeks.Add(row);
            }

            var claims = ParseClaims(row.ManualClaimsJson);
            var key = body.TemplateId.ToString();
            var next = Math.Max(0, claims.GetValueOrDefault(key) + body.Delta);
            claims[key] = next;
            row.ManualClaimsJson = JsonSerializer.Serialize(claims);
            row.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var dayOf = await WorkoutStore.UserDayAsync(db, ClientClock.From(req).OffsetMinutes);
            return Results.Ok(await BuildDeckAsync(db, ws, dayOf));
        });

        api.MapPost("/deck/templates", async (DeckTemplateInput body, AppDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(body.Title))
                return Results.BadRequest(new { message = "Title required." });
            var item = new WeeklyDeckTemplateItem
            {
                Title = body.Title.Trim(),
                PillarKey = body.PillarKey,
                HabitId = body.HabitId,
                AutoMatchKind = body.AutoMatchKind,
                TargetCount = Math.Clamp(body.TargetCount, 1, 14),
                TargetMinutes = Math.Clamp(body.TargetMinutes, 5, 240),
                TravelTargetCount = Math.Clamp(body.TravelTargetCount, 0, 14),
                DeloadTargetCount = Math.Clamp(body.DeloadTargetCount, 0, 14),
                SortOrder = body.SortOrder,
                IsActive = true,
            };
            db.WeeklyDeckTemplateItems.Add(item);
            await db.SaveChangesAsync();
            return Results.Created($"/api/deck/templates/{item.Id}", item);
        });

        api.MapDelete("/deck/templates/{id:int}", async (int id, AppDbContext db) =>
        {
            var item = await db.WeeklyDeckTemplateItems.FindAsync(id);
            if (item is null) return Results.NotFound();
            item.IsActive = false;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    public static async Task<WeeklyDeckResponse> BuildDeckAsync(
        AppDbContext db, DateOnly weekStart, Func<DateTimeOffset, DateOnly> dayOf, CancellationToken ct = default)
    {
        var weekEnd = weekStart.AddDays(6);
        var templates = await db.WeeklyDeckTemplateItems.AsNoTracking()
            .Where(t => t.IsActive)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Id)
            .ToListAsync(ct);

        var state = await db.WeeklyDeckWeeks.AsNoTracking()
            .FirstOrDefaultAsync(w => w.WeekStart == weekStart, ct);
        var mode = state?.Mode ?? "normal";
        var claims = ParseClaims(state?.ManualClaimsJson);

        // Fetch workouts with generous +-1 day UTC buffer and group into user's local week [weekStart, weekEnd]
        var winStartUtc = new DateTimeOffset(weekStart.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var winEndUtc = new DateTimeOffset(weekEnd.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var workouts = (await db.Workouts.AsNoTracking()
            .Include(w => w.Sets)
            .Where(w => w.StartedAt >= winStartUtc && w.StartedAt < winEndUtc)
            .ToListAsync(ct))
            .Where(w => { var d = dayOf(w.StartedAt); return d >= weekStart && d <= weekEnd; })
            .ToList();

        var overrides = (await db.ExerciseClassifications.AsNoTracking().ToListAsync(ct))
            .ToDictionary(e => e.NormalizedName, e => e, StringComparer.OrdinalIgnoreCase);

        var logs = await db.HabitLogs.AsNoTracking()
            .Where(l => l.Date >= weekStart && l.Date <= weekEnd && (l.Completed || l.Minutes > 0))
            .ToListAsync(ct);

        // Determine active season habits so cards can flag InSeason
        var activeSeason = await db.Seasons.AsNoTracking()
            .Where(s => s.StartsOn <= weekEnd && (s.EndsOn == null || s.EndsOn >= weekStart))
            .OrderByDescending(s => s.StartsOn)
            .FirstOrDefaultAsync(ct);
        var seasonHabitIds = activeSeason?.HabitIds.ToHashSet() ?? [];

        var pushWorkouts = 0;
        var pullWorkouts = 0;
        var legsWorkouts = 0;
        var runWorkouts = 0;

        foreach (var w in workouts)
        {
            var norm = WorkoutStore.NormalizeType(w.Type);
            if (string.Equals(norm, "Run", StringComparison.OrdinalIgnoreCase))
            {
                runWorkouts++;
                continue;
            }
            if (string.Equals(norm, "Strength", StringComparison.OrdinalIgnoreCase))
            {
                var pplCounts = new Dictionary<string, int> { ["push"] = 0, ["pull"] = 0, ["legs"] = 0 };
                foreach (var s in w.Sets)
                {
                    if (string.Equals(s.Kind, "warmup", StringComparison.OrdinalIgnoreCase)) continue;
                    var cls = ExerciseClassifier.Classify(s.Exercise, overrides);
                    if (pplCounts.ContainsKey(cls.PplGroup)) pplCounts[cls.PplGroup]++;
                }
                var t = (w.Title ?? "").ToLowerInvariant();
                if (pplCounts.Values.Sum() == 0)
                {
                    if (t.Contains("push")) pushWorkouts++;
                    else if (t.Contains("pull")) pullWorkouts++;
                    else if (t.Contains("leg")) legsWorkouts++;
                }
                else
                {
                    if (pplCounts["push"] > 0 && pplCounts["push"] >= pplCounts["pull"] && pplCounts["push"] >= pplCounts["legs"]) pushWorkouts++;
                    else if (pplCounts["pull"] > 0 && pplCounts["pull"] >= pplCounts["legs"]) pullWorkouts++;
                    else if (pplCounts["legs"] > 0) legsWorkouts++;
                }
            }
        }

        var cards = new List<DeckCardView>(templates.Count);
        foreach (var t in templates)
        {
            var effectiveTarget = mode switch
            {
                "travel" => t.TravelTargetCount,
                "deload" => t.DeloadTargetCount,
                _ => t.TargetCount,
            };

            var autoCount = t.AutoMatchKind switch
            {
                "hevy_push" => pushWorkouts,
                "hevy_pull" => pullWorkouts,
                "hevy_legs" => legsWorkouts,
                "run" => runWorkouts,
                "habit_log" when t.HabitId is int hid =>
                    logs.Where(l => l.HabitId == hid && (l.Completed || l.Minutes >= Math.Min(10, t.TargetMinutes)))
                        .Select(l => l.Date).Distinct().Count(),
                _ => 0,
            };

            var manualCount = claims.GetValueOrDefault(t.Id.ToString());
            var completed = autoCount + manualCount;
            var inSeason = seasonHabitIds.Count == 0 || (t.HabitId is int shid && seasonHabitIds.Contains(shid));

            cards.Add(new DeckCardView(
                t.Id, t.Title, t.PillarKey, t.HabitId, t.AutoMatchKind,
                t.TargetCount, effectiveTarget, t.TargetMinutes,
                autoCount, manualCount, completed,
                effectiveTarget > 0 ? completed >= effectiveTarget : true,
                inSeason));
        }

        var totalTarget = cards.Sum(c => c.EffectiveTarget);
        var completedSessions = cards.Sum(c => Math.Min(c.EffectiveTarget, c.CompletedCount));

        return new WeeklyDeckResponse(weekStart, weekEnd, mode, state?.Notes, completedSessions, totalTarget, cards);
    }

    private static Dictionary<string, int> ParseClaims(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new(); }
        catch { return new(); }
    }
}
