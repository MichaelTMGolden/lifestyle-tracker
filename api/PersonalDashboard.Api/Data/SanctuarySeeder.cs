using Microsoft.EntityFrameworkCore;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Data;

/// <summary>Additive idempotent seeding for the 4-pillar Sanctuary, Weekly Session Deck, HRV samples, and Song Vault.</summary>
public static class SanctuarySeeder
{
    public static async Task SeedRealScaffoldAsync(AppDbContext db, CancellationToken ct = default)
    {
        var habits = await db.Habits.ToListAsync(ct);

        Habit? FindByNames(params string[] names) =>
            habits.FirstOrDefault(h =>
                names.Any(n => string.Equals(h.Name.Trim(), n, StringComparison.OrdinalIgnoreCase)));

        var changed = false;

        var singing = FindByNames("Singing", "Vocals", "Voice");
        if (singing is not null && string.IsNullOrWhiteSpace(singing.PillarKey))
        {
            singing.PillarKey = "singing";
            changed = true;
        }

        var guitar = FindByNames("Guitar", "Guitar Practice");
        if (guitar is not null && string.IsNullOrWhiteSpace(guitar.PillarKey))
        {
            guitar.PillarKey = "guitar";
            changed = true;
        }

        var writing = FindByNames("Writing", "Songwriting", "Lyrics");
        if (writing is not null && string.IsNullOrWhiteSpace(writing.PillarKey))
        {
            writing.PillarKey = "writing";
            changed = true;
        }

        var athleticism = habits.FirstOrDefault(h => h.PillarKey == "athleticism")
            ?? FindByNames("Athleticism", "Training", "Workout", "Strength", "Exercise");
        if (athleticism is not null)
        {
            if (string.IsNullOrWhiteSpace(athleticism.PillarKey))
            {
                athleticism.PillarKey = "athleticism";
                changed = true;
            }
        }
        else
        {
            athleticism = new Habit
            {
                Name = "Athleticism",
                PillarKey = "athleticism",
                ShowInQuickActions = true,
                ColorHex = "#c84b31",
            };
            db.Habits.Add(athleticism);
            habits.Add(athleticism);
            changed = true;
        }

        var mobility = FindByNames("Mobility", "Stretching", "Mobility & Posture");

        if (changed)
            await db.SaveChangesAsync(ct);

        if (!await db.WeeklyDeckTemplateItems.AnyAsync(ct))
        {
            db.WeeklyDeckTemplateItems.AddRange(
                new WeeklyDeckTemplateItem
                {
                    Title = "Push Day",
                    PillarKey = "athleticism",
                    HabitId = athleticism.Id,
                    AutoMatchKind = "hevy_push",
                    TargetCount = 2,
                    TargetMinutes = 60,
                    TravelTargetCount = 1,
                    DeloadTargetCount = 1,
                    SortOrder = 1,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Pull Day",
                    PillarKey = "athleticism",
                    HabitId = athleticism.Id,
                    AutoMatchKind = "hevy_pull",
                    TargetCount = 2,
                    TargetMinutes = 60,
                    TravelTargetCount = 1,
                    DeloadTargetCount = 1,
                    SortOrder = 2,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Leg Day",
                    PillarKey = "athleticism",
                    HabitId = athleticism.Id,
                    AutoMatchKind = "hevy_legs",
                    TargetCount = 1,
                    TargetMinutes = 60,
                    TravelTargetCount = 1,
                    DeloadTargetCount = 1,
                    SortOrder = 3,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Running & Engine",
                    PillarKey = "athleticism",
                    HabitId = athleticism.Id,
                    AutoMatchKind = "run",
                    TargetCount = 3,
                    TargetMinutes = 35,
                    TravelTargetCount = 2,
                    DeloadTargetCount = 2,
                    SortOrder = 4,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Singing Practice",
                    PillarKey = "singing",
                    HabitId = singing?.Id,
                    AutoMatchKind = "habit_log",
                    TargetCount = 4,
                    TargetMinutes = 30,
                    TravelTargetCount = 2,
                    DeloadTargetCount = 3,
                    SortOrder = 5,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Guitar Practice",
                    PillarKey = "guitar",
                    HabitId = guitar?.Id,
                    AutoMatchKind = "habit_log",
                    TargetCount = 4,
                    TargetMinutes = 45,
                    TravelTargetCount = 2,
                    DeloadTargetCount = 3,
                    SortOrder = 6,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Writing & Lyrics",
                    PillarKey = "writing",
                    HabitId = writing?.Id,
                    AutoMatchKind = "habit_log",
                    TargetCount = 3,
                    TargetMinutes = 30,
                    TravelTargetCount = 2,
                    DeloadTargetCount = 2,
                    SortOrder = 7,
                },
                new WeeklyDeckTemplateItem
                {
                    Title = "Mobility & Posture",
                    PillarKey = "athleticism",
                    HabitId = mobility?.Id ?? athleticism.Id,
                    AutoMatchKind = "habit_log",
                    TargetCount = 3,
                    TargetMinutes = 20,
                    TravelTargetCount = 2,
                    DeloadTargetCount = 3,
                    SortOrder = 8,
                });
            await db.SaveChangesAsync(ct);
        }
    }

