using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PersonalDashboard.Api.Domain;

namespace PersonalDashboard.Api.Writing;

/// <summary>
/// Optional AI songwriting critique powered by the existing ANTHROPIC_API_KEY configuration.
/// Calibrated strictly to the 0.0-8.5 Objective Base rubric and anchors feedback to deterministic metrics.
/// </summary>
public static class WritingCriticService
{
    public static string? ResolveApiKey(IConfiguration cfg) =>
        cfg["Anthropic:ApiKey"] ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

    public static bool IsEnabled(IConfiguration cfg) => !string.IsNullOrWhiteSpace(ResolveApiKey(cfg));

    public static async Task<(bool Ok, string? Error, double? Score, string? Feedback)> CritiqueAsync(
        IHttpClientFactory httpFactory, IConfiguration cfg, SongProject song, LyricAnalysis metrics, CancellationToken ct = default)
    {
        var apiKey = ResolveApiKey(cfg);
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, "ANTHROPIC_API_KEY is not configured.", null, null);
        if (string.IsNullOrWhiteSpace(song.CurrentLyricsText))
            return (false, "Add lyrics before running critique.", null, null);

        var model = cfg["Anthropic:Model"] ?? Environment.GetEnvironmentVariable("ANTHROPIC_MODEL") ?? "claude-sonnet-4-20250514";
        var prompt = $$"""
You are a razor-sharp songwriting editor grading an original song lyric on a tough 0.0 to 8.5 Objective Base scale (reserve 7.5+ for standout publish-ready craft).
Return ONLY valid JSON: {"score": <number 0..8.5>, "feedback": "<3 concise bullet lines max>"}

Title: {{song.Title}}
Central Line: {{song.CentralLine ?? "(none)"}}
Deterministic Metrics: words={{metrics.WordCount}}, MATTR={{metrics.Mattr}}, concreteness={{metrics.Concreteness}}, cliches={{metrics.ClichesFound.Count}}, symmetry={{metrics.SyllableSymmetry}}, editRatio={{metrics.EditRatio}}

Lyrics:
{{song.CurrentLyricsText}}
""";

        try
        {
            var http = httpFactory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(30);
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            var payload = JsonSerializer.Serialize(new
            {
                model,
                max_tokens = 350,
                temperature = 0.2,
                messages = new[] { new { role = "user", content = prompt } },
            });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Anthropic API {(int)resp.StatusCode}", null, null);

            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString()?.Trim() ?? "";
            var jsonStart = text.IndexOf('{');
            var jsonEnd = text.LastIndexOf('}');
            if (jsonStart < 0 || jsonEnd <= jsonStart)
                return (false, "Critic response was not structured JSON.", null, null);

            using var parsed = JsonDocument.Parse(text[jsonStart..(jsonEnd + 1)]);
            var rawScore = parsed.RootElement.GetProperty("score").GetDouble();
            var feedback = parsed.RootElement.TryGetProperty("feedback", out var fb) ? fb.GetString() : "";
            return (true, null, Math.Round(Math.Clamp(rawScore, 0, 8.5), 2), feedback?.Trim());
        }
        catch (Exception ex)
        {
            return (false, $"Critic request failed: {ex.Message}", null, null);
        }
    }
}
