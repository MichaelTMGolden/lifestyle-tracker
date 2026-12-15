using System.Text.Json;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using PersonalDashboard.Api.Endpoints;
using PersonalDashboard.Api.Integrations;
using PersonalDashboard.Api.WorkBrief;

namespace PersonalDashboard.Api.DayPlanning;

internal sealed class DayPlanService(AppDbContext db, IHttpClientFactory clients, IConfiguration config,
    IWorkTokenSource tokens, ILogger<DayPlanService> logger)
{
    private const string Prefix = "day-plan.v1.";
    private const string FeedbackKey = "day-suggestions.feedback.v1";
    private static readonly SemaphoreSlim Writes = new(1, 1);

    internal static async Task<SavedPlan> ReadSavedAsync(AppDbContext db, DateOnly day, CancellationToken ct)
    {
        var key = Prefix + day.ToString("yyyy-MM-dd");
        var records = await db.AppSecrets.AsNoTracking().Where(x => x.Key == key || x.Key == FeedbackKey)
            .ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        var saved = records.TryGetValue(key, out var value) && SecretCrypto.Decrypt(value) is { } json &&
            JsonSerializer.Deserialize<SavedPlan>(json) is { } plan && plan.Day == day ? plan : new(day);
        if (records.TryGetValue(FeedbackKey, out var encrypted) && SecretCrypto.Decrypt(encrypted) is { } raw &&
            JsonSerializer.Deserialize<Dictionary<string, SuggestionFeedback>>(raw) is { } history)
            return saved with { Feedback = history.Where(x => x.Value.LastSkipped > day.AddDays(-30))
                .ToDictionary(x => x.Key, x => x.Value) };
        return saved;
    }

    private async Task SaveAsync(SavedPlan plan, bool feedbackChanged, CancellationToken ct)
    {
        var key = Prefix + plan.Day.ToString("yyyy-MM-dd");
        var rows = await db.AppSecrets.Where(x => x.Key.StartsWith(Prefix)).ToListAsync(ct);
        var row = rows.Find(x => x.Key == key);
        var value = SecretCrypto.Encrypt(JsonSerializer.Serialize(plan));
        if (row == null) db.AppSecrets.Add(new AppSecret { Key = key, Value = value });
        else row.Value = value;
        if (feedbackChanged)
        {
            var history = plan.Feedback.OrderByDescending(x => x.Value.PauseUntil > plan.Day)
                .ThenByDescending(x => x.Value.LastSkipped).Take(256).ToDictionary(x => x.Key, x => x.Value);
            var feedback = SecretCrypto.Encrypt(JsonSerializer.Serialize(history));
            if (await db.AppSecrets.FindAsync([FeedbackKey], ct) is { } current) current.Value = feedback;
            else db.AppSecrets.Add(new AppSecret { Key = FeedbackKey, Value = feedback });
        }
        // Allow both local and Dublin dates while travelling without accumulating a plan history.
        db.AppSecrets.RemoveRange(rows.Where(x => x.Key != key &&
            DateOnly.TryParseExact(x.Key[Prefix.Length..], "yyyy-MM-dd", out var day)
            && day < plan.Day.AddDays(-1)));
        await db.SaveChangesAsync(ct);
    }

    // A minute-by-minute plan read can reuse a recent tracker check. Agent claims, completions
    // and promises are applied afterwards on every read so they are never frozen in this cache.
    private sealed class StatusCache
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal WorkBriefResult? Checked;
        internal DateTimeOffset Expires;
    }

    private static readonly ConditionalWeakTable<IConfiguration, StatusCache> Trackers = new();
    private async Task<WorkBriefResult?> CheckedAsync(WorkBriefResult? brief, CancellationToken ct)
    {
        if (brief == null || brief.Day != WorkBriefGenerator.Today || brief.RefreshedAt == null) return brief;
        var cache = Trackers.GetOrCreateValue(config);
        await cache.Gate.WaitAsync(ct);
        try
        {
            if (cache.Checked?.RefreshedAt == brief.RefreshedAt && cache.Expires > DateTimeOffset.UtcNow)
                return cache.Checked;
            var result = await BriefActionStatus.RecheckAsync(brief, clients, config, ct, TimeSpan.FromSeconds(4));
            cache.Checked = result;
            cache.Expires = DateTimeOffset.UtcNow.AddMinutes(2);
            return result;
        }
        finally { cache.Gate.Release(); }
    }

    private async Task<PlanInputs> InputsAsync(ClientClock clock, SavedPlan plan, CancellationToken ct)
    {
        var saved = await DailyBriefRefresh.ReadSnapshotAsync(db, ct);
        var brief = await WorkBriefEndpoints.VisibleAsync(await CheckedAsync(saved?.Brief, ct), db, ct);
        var inputs = await DayPlanReader.ReadAsync(db, clients, config, clock, brief, ct, tokens, saved: plan);
        // The scheduled source refresh has a ten-minute timeout. Allow it to commit before
        // a phone opening Today at 08:00 can spend the day's single automatic ranking.
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, WorkCalendar.Dublin);
        var waiting = (local.Hour == 8 && local.Minute < 10 || DailyBriefRefresh.InProgress) &&
            (saved == null || !DailyBriefSchedule.MorningCovered(clock.UtcNow, saved.Brief));
        return inputs with { AwaitingBrief = waiting };
    }

    internal async Task<DayView> ReadAsync(ClientClock clock, CancellationToken ct)
    {
        var saved = await ReadSavedAsync(db, clock.Today, ct);
        var input = await InputsAsync(clock, saved, ct);
        return DayPlan.Build(input, saved, clock);
    }

    // Only the morning job (or a catch-up after deployment) and explicit replan invoke the model.
    // The lock also serializes device edits and simultaneous cold starts across Render instances.
    internal async Task<DayView?> WriteAsync(ClientClock clock, DayAction action, CancellationToken ct)
    {
        if (action.Day != clock.Today) return null;
        await Writes.WaitAsync(ct);
        try
        {
            await using var tx = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
            if (tx != null)
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(71520917)", ct);
            var saved = await ReadSavedAsync(db, clock.Today, ct);
            var before = saved.Feedback;
            var input = await InputsAsync(clock, saved, ct);
            var view = DayPlan.Build(input, saved, clock);
            var now = new DateTimeOffset(clock.UtcNow);
            string? message = null;
            if (action.Action is "ensure" or "replan")
            {
                if (action.Action == "ensure" && !view.NeedsPlan) return view;
                if (action.Action == "replan" && saved.LastAttempt > now.AddSeconds(-45))
                    return view with { Message = "Just planned. Try again in a minute." };
                if (input.Candidates.Count == 0) return view with { Message = "Nothing left to plan today." };
                var context = input with {
                    LightDayMode = input.LightDayMode ?? (saved.Lighter ? "light" : null),
                    Candidates = input.Candidates.Where(c => !DayPlan.Snoozed(saved, c)).ToList()
                };
                if (context.Candidates.Count == 0) return view with { Message = "All remaining items are set aside." };
                var picks = await DayPlanAi.RankAsync(clients, config, context, clock, ct,
                    () => GhostPractice.ReadAsync(db, clock.Today, ct));
                saved = saved with { LastAttempt = now };
                if (picks.Count != 0)
                {
                    saved = saved with {
                        Picks = picks.ToArray(), GeneratedAt = now,
                        Fingerprints = context.Candidates.ToDictionary(c => c.Id, DayPlan.Stamp),
                        Selected = action.Action == "replan" ? null : saved.Selected,
                        KeepCurrent = null
                    };
                    if (action.Action == "replan") message = "AI plan updated.";
                }
                else
                {
                    logger.LogWarning("No AI day ranking available for {Day}. Keeping existing priorities.", clock.Today);
                    message = saved.GeneratedAt == null ? "AI unavailable. Using dashboard priorities." : "AI unavailable. Kept the previous plan.";
                }
            }
            else
            {
                var adjusted = DayPlan.Adjust(saved, view, action, now);
                if (adjusted == null) return null;
                saved = adjusted;
                if (action.Action == "usual")
                {
                    var lightRow = await db.LightDays.FindAsync([clock.Today], ct);
                    if (lightRow != null)
                    {
                        db.LightDays.Remove(lightRow);
                        await db.SaveChangesAsync(ct);
                    }
                    input = input with { LightDayMode = null };
                }
                message = action.Action switch
                {
                    "defer" => "Snoozed for today. Restore it in Plan.",
                    "pause" => "Paused for a week. Restore it in Plan.",
                    "restore" => "Back in your suggestions.",
                    _ => null
                };
            }
            await SaveAsync(saved, !ReferenceEquals(before, saved.Feedback), ct);
            if (tx != null) await tx.CommitAsync(ct);
            return DayPlan.Build(input, saved, clock) with { Message = message };
        }
        finally { Writes.Release(); }
    }

    internal async Task MorningAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var zone = WorkCalendar.Dublin;
        var clock = new ClientClock(-(int)zone.GetUtcOffset(now).TotalMinutes) { DeviceZone = zone, UtcNow = now };
        var plan = await WriteAsync(clock, new("ensure", clock.Today), ct);
        logger.LogInformation("Day planning completed. AI ranking available: {Ranked}", plan?.GeneratedAt != null);
    }

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/day-plan", async (DayPlanService service, HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await service.ReadAsync(ClientClock.From(ctx.Request), ct));
        });
        api.MapPost("/day-plan", async (DayAction action, DayPlanService service, HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            var result = await service.WriteAsync(ClientClock.From(ctx.Request), action, ct);
            return result == null
                ? Results.Conflict(new {error = "Your day has changed. Check the latest plan and try again."})
                : Results.Ok(result);
        });
    }
}
