using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ModelDuel.Core;
using ModelDuel.Core.Models;

namespace ModelDuel.Providers;

/// <summary>
/// Streams chat completions from the OpenAI API using the user's own API key (BYOK).
/// </summary>
public sealed class OpenAiProvider : IModelProvider
{
    private readonly HttpClient _httpClient;

    public OpenAiProvider(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public string Id => "openai";

    public string DisplayName => "OpenAI";

    public IReadOnlyList<ModelInfo> SupportedModels { get; } =
    [
        new ModelInfo("gpt-4o-mini", "GPT-4o mini", 0.15m, 0.60m, ContextWindowTokens: 128_000, RequiresApiKey: true),
        new ModelInfo("gpt-4o", "GPT-4o", 2.50m, 10.00m, ContextWindowTokens: 128_000, RequiresApiKey: true)
    ];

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

        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new { role = "system", content = request.SystemPrompt });
        }
        messages.Add(new { role = "user", content = request.Prompt });

        var payload = JsonSerializer.Serialize(new
        {
            model = model.Id,
            messages,
            temperature = request.Temperature,
            stream = true,
            stream_options = new { include_usage = true }
        });

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.ApiKey!.Trim());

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

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var pTok) && pTok.TryGetInt32(out var pt))
                {
                    inputTokens = pt;
                }

                if (usage.TryGetProperty("completion_tokens", out var cTok) && cTok.TryGetInt32(out var ct))
                {
                    outputTokens = ct;
                }
            }

            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                var choice = choices[0];

                if (choice.TryGetProperty("finish_reason", out var reasonProp) &&
                    reasonProp.ValueKind == JsonValueKind.String)
                {
                    finishReason = reasonProp.GetString();
                }

                if (choice.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var contentProp) &&
                    contentProp.ValueKind == JsonValueKind.String)
                {
                    var text = contentProp.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return new ModelStreamChunk(ContentDelta: text);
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
}
