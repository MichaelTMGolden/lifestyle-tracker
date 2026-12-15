using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Challenges;
using PersonalDashboard.Api.Data;
using PersonalDashboard.Api.Domain;
using static PersonalDashboard.Api.AssistantChat.ChatDashboardArea;

namespace PersonalDashboard.Api.AssistantChat;

internal static class ChatDashboardExtras
{
    internal static async Task<object> ReadAsync(AppDbContext db, ClientClock clock, string area, string query,
        DateOnly from, DateOnly to, int offset, CancellationToken ct)
    {
        switch (area)
        {
            case "challenges":
                var challenges = await db.Challenges.AsNoTracking().Where(c => c.Name.ToLower().Contains(query))
                    .OrderBy(c => c.Archived).ThenBy(c => c.Completed).ThenBy(c => c.Id)
                    .Skip(offset).Take(PageSize + 1).Select(c => new Challenge {
                        Name = c.Name, Mode = c.Mode, Kind = c.Kind, Target = c.Target, Unit = c.Unit, Strict = c.Strict,
                        StartDate = c.StartDate, TargetDate = c.TargetDate, Completed = c.Completed, Archived = c.Archived,
                        Entries = c.Entries.Select(e => new ChallengeEntry { Date = e.Date, Amount = e.Amount, IsSlip = e.IsSlip, Label = e.Label }).ToList()
                    }).ToListAsync(ct);
                return Slice(challenges.Select(c => new {
                    name = Clip(c.Name), mode = c.Mode.ToString(), kind = ChallengeProgress.NormalizeKind(c.Kind), c.Target, unit = Clip(c.Unit), c.Strict,
                    c.StartDate, c.TargetDate, c.Completed, c.Archived, progress = ChallengeProgress.Compute(c, clock.Today)
                }).ToArray(), offset);
            case "seasons":
                var seasons = await db.Seasons.AsNoTracking().Where(s => s.StartsOn <= to && (s.EndsOn == null || s.EndsOn >= from) &&
                        (s.Name == null ? query == "" : s.Name.ToLower().Contains(query)))
                    .OrderByDescending(s => s.StartsOn).ThenBy(s => s.Id).Skip(offset).Take(PageSize + 1)
                    .Select(s => new { s.Name, s.StartsOn, s.EndsOn, s.HabitIds }).ToListAsync(ct);
                var ids = seasons.SelectMany(s => s.HabitIds).Distinct().ToArray();
                var habitNames = await db.Habits.AsNoTracking().Where(h => ids.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
                return Slice(seasons.Select(s => new { name = Clip(s.Name), s.StartsOn, s.EndsOn,
                    habits = s.HabitIds.Where(habitNames.ContainsKey).Take(100).Select(id => Clip(habitNames[id])),
                    habitsTruncated = s.HabitIds.Count > 100 }).ToArray(), offset);
            case "bingo":
                return await PageAsync(db.BingoSquares.AsNoTracking().Where(s => s.Board!.Year >= from.Year && s.Board.Year <= to.Year &&
                        s.Label != "" && (s.Label.ToLower().Contains(query) || (s.Board.Title != null && s.Board.Title.ToLower().Contains(query))))
                    .OrderByDescending(s => s.Board!.Year).ThenBy(s => s.BoardId).ThenBy(s => s.Position)
                    .Select(s => new { s.Board!.Year, board = Clip(s.Board.Title), s.Position, label = Clip(s.Label),
                        note = Clip(s.Note), s.Completed, s.CompletedAt }), offset, ct);
            case "music":
                var start = clock.TodayStartUtc.AddDays(from.DayNumber - clock.Today.DayNumber);
                var end = clock.TodayEndUtc.AddDays(to.DayNumber - clock.Today.DayNumber);
                return await PageAsync(db.MusicPlays.AsNoTracking().Where(p => p.PlayedAt >= start && p.PlayedAt < end &&
                        (p.TrackName.ToLower().Contains(query) || p.Artist.ToLower().Contains(query)))
                    .OrderByDescending(p => p.PlayedAt).ThenByDescending(p => p.Id)
                    .Select(p => new { track = Clip(p.TrackName), artist = Clip(p.Artist), album = Clip(p.Album), p.PlayedAt, p.DurationMs }), offset, ct);
            case "alerts":
                return await PageAsync(db.Alerts.AsNoTracking().Where(a => a.ForDate >= from && a.ForDate <= to &&
                        a.Status != "Dismissed" && (a.Title.ToLower().Contains(query) || a.Kind.ToLower().Contains(query)))
                    .OrderByDescending(a => a.ForDate).ThenByDescending(a => a.Id)
                    .Select(a => new { a.ForDate, kind = Clip(a.Kind), severity = Clip(a.Severity), title = Clip(a.Title), detail = Clip(a.Detail) }), offset, ct);
            case "saved_foods":
                return await PageAsync(db.SavedFoods.AsNoTracking().Where(f => f.Name.ToLower().Contains(query))
                    .OrderByDescending(f => f.Favorite).ThenBy(f => f.Name).ThenBy(f => f.Id)
                    .Select(f => new { name = Clip(f.Name), brand = Clip(f.Brand), serving = Clip(f.ServingDescription),
                        f.DefaultQuantity, f.Grams, f.Calories, f.ProteinG, f.FatG, f.CarbsG, f.Favorite }), offset, ct);
            case "meals":
                return await PageAsync(db.QuickMeals.AsNoTracking().Where(m => m.Name.ToLower().Contains(query))
                    .OrderBy(m => m.Name).ThenBy(m => m.Id).Select(m => new { name = Clip(m.Name), m.UseCount,
                        ingredients = m.Items.OrderBy(i => i.Id).Take(24).Select(i => new { name = Clip(i.Name), i.Quantity, i.Grams }).ToList(),
                        ingredientsTruncated = m.Items.Count > 24 }), offset, ct);
            default: throw new ArgumentOutOfRangeException(nameof(area));
        }
    }
}
