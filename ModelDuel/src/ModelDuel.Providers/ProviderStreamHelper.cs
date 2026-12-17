using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ModelDuel.Core.Models;

namespace ModelDuel.Providers;

/// <summary>
/// Shared helper for validating requests and parsing Server-Sent Events (SSE) HTTP streams.
/// </summary>
internal static class ProviderStreamHelper
{
    public static ModelStreamChunk? ValidateRequest(
        IReadOnlyList<ModelInfo> supportedModels,
        string providerDisplayName,
        ModelRequest request,
        bool requireApiKey,
        out ModelInfo? matchedModel)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            matchedModel = null;
            return ErrorChunk("Prompt cannot be empty.");
        }

        matchedModel = supportedModels.FirstOrDefault(
            m => string.Equals(m.Id, request.ModelId, StringComparison.OrdinalIgnoreCase));

        if (matchedModel is null)
        {
            return ErrorChunk($"Model '{request.ModelId}' is not supported by {providerDisplayName}.");
        }

        if (requireApiKey && string.IsNullOrWhiteSpace(request.ApiKey))
        {
            return ErrorChunk($"{providerDisplayName} API key is required. Add your key under API Keys.");
        }

        return null;
    }

    public static ModelStreamChunk ErrorChunk(string message) =>
        new(ContentDelta: string.Empty, IsComplete: true, ErrorMessage: message, FinishReason: "error");

    public static async Task<string> ReadApiErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body))
        {
            return $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errorElement))
            {
                if (errorElement.ValueKind == JsonValueKind.Object &&
                    errorElement.TryGetProperty("message", out var msgProp))
                {
                    return $"API Error ({(int)response.StatusCode}): {msgProp.GetString()}";
                }

                if (errorElement.ValueKind == JsonValueKind.String)
                {
                    return $"API Error ({(int)response.StatusCode}): {errorElement.GetString()}";
                }
            }
        }
        catch (JsonException)
        {
            // Fall back to truncated raw response body.
        }

        var trimmed = body.Length > 240 ? body[..240] + "..." : body;
        return $"API Error ({(int)response.StatusCode}): {trimmed}";
    }

    public static async IAsyncEnumerable<string> ReadSsePayloadsAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line.Length > 5 ? line[5..].TrimStart() : string.Empty;
            if (string.IsNullOrWhiteSpace(data))
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                yield break;
            }

            yield return data;
        }
    }
}