    public static async Task SeedDummySamplesAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!await db.MetricSamples.AnyAsync(m => m.MetricKey == "hrv", ct))
        {
            var garmin = await db.DataSources.FirstOrDefaultAsync(s => s.Kind == SourceKind.Garmin, ct);
            if (garmin is not null)
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var samples = new List<MetricSample>();
                for (var i = 89; i >= 0; i--)
                {
                    var day = today.AddDays(-i);
                    var progress = (89 - i) / 89.0; // gradual +14ms trajectory over 90 days
                    var wave = Math.Sin(i * 0.7) * 3.5 + Math.Cos(i * 1.3) * 1.8;
                    var value = Math.Round(39.0 + progress * 14.0 + wave, 1);
                    samples.Add(new MetricSample
                    {
                        DataSourceId = garmin.Id,
                        MetricKey = "hrv",
                        RecordedAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(7, 0)), TimeSpan.Zero),
                        Value = value,
                        Unit = "ms (sample)",
                    });
                }
                db.MetricSamples.AddRange(samples);
                await db.SaveChangesAsync(ct);
            }
        }

        if (!await db.SongProjects.AnyAsync(ct))
        {
            const string draft1 = "Streetlights hum along the pier\nCold salt gathers on the steel";
            const string current1 =
                "Sodium lamps bleed rust into the tide\n" +
                "Your denim cuffs still smell of cedar smoke\n" +
                "Two ferry bells across the harbour mouth\n" +
                "Count out the bars before the cables broke\n\n" +
                "Leave the porch light burning through the gale\n" +
                "Half a chord hanging on a rusted nail\n" +
                "If the morning tide takes what we swore\n" +
                "We will read the waterline along the door";

            const string draft2 = "Marshall tubes glow orange in the kitchen\nBoots wet from the gravel drive";
            const string current2 =
                "Copper hum inside a cracked fender cone\n" +
                "Rainwater drumming on the corrugated roof\n" +
                "Three takes deep and your knuckles show the bone\n" +
                "Tape hiss holding onto every word of proof";

            var now = DateTimeOffset.UtcNow;
            db.SongProjects.AddRange(
                new SongProject
                {
                    Title = "Glass Harbour",
                    Stage = "anvil",
                    InAnvil = true,
                    InCampaign = true,
                    CentralLine = "Half a chord hanging on a rusted nail",
                    InitialDraftText = draft1,
                    CurrentLyricsText = current1,
                    Notes = "Drop D acoustic-to-electric build; keep bridge sparse.",
                    CreatedAt = now.AddDays(-18),
                    UpdatedAt = now.AddDays(-1),
                },
                new SongProject
                {
                    Title = "Salt on the Amp",
                    Stage = "anvil",
                    InAnvil = true,
                    InCampaign = true,
                    CentralLine = "Three takes deep and your knuckles show the bone",
                    InitialDraftText = draft2,
                    CurrentLyricsText = current2,
                    Notes = "Track verse 2 vocal lower before chorus belt.",
                    CreatedAt = now.AddDays(-9),
                    UpdatedAt = now.AddDays(-2),
                },
                new SongProject
                {
                    Title = "Late Train Notes",
                    Stage = "vault",
                    InAnvil = false,
                    InCampaign = false,
                    CentralLine = "Window condensation spells the station name backward",
                    InitialDraftText = "Window condensation spells the station name backward\nCoffee cooling in a paper sleeve",
                    CurrentLyricsText = "Window condensation spells the station name backward\nCoffee cooling in a paper sleeve",
                    CreatedAt = now.AddDays(-25),
                    UpdatedAt = now.AddDays(-25),
                });
            await db.SaveChangesAsync(ct);
        }
    }
}
