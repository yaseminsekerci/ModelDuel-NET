using ModelDuel.Core.Models;

namespace ModelDuel.Application.Models;

/// <summary>
/// Represents a selectable AI model together with the provider that hosts it.
/// </summary>
public sealed record AvailableModel(
    string ProviderId,
    string ProviderDisplayName,
    ModelInfo Model);

/// <summary>
/// Identifies a specific provider and model pair to include in a duel.
/// </summary>
public sealed record DuelTarget(
    string ProviderId,
    string ModelId,
    string? ApiKey = null);

/// <summary>
/// Input for running a prompt against two or more AI models simultaneously.
/// </summary>
public sealed record DuelRequest(
    string Prompt,
    IReadOnlyList<DuelTarget> Targets,
    string? SystemPrompt = null,
    double Temperature = 0.7);

/// <summary>
/// Incremental progress update emitted while a duel is streaming.
/// </summary>
public sealed record DuelStreamUpdate(
    int TargetIndex,
    string ProviderId,
    string ModelId,
    string ContentDelta,
    bool IsComplete = false,
    string? ErrorMessage = null);

/// <summary>
/// Final result for a single model participating in a duel.
/// </summary>
public sealed record ModelDuelOutcome(
    int TargetIndex,
    string ProviderId,
    string ModelId,
    string DisplayName,
    string ResponseText,
    int InputTokens,
    int OutputTokens,
    decimal EstimatedCostUsd,
    long ElapsedMilliseconds,
    string? ErrorMessage = null)
{
    public bool IsSuccess => ErrorMessage is null;
}

/// <summary>
/// Aggregated results across all models in a completed duel.
/// </summary>
public sealed record DuelResult(
    string Prompt,
    IReadOnlyList<ModelDuelOutcome> Outcomes);
