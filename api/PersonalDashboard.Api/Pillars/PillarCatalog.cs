namespace PersonalDashboard.Api.Pillars;

public record SpokeDef(string Key, string Label, string Description);

public record PillarDef(string Key, string Name, string Subtitle, IReadOnlyList<SpokeDef> Spokes);

public record LadderTier(
    string Code,
    string PillarKey,
    string SpokeKey,
    string Chain,
    string ChainLabel,
    int Level,
    string Label,
    string Criteria,
    double BaseFloor);

/// <summary>
/// Canonical definitions for the 4 Placement-A Pillars (Singing, Guitar, Writing, Athleticism)
/// and their 2-separate-day binary skill ladders.
/// </summary>
public static class PillarCatalog
{
    public static readonly IReadOnlyList<PillarDef> Pillars =
    [
        new(
            "singing",
            "Singing",
            "Vocal Control, Tone & Pitch",
            [
                new("breath_efficiency", "Breath & Efficiency", "Appoggio support, subglottal steadiness, clean phrase sustain"),
                new("pitch_ear", "Pitch & Ear", "On-pitch accuracy, interval tuning, vibrato center stability"),
                new("range_register", "Range & Register", "Seamless chest-mix-head bridging without break or strain"),
                new("tone_resonance", "Tone & Resonance", "Balanced twang/ring, vowel placement, clear forward resonance"),
                new("distortion_extreme", "Distortion & Extreme", "Safe grit, false fold / fry textures with zero throat fatigue"),
                new("phrasing_expression", "Phrasing & Expression", "Dynamics, rubato storytelling, lyric delivery in context"),
            ]),
        new(
            "guitar",
            "Guitar",
            "Time, Technique & Harmonic Fluency",
            [
                new("rhythm_groove", "Rhythm & Groove", "Tight pocket against click, subdivisions, strumming/riff lock"),
                new("technique_speed", "Technique & Speed", "Alternate/economy picking, legato, sweeping cleanly at BPM"),
                new("lead_phrasing", "Lead & Phrasing", "Bends to pitch, vibrato control, motif development"),
                new("fretboard_harmony", "Fretboard & Harmony", "CAGED/triads, shell voicings, seamless key transitions"),
                new("ear_fluency", "Ear & Fluency", "Learning riffs by ear, realtime improvisation over changes"),
                new("tone_articulation", "Tone & Articulation", "Right/left hand muting, dynamics, noise-free DI discipline"),
            ]),
        new(
            "writing",
            "Writing",
            "Songwriting Craft, Lyrics & Finishing",
            [
                new("observation_ideas", "Observation & Ideas", "Vault capture depth and concrete lived details"),
                new("imagery_wordcraft", "Imagery & Wordcraft", "Lexical variety, sensory nouns/verbs, zero clichés"),
                new("hooks_central_line", "Hooks & Central Line", "Memorable anchor thesis and concise chorus hook"),
                new("rhythm_prosody", "Rhythm & Prosody", "Syllable symmetry, stressed-beat alignment, internal rhyme"),
                new("structure_arc", "Structure & Arc", "Verse-to-chorus lift and emotional turn into the bridge"),
                new("revision_finishing", "Revision & Finishing", "Draft-to-polish edit depth, band lock, shipping Anvil tracks"),
            ]),
        new(
            "athleticism",
            "Athleticism",
            "Strength, Hypertrophy, Skills & Engine",
            [
                new("strength", "Strength", "Big-5 compound e1RM relative to bodyweight (Hevy)"),
                new("hypertrophy", "Hypertrophy", "Balanced 28-day Push / Pull / Legs working set volume"),
                new("calisthenics", "Calisthenics", "Muscle-Up, Handstand, Front Lever, Pistol Squat ladders"),
                new("cardio_engine", "Cardio & Engine", "Running distance, frequency, and VO2max engine (Garmin & Strava)"),
                new("mobility", "Mobility", "Pancake/pike, overhead shoulder & deep squat/ankle ladders"),
            ]),
    ];

    public static readonly IReadOnlyList<LadderTier> Ladders = BuildLadders();

