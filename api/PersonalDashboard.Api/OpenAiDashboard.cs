using System.Net.Http.Headers;

namespace PersonalDashboard.Api;

internal static class OpenAiDashboard
{
    public static string? ApiKey(IConfiguration config) =>
        config["OPENAI_API_KEY"]?.Trim() is { Length: > 0 } key ? key : null;

    public static string Model(IConfiguration config) =>
        config["OPENAI_MODEL"]?.Trim() is { Length: > 0 } model ? model : "gpt-5.4-mini";

    public static HttpRequestMessage Request(IConfiguration config, object payload)
    {
        var key = ApiKey(config) ?? throw new InvalidOperationException("Set OPENAI_API_KEY on the dashboard server.");
        var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = JsonContent.Create(payload);
        return request;
    }
}
