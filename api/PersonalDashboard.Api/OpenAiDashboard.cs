using System.Net.Http.Headers;
using System.Text.Json;

namespace PersonalDashboard.Api;

internal static class OpenAiDashboard
{
    public static string? ApiKey(IConfiguration config) =>
        config["OPENAI_API_KEY"]?.Trim() is { Length: > 0 } key ? key : null;

    /// <summary>Primary conversational & brief model (defaults to gpt-5.4).</summary>
    public static string Model(IConfiguration config) =>
        config["OPENAI_MODEL"]?.Trim() is { Length: > 0 } model ? model : "gpt-5.4";

    /// <summary>Stage-1 fast wide sweep filter model (defaults to gpt-5.4-mini).</summary>
    public static string SweepModel(IConfiguration config) =>
        config["OPENAI_SWEEP_MODEL"]?.Trim() is { Length: > 0 } model ? model : "gpt-5.4-mini";

    /// <summary>Stage-2 deep judgment & Today priority ranker model (defaults to gpt-5.4, or OPENAI_MODEL override).</summary>
    public static string JudgeModel(IConfiguration config) =>
        config["OPENAI_JUDGE_MODEL"]?.Trim() is { Length: > 0 } judge ? judge
        : config["OPENAI_MODEL"]?.Trim() is { Length: > 0 } explicitModel ? explicitModel
        : "gpt-5.4";

    public static string JudgeReasoningEffort(IConfiguration config, bool deepMorningSweep = false)
    {
        if (config["OPENAI_JUDGE_REASONING_EFFORT"]?.Trim() is { Length: > 0 } configured)
            return configured;
        return deepMorningSweep ? "xhigh" : "high";
    }

    public static bool SupportsReasoningEffort(string model) =>
        model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("o3", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("o4", StringComparison.OrdinalIgnoreCase);

    public static bool UsesResponsesApi(string model) =>
        model.EndsWith("-pro", StringComparison.OrdinalIgnoreCase);

    public static HttpRequestMessage Request(IConfiguration config, object payload, string endpoint = "https://api.openai.com/v1/chat/completions")
    {
        var key = ApiKey(config) ?? throw new InvalidOperationException("Set OPENAI_API_KEY on the dashboard server.");
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = JsonContent.Create(payload);
        return request;
    }

    /// <summary>
    /// Executes a Structured Outputs JSON Schema request against /v1/chat/completions (with reasoning_effort)
    /// or /v1/responses (automatically used for -pro models like gpt-5.4-pro), returning the parsed JSON document.
    /// </summary>
    public static async Task<JsonDocument> CompleteStructuredAsync(
        HttpClient client,
        IConfiguration config,
        string model,
        string? reasoningEffort,
        string schemaName,
        object schema,
        string developerPrompt,
        string userJson,
        int maxTokens,
        CancellationToken ct)
    {
        if (UsesResponsesApi(model))
        {
            var responsesPayload = new
            {
                model,
                store = false,
                max_output_tokens = maxTokens,
                reasoning = string.IsNullOrWhiteSpace(reasoningEffort) ? null : new { effort = reasoningEffort == "xhigh" ? "high" : reasoningEffort },
                input = new object[]
                {
                    new { role = "developer", content = developerPrompt },
                    new { role = "user", content = userJson }
                },
                text = new
                {
                    format = new
                    {
                        type = "json_schema",
                        name = schemaName,
                        strict = true,
                        schema
                    }
                }
            };
            using var proReq = Request(config, responsesPayload, "https://api.openai.com/v1/responses");
            using var proRes = await client.SendAsync(proReq, ct);
            if (!proRes.IsSuccessStatusCode)
                throw new HttpRequestException($"OpenAI Responses API returned {(int)proRes.StatusCode}");
            using var proDoc = await JsonDocument.ParseAsync(await proRes.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var outText = ExtractResponsesOutputText(proDoc.RootElement);
            return JsonDocument.Parse(outText);
        }

        string? effort = SupportsReasoningEffort(model) ? reasoningEffort : null;
        var res = await SendChatCompletionAsync(client, config, model, effort, schemaName, schema, developerPrompt, userJson, maxTokens, ct);
        using (res)
        {
            // Graceful fallback if xhigh isn't supported on a given account tier or model snapshot.
            if ((int)res.StatusCode == 400 && effort == "xhigh")
            {
                using var retryRes = await SendChatCompletionAsync(client, config, model, "high", schemaName, schema, developerPrompt, userJson, maxTokens, ct);
                return await ParseChatCompletionJsonAsync(retryRes, ct);
            }
            return await ParseChatCompletionJsonAsync(res, ct);
        }
    }

    private static async Task<HttpResponseMessage> SendChatCompletionAsync(
        HttpClient client,
        IConfiguration config,
        string model,
        string? effort,
        string schemaName,
        object schema,
        string developerPrompt,
        string userJson,
        int maxTokens,
        CancellationToken ct)
    {
        object payload = string.IsNullOrWhiteSpace(effort)
            ? new
            {
                model,
                store = false,
                max_completion_tokens = maxTokens,
                messages = new object[]
                {
                    new { role = "developer", content = developerPrompt },
                    new { role = "user", content = userJson }
                },
                response_format = new { type = "json_schema", json_schema = new { name = schemaName, strict = true, schema } }
            }
            : new
            {
                model,
                store = false,
                reasoning_effort = effort,
                max_completion_tokens = maxTokens,
                messages = new object[]
                {
                    new { role = "developer", content = developerPrompt },
                    new { role = "user", content = userJson }
                },
                response_format = new { type = "json_schema", json_schema = new { name = schemaName, strict = true, schema } }
            };

        using var req = Request(config, payload);
        return await client.SendAsync(req, ct);
    }

    private static async Task<JsonDocument> ParseChatCompletionJsonAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenAI returned {(int)res.StatusCode}");
        using var envelope = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!envelope.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new JsonException("Missing OpenAI choices.");

        var choice = choices[0];
        var finish = choice.TryGetProperty("finish_reason", out var fr) ? fr.GetString() : "";
        if (finish != "stop")
            throw new JsonException($"Incomplete OpenAI completion ({finish}).");

        var content = choice.GetProperty("message").GetProperty("content").GetString() ?? "";
        return JsonDocument.Parse(content);
    }

    private static string ExtractResponsesOutputText(JsonElement root)
    {
        if (root.TryGetProperty("output_text", out var direct) && direct.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(direct.GetString()))
            return direct.GetString()!;

        if (root.TryGetProperty("output", out var outputArr) && outputArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in outputArr.EnumerateArray())
            {
                if (!item.TryGetProperty("content", out var contentArr) || contentArr.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var c in contentArr.EnumerateArray())
                {
                    if (c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                        return t.GetString()!;
                }
            }
        }
        throw new JsonException("Missing output text from OpenAI Responses API.");
    }
}
