using System.Text.Json;

namespace PersonalDashboard.Api.PractiseHubV2;

/// <summary>
/// The versioned writing exercise catalogue (Contracts/PractiseHubV2/catalogue). Both clients ship
/// an identical copy. A run.start or run.pivot that names a catalogueVersion is checked against it:
/// another version is a refresh-required conflict, and every step must match its catalogue entry.
/// Commands without a catalogueVersion (older clients, fixtures) keep their previous behaviour.
/// </summary>
public static class WritingCatalogue
{
    public sealed record Step(int Position, string PromptRef, string Title, string PromptText, int Minutes, string Area, string StoppingRule);
    public sealed record Programme(string ProgrammeId, string Title, string RunKind, int Days, IReadOnlyList<Step> Steps);
    sealed record Doc(string CatalogueVersion, IReadOnlyList<Programme> Programmes);

    static readonly Lazy<Doc> Loaded = new(() =>
    {
        using var stream = typeof(WritingCatalogue).Assembly.GetManifestResourceStream("PractiseHubV2.writing-catalogue.v1.json")
            ?? throw new InvalidOperationException("Writing catalogue resource missing.");
        return JsonSerializer.Deserialize<Doc>(stream, JsonSerializerOptions.Web) ?? throw new InvalidOperationException("Writing catalogue unreadable.");
    });

    public static string Version => Loaded.Value.CatalogueVersion;

    public static IReadOnlyList<Programme> Programmes => Loaded.Value.Programmes;

    public static Step? FindStep(string promptRef) =>
        Programmes.SelectMany(p => p.Steps).FirstOrDefault(s => s.PromptRef == promptRef);

    /// <summary>Null when the steps match the catalogue; otherwise the first field to repair.</summary>
    public static (string Field, string Message)? Check(string? programmeId, IReadOnlyList<Contracts.PractiseHubV2.StepSnapshot> steps)
    {
        var allowCustomStep = programmeId is null or "one-off" || programmeId.StartsWith("custom-", StringComparison.Ordinal)
            || programmeId.StartsWith("continue-", StringComparison.Ordinal);
        if (programmeId is not null && !allowCustomStep && Programmes.All(p => p.ProgrammeId != programmeId))
            return ("programmeId", "That programme is not in the writing catalogue.");
        if (programmeId == "one-off" && steps.Count != 1)
            return ("steps", "A one-off run has exactly one step.");
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (allowCustomStep && (s.PromptRef.StartsWith("custom.", StringComparison.Ordinal) || s.PromptRef.StartsWith("manual.", StringComparison.Ordinal)))
                continue;
            if (FindStep(s.PromptRef) is not { } entry) return ($"steps[{i}].promptRef", "That prompt is not in the writing catalogue.");
            if (entry.Minutes != s.Minutes || entry.PromptText != s.PromptText || entry.Area != s.Area || entry.StoppingRule != s.StoppingRule)
                return ($"steps[{i}]", "The step differs from its catalogue entry.");
        }
        return null;
    }
}
