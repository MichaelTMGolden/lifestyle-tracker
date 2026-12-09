using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Pillars;

public record ClassifiedExercise(string MovementBucket, string PplGroup, bool IsCompound);

/// <summary>
/// Deterministic keyword classifier mapping Hevy exercise names into Big-5 Strength movement buckets
/// and Push / Pull / Legs groups, with support for custom user overrides.
/// </summary>
public static class ExerciseClassifier
{
    public static string NormalizeName(string? name) =>
        string.Join(' ', (name ?? "").Trim().ToLowerInvariant().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    public static ClassifiedExercise Classify(string? exerciseName, IReadOnlyDictionary<string, ExerciseClassification>? overrides = null)
    {
        var norm = NormalizeName(exerciseName);
        if (overrides is not null && overrides.TryGetValue(norm, out var ov))
            return new ClassifiedExercise(ov.MovementBucket, ov.PplGroup, ov.IsCompound);

        if (norm.Length == 0)
            return new ClassifiedExercise("isolation", "other", false);

        // Mobility / cardio keywords
        if (ContainsAny(norm, "stretch", "mobility", "foam roll", "yoga", "hang", "dead hang"))
            return new ClassifiedExercise("mobility", "other", false);
        if (ContainsAny(norm, "run", "treadmill", "jog", "cycling", "bike", "row machine", "erg", "elliptical", "stair"))
            return new ClassifiedExercise("cardio", "other", false);

        // Legs: Squat compounds & Hinge compounds first
        if (ContainsAny(norm, "squat", "leg press", "hack squat", "split squat", "lunge", "step up", "step-up", "pistol"))
            return new ClassifiedExercise("squat", "legs", !ContainsAny(norm, "calf"));

        if (ContainsAny(norm, "deadlift", "rdl", "romanian", "good morning", "hip thrust", "rack pull", "kettlebell swing"))
            return new ClassifiedExercise("hinge", "legs", true);

        if (ContainsAny(norm, "leg curl", "leg extension", "hamstring", "quad", "calf", "calves", "glute", "adductor", "abductor"))
            return new ClassifiedExercise("isolation", "legs", false);

        // Vertical Pull before generic pull
        if (ContainsAny(norm, "pull up", "pull-up", "pullup", "chin up", "chin-up", "chinup", "lat pulldown", "pulldown", "muscle up", "muscle-up", "front lever"))
            return new ClassifiedExercise("vertical_pull", "pull", true);

        // Horizontal Pull
        if (ContainsAny(norm, "row", "t-bar", "seal row", "cable row"))
            return new ClassifiedExercise("horizontal_pull", "pull", true);

        if (ContainsAny(norm, "face pull", "rear delt", "reverse fly", "shrug", "bicep", "curl", "hammer", "preacher"))
            return new ClassifiedExercise("isolation", "pull", false);

        // Vertical Push
        if (ContainsAny(norm, "overhead press", "ohp", "shoulder press", "military press", "push press", "arnold press", "handstand push", "hspu"))
            return new ClassifiedExercise("vertical_push", "push", true);

        // Horizontal Push
        if (ContainsAny(norm, "bench", "chest press", "floor press", "push up", "push-up", "pushup", "dip", "incline press", "decline press"))
            return new ClassifiedExercise("horizontal_push", "push", true);

        // Push isolations
        if (ContainsAny(norm, "fly", "pec", "crossover", "lateral raise", "front raise", "tricep", "skullcrusher", "pushdown", "extension"))
            return new ClassifiedExercise("isolation", "push", false);

        return new ClassifiedExercise("isolation", "other", false);
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.Ordinal));
}