    private static IReadOnlyList<LadderTier> BuildLadders()
    {
        var tiers = new List<LadderTier>
        {
            // Calisthenics: Muscle-Up
            new("cal_mu_1", "athleticism", "calisthenics", "muscle_up", "Muscle-Up", 1, "Tier 1 · Strict Pull Foundation", "10 strict chest-to-bar pulls + 12 straight-bar dips", 2.0),
            new("cal_mu_2", "athleticism", "calisthenics", "muscle_up", "Muscle-Up", 2, "Tier 2 · Explosive Pull", "5x explosive chest/sternum pull-ups with clean control", 4.0),
            new("cal_mu_3", "athleticism", "calisthenics", "muscle_up", "Muscle-Up", 3, "Tier 3 · Controlled Transition", "Slow negative or light-band strict bar muscle-up x3", 6.2),
            new("cal_mu_4", "athleticism", "calisthenics", "muscle_up", "Muscle-Up", 4, "Tier 4 · Strict Muscle-Up", "Clean zero-kip strict bar/ring muscle-up x2+", 8.5),

            // Calisthenics: Handstand
            new("cal_hs_1", "athleticism", "calisthenics", "handstand", "Handstand", 1, "Tier 1 · Wall Line", "45s hollow chest-to-wall handstand hold", 2.0),
            new("cal_hs_2", "athleticism", "calisthenics", "handstand", "Handstand", 2, "Tier 2 · Heel Pull Balance", "5x controlled wall toe/heel pulls away from wall", 4.0),
            new("cal_hs_3", "athleticism", "calisthenics", "handstand", "Handstand", 3, "Tier 3 · Freestanding 15s", "15s+ freestanding stacked handstand hold", 6.2),
            new("cal_hs_4", "athleticism", "calisthenics", "handstand", "Handstand", 4, "Tier 4 · Freestanding 30s+", "30s+ freestanding handstand with clean bail control", 8.5),

            // Calisthenics: Front Lever
            new("cal_fl_1", "athleticism", "calisthenics", "front_lever", "Front Lever", 1, "Tier 1 · Tuck Hold", "20s flat-back tucked front lever hold", 2.0),
            new("cal_fl_2", "athleticism", "calisthenics", "front_lever", "Front Lever", 2, "Tier 2 · Advanced Tuck", "15s advanced tuck front lever (knees past hips)", 4.0),
            new("cal_fl_3", "athleticism", "calisthenics", "front_lever", "Front Lever", 3, "Tier 3 · Single-Leg / Straddle", "10s horizontal straddle or one-leg front lever", 6.2),
            new("cal_fl_4", "athleticism", "calisthenics", "front_lever", "Front Lever", 4, "Tier 4 · Full Front Lever", "5s+ full horizontal front lever hold", 8.5),

            // Calisthenics: Pistol Squat
            new("cal_ps_1", "athleticism", "calisthenics", "pistol_squat", "Pistol Squat", 1, "Tier 1 · Split Control", "10 slow Bulgarian split squats + full ATG goblet squat", 2.0),
            new("cal_ps_2", "athleticism", "calisthenics", "pistol_squat", "Pistol Squat", 2, "Tier 2 · Box / Assisted Pistol", "5/leg slow eccentric to low box or counterweight pistol", 4.0),
            new("cal_ps_3", "athleticism", "calisthenics", "pistol_squat", "Pistol Squat", 3, "Tier 3 · Unassisted Pistol", "5/leg strict full-depth bodyweight pistol squats", 6.2),
            new("cal_ps_4", "athleticism", "calisthenics", "pistol_squat", "Pistol Squat", 4, "Tier 4 · Paused / Weighted Pistol", "5/leg 2-sec pause or +10kg clean pistol squats", 8.5),

            // Mobility: Pancake & Pike
            new("mob_pk_1", "athleticism", "mobility", "pancake_pike", "Pancake & Pike", 1, "Tier 1 · Palms to Shins", "Flat-back pike hinge with clean pelvis tilt", 2.0),
            new("mob_pk_2", "athleticism", "mobility", "pancake_pike", "Pancake & Pike", 2, "Tier 2 · Palms to Floor", "Knuckles/palms flat in standing pike for 30s", 4.0),
            new("mob_pk_3", "athleticism", "mobility", "pancake_pike", "Pancake & Pike", 3, "Tier 3 · Forearms Pancake", "Forearms to floor in straddle pancake fold", 6.2),
            new("mob_pk_4", "athleticism", "mobility", "pancake_pike", "Pancake & Pike", 4, "Tier 4 · Chest to Floor", "Chest/navel near floor in cold-warmed pancake", 8.5),

            // Mobility: Overhead & Thoracic
            new("mob_sh_1", "athleticism", "mobility", "shoulder_overhead", "Overhead & Thoracic", 1, "Tier 1 · Wall Angel", "Full ribs-down overhead reach flat against wall", 2.0),
            new("mob_sh_2", "athleticism", "mobility", "shoulder_overhead", "Overhead & Thoracic", 2, "Tier 2 · Deep German Hang", "30s active skin-the-cat / German hang hold", 4.0),
            new("mob_sh_3", "athleticism", "mobility", "shoulder_overhead", "Overhead & Thoracic", 3, "Tier 3 · Bridge Line", "Clean thoracic bridge press-up with stacked shoulders", 6.2),
            new("mob_sh_4", "athleticism", "mobility", "shoulder_overhead", "Overhead & Thoracic", 4, "Tier 4 · Narrow Overhead Stack", "Pain-free straight-arm overhead stack in deep squat", 8.5),

            // Mobility: Ankle & Deep Squat
            new("mob_sq_1", "athleticism", "mobility", "deep_squat_ankle", "Deep Squat & Ankle", 1, "Tier 1 · Resting Deep Squat", "2 min flat-heel resting ATG squat hold", 2.0),
            new("mob_sq_2", "athleticism", "mobility", "deep_squat_ankle", "Deep Squat & Ankle", 2, "Tier 2 · Knee Over Toe 10cm", "Knee touches wall 10cm back heel planted both sides", 4.0),
            new("mob_sq_3", "athleticism", "mobility", "deep_squat_ankle", "Deep Squat & Ankle", 3, "Tier 3 · Cossack Flat Heel", "Deep flat-heel side-to-side Cossack squat transitions", 6.2),
            new("mob_sq_4", "athleticism", "mobility", "deep_squat_ankle", "Deep Squat & Ankle", 4, "Tier 4 · Narrow Upright ATG", "Feet shoulder-width flat-heel upright bottom position", 8.5),
        };

        var gradeLevels = new (int Level, string CodeSuffix, string Label, double Floor)[]
        {
            (1, "g1", "Tier 1 · Foundations", 2.2),
            (2, "g3", "Tier 2 · Grade 3 Benchmark", 4.2),
            (3, "g5", "Tier 3 · Grade 5 Performance", 6.2),
            (4, "g8", "Tier 4 · Grade 8 Mastery", 8.5),
        };

        foreach (var pillar in Pillars.Where(p => p.Key is "singing" or "guitar"))
        {
            foreach (var spoke in pillar.Spokes)
            {
                foreach (var g in gradeLevels)
                {
                    tiers.Add(new LadderTier(
                        $"{pillar.Key}_{spoke.Key}_{g.CodeSuffix}",
                        pillar.Key,
                        spoke.Key,
                        spoke.Key,
                        spoke.Label,
                        g.Level,
                        g.Label,
                        $"Confirm {spoke.Label} {g.Label} standard cleanly on 2 separate days",
                        g.Floor));
                }
            }
        }

        return tiers;
    }

    public static bool IsValidPillar(string? key) =>
        Pillars.Any(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    public static bool IsValidSpoke(string? pillarKey, string? spokeKey) =>
        Pillars.FirstOrDefault(p => string.Equals(p.Key, pillarKey, StringComparison.OrdinalIgnoreCase))
            ?.Spokes.Any(s => string.Equals(s.Key, spokeKey, StringComparison.OrdinalIgnoreCase)) ?? false;

    public static string NormalizeTier(string? tier) =>
        (tier ?? "").Trim().ToLowerInvariant() switch
        {
            "boss" => "boss",
            "ordeal" => "ordeal",
            _ => "trial",
        };

    public static int BossXpForTier(string? tier) =>
        NormalizeTier(tier) switch
        {
            "boss" => 1500,
            "ordeal" => 600,
            _ => 250,
        };
}
