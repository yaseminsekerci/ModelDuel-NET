using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ModelDuel.Core;
using ModelDuel.Core.Models;

namespace ModelDuel.Providers;

/// <summary>
/// Streams responses from Google Gemini using the user's own free or paid API key (BYOK).
/// </summary>
public sealed class GeminiProvider : IModelProvider
{
    private readonly HttpClient _httpClient;

    public GeminiProvider(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public string Id => "gemini";

    public string DisplayName => "Google Gemini";

    public IReadOnlyList<ModelInfo> SupportedModels { get; } =
    [
        new ModelInfo("gemini-3.8-flash", "Gemini 3.8 Flash", 0.15m, 0.60m, ContextWindowTokens: 1_000_000, RequiresApiKey: true),
        new ModelInfo("gemini-3.8-flash-lite", "Gemini 3.8 Flash-Lite", 0.08m, 0.30m, ContextWindowTokens: 1_000_000, RequiresApiKey: true)
    ];

    /// <summary>
    /// Verifies that a user-supplied Gemini API key works by calling Google's models endpoint.
    /// </summary>
    public async Task<(bool IsValid, IReadOnlyList<string> Models, string Message)> VerifyKeyAsync(
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return (false, [], "Lütfen önce bir Gemini API anahtarı yapıştırın.");
        }

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "https://generativelanguage.googleapis.com/v1beta/models");
        httpRequest.Headers.Add("x-goog-api-key", apiKey.Trim());

        try
        {
            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var err = await ProviderStreamHelper.ReadApiErrorAsync(response, cancellationToken);
                return (false, [], err);
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);

            var discovered = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var modelsProp) &&
                modelsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in modelsProp.EnumerateArray())
                {
                    if (!item.TryGetProperty("name", out var nameProp))
                    {
                        continue;
                    }

                    var rawName = nameProp.GetString() ?? string.Empty;
                    var shortName = rawName.StartsWith("models/", StringComparison.Ordinal)
                        ? rawName["models/".Length..]
                        : rawName;

                    if (shortName.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                        SupportsGenerateContent(item))
                    {
                        discovered.Add(shortName);
                    }
                }
            }

            return (true, discovered, $"Bağlantı başarılı! {discovered.Count} Gemini modeli erişilebilir.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, [], $"Bağlantı hatası: {ex.Message}");
        }
    }

    public async IAsyncEnumerable<ModelStreamChunk> StreamResponseAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var validationError = ProviderStreamHelper.ValidateRequest(
            SupportedModels, DisplayName, request, requireApiKey: true, out var model);

        if (validationError is not null || model is null)
        {
            yield return validationError!;
            yield break;
        }

        var body = new Dictionary<string, object>
        {
            ["contents"] = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = request.Prompt } }
                }
            },
            ["generationConfig"] = new { temperature = request.Temperature }
        };

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            body["systemInstruction"] = new
            {
                parts = new[] { new { text = request.SystemPrompt } }
            };
        }

        var endpoint = $"https://generativelanguage.googleapis.com/v1beta/models/{model.Id}:streamGenerateContent?alt=sse";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Add("x-goog-api-key", request.ApiKey!.Trim());

        using var response = await _httpClient.SendAsync(
            httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            yield return ProviderStreamHelper.ErrorChunk(
                await ProviderStreamHelper.ReadApiErrorAsync(response, cancellationToken));
            yield break;
        }

        int? inputTokens = null;
        int? outputTokens = null;
        string? finishReason = null;

        await foreach (var json in ProviderStreamHelper.ReadSsePayloadsAsync(response, cancellationToken))
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("promptTokenCount", out var pTok) && pTok.TryGetInt32(out var pt))
                {
                    inputTokens = pt;
                }

                if (usage.TryGetProperty("candidatesTokenCount", out var cTok) && cTok.TryGetInt32(out var ct))
                {
                    outputTokens = ct;
                }
            }

            if (root.TryGetProperty("candidates", out var candidates) &&
                candidates.ValueKind == JsonValueKind.Array &&
                candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];

                if (candidate.TryGetProperty("finishReason", out var reasonProp) &&
                    reasonProp.ValueKind == JsonValueKind.String)
                {
                    finishReason = reasonProp.GetString()?.ToLowerInvariant();
                }

                if (candidate.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) &&
                    parts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var textProp) &&
                            textProp.ValueKind == JsonValueKind.String)
                        {
                            var text = textProp.GetString();
                            if (!string.IsNullOrEmpty(text))
                            {
                                yield return new ModelStreamChunk(ContentDelta: text);
                            }
                        }
                    }
                }
            }
        }

        yield return new ModelStreamChunk(
            ContentDelta: string.Empty,
            IsComplete: true,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            FinishReason: finishReason ?? "stop");
    }

    private static bool SupportsGenerateContent(JsonElement modelElement)
    {
        if (!modelElement.TryGetProperty("supportedGenerationMethods", out var methods) ||
            methods.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var method in methods.EnumerateArray())
        {
            if (string.Equals(method.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
