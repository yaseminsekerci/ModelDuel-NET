namespace ModelDuel.Core.Models;

/// <summary>
/// Describes a specific AI model offered by a provider along with its token pricing and limits.
/// </summary>
public sealed record ModelInfo(
    string Id,
    string DisplayName,
    decimal InputCostPerMillionTokens,
    decimal OutputCostPerMillionTokens,
    int ContextWindowTokens = 128_000,
    bool RequiresApiKey = false)
{
    /// <summary>
    /// Calculates the estimated USD cost for a single prompt/response pair.
    /// </summary>
    public decimal CalculateCost(int inputTokens, int outputTokens)
    {
        if (inputTokens < 0 || outputTokens < 0)
        {
            throw new ArgumentOutOfRangeException(
                inputTokens < 0 ? nameof(inputTokens) : nameof(outputTokens),
                "Token counts cannot be negative.");
        }

        var inputCost = (inputTokens / 1_000_000m) * InputCostPerMillionTokens;
        var outputCost = (outputTokens / 1_000_000m) * OutputCostPerMillionTokens;
        return inputCost + outputCost;
    }
}

/// <summary>
/// Represents a prompt execution request sent to a model provider.
/// </summary>
public sealed record ModelRequest(
    string ModelId,
    string Prompt,
    string? SystemPrompt = null,
    string? ApiKey = null,
    double Temperature = 0.7);

/// <summary>
/// Represents an incremental token/text update streamed back from a provider.
/// </summary>
public sealed record ModelStreamChunk(
    string ContentDelta,
    bool IsComplete = false,
    int? InputTokens = null,
    int? OutputTokens = null,
    string? ErrorMessage = null,
    string? FinishReason = null);
