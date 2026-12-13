using System.Diagnostics;
using System.Text;
using ModelDuel.Application.Models;
using ModelDuel.Core;
using ModelDuel.Core.Models;

namespace ModelDuel.Application;

/// <summary>
/// Coordinates running a single prompt against multiple AI models in parallel,
/// forwarding live stream chunks and calculating cost and timing per model.
/// </summary>
public sealed class DuelService
{
    private readonly IReadOnlyList<IModelProvider> _providers;

    public DuelService(IEnumerable<IModelProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToList();
    }

    /// <summary>
    /// Lists every model offered across all registered providers.
    /// </summary>
    public IReadOnlyList<AvailableModel> GetAvailableModels()
    {
        return _providers
            .SelectMany(provider => provider.SupportedModels.Select(
                model => new AvailableModel(provider.Id, provider.DisplayName, model)))
            .ToList();
    }

    /// <summary>
    /// Sends the prompt to all requested models concurrently and returns their outcomes.
    /// </summary>
    public async Task<DuelResult> RunDuelAsync(
        DuelRequest request,
        Func<DuelStreamUpdate, Task>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new ArgumentException("Prompt cannot be empty.", nameof(request));
        }

        if (request.Targets is null || request.Targets.Count == 0)
        {
            throw new ArgumentException("At least one model target is required.", nameof(request));
        }

        var tasks = request.Targets.Select((target, index) =>
            ExecuteTargetAsync(index, target, request, onUpdate, cancellationToken));

        var outcomes = await Task.WhenAll(tasks);
        return new DuelResult(request.Prompt, outcomes);
    }

    private async Task<ModelDuelOutcome> ExecuteTargetAsync(
        int targetIndex,
        DuelTarget target,
        DuelRequest request,
        Func<DuelStreamUpdate, Task>? onUpdate,
        CancellationToken cancellationToken)
    {
        var provider = _providers.FirstOrDefault(
            p => string.Equals(p.Id, target.ProviderId, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            var message = $"Provider '{target.ProviderId}' is not registered.";
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, target.ProviderId, target.ModelId, string.Empty, IsComplete: true, ErrorMessage: message));

            return new ModelDuelOutcome(
                targetIndex, target.ProviderId, target.ModelId, target.ModelId,
                string.Empty, 0, 0, 0m, 0, message);
        }

        var modelInfo = provider.SupportedModels.FirstOrDefault(
            m => string.Equals(m.Id, target.ModelId, StringComparison.OrdinalIgnoreCase));

        if (modelInfo is null)
        {
            var message = $"Model '{target.ModelId}' was not found on provider '{provider.DisplayName}'.";
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, provider.Id, target.ModelId, string.Empty, IsComplete: true, ErrorMessage: message));

            return new ModelDuelOutcome(
                targetIndex, provider.Id, target.ModelId, target.ModelId,
                string.Empty, 0, 0, 0m, 0, message);
        }

        var startTime = Stopwatch.GetTimestamp();
        var buffer = new StringBuilder();
        var inputTokens = 0;
        var outputTokens = 0;
        string? errorMessage = null;

        try
        {
            var modelRequest = new ModelRequest(
                ModelId: modelInfo.Id,
                Prompt: request.Prompt,
                SystemPrompt: request.SystemPrompt,
                ApiKey: target.ApiKey,
                Temperature: request.Temperature);

            await foreach (var chunk in provider.StreamResponseAsync(modelRequest, cancellationToken))
            {
                if (!string.IsNullOrEmpty(chunk.ContentDelta))
                {
                    buffer.Append(chunk.ContentDelta);
                }

                if (chunk.InputTokens.HasValue)
                {
                    inputTokens = chunk.InputTokens.Value;
                }

                if (chunk.OutputTokens.HasValue)
                {
                    outputTokens = chunk.OutputTokens.Value;
                }

                if (!string.IsNullOrEmpty(chunk.ErrorMessage))
                {
                    errorMessage = chunk.ErrorMessage;
                }

                await NotifyAsync(onUpdate, new DuelStreamUpdate(
                    targetIndex,
                    provider.Id,
                    modelInfo.Id,
                    chunk.ContentDelta,
                    chunk.IsComplete,
                    chunk.ErrorMessage));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errorMessage = ex.Message;
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, provider.Id, modelInfo.Id, string.Empty, IsComplete: true, ErrorMessage: errorMessage));
        }

        var elapsedMs = (long)Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;
        var cost = errorMessage is null ? modelInfo.CalculateCost(inputTokens, outputTokens) : 0m;

        return new ModelDuelOutcome(
            TargetIndex: targetIndex,
            ProviderId: provider.Id,
            ModelId: modelInfo.Id,
            DisplayName: modelInfo.DisplayName,
            ResponseText: buffer.ToString(),
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            EstimatedCostUsd: cost,
            ElapsedMilliseconds: elapsedMs,
            ErrorMessage: errorMessage);
    }

    private static Task NotifyAsync(Func<DuelStreamUpdate, Task>? onUpdate, DuelStreamUpdate update)
    {
        return onUpdate is null ? Task.CompletedTask : onUpdate(update);
    }
}
