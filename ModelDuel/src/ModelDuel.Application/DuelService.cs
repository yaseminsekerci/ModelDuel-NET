using System.Diagnostics;
using System.Text;
using ModelDuel.Application.Models;
using ModelDuel.Core;
using ModelDuel.Core.Models;

namespace ModelDuel.Application;

/// <summary>
/// Coordinates running a single prompt against multiple AI models in parallel,
/// forwarding live stream chunks and calculating cost, speed, and timing per model.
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

        if (request.Temperature is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Temperature must be between 0.0 and 2.0.");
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
        if (!TryResolveTarget(target, out var provider, out var modelInfo, out var lookupError))
        {
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, target.ProviderId, target.ModelId, string.Empty,
                IsComplete: true, ErrorMessage: lookupError, FinishReason: "error"));

            return new ModelDuelOutcome(
                targetIndex, target.ProviderId, target.ModelId, target.ModelId,
                string.Empty, 0, 0, 0m, 0, lookupError, FinishReason: "error");
        }

        var startTime = Stopwatch.GetTimestamp();
        var buffer = new StringBuilder();
        int? reportedInputTokens = null;
        int? reportedOutputTokens = null;
        var streamedChunkCount = 0;
        long? ttftMs = null;
        string? errorMessage = null;
        var finishReason = "stop";

        try
        {
            var modelRequest = new ModelRequest(
                ModelId: modelInfo!.Id,
                Prompt: request.Prompt,
                SystemPrompt: request.SystemPrompt,
                ApiKey: target.ApiKey,
                Temperature: request.Temperature);

            await foreach (var chunk in provider!.StreamResponseAsync(modelRequest, cancellationToken))
            {
                var elapsedNow = (long)Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;

                if (!string.IsNullOrEmpty(chunk.ContentDelta))
                {
                    ttftMs ??= elapsedNow;
                    buffer.Append(chunk.ContentDelta);
                    streamedChunkCount++;
                }

                if (chunk.InputTokens.HasValue)
                {
                    reportedInputTokens = chunk.InputTokens.Value;
                }

                if (chunk.OutputTokens.HasValue)
                {
                    reportedOutputTokens = chunk.OutputTokens.Value;
                }

                if (!string.IsNullOrEmpty(chunk.FinishReason))
                {
                    finishReason = chunk.FinishReason;
                }

                if (!string.IsNullOrEmpty(chunk.ErrorMessage))
                {
                    errorMessage = chunk.ErrorMessage;
                    finishReason = "error";
                }

                var tokensSoFar = reportedOutputTokens ?? streamedChunkCount;
                await NotifyAsync(onUpdate, new DuelStreamUpdate(
                    targetIndex,
                    provider.Id,
                    modelInfo.Id,
                    chunk.ContentDelta,
                    chunk.IsComplete,
                    chunk.ErrorMessage,
                    ElapsedMilliseconds: elapsedNow,
                    EstimatedOutputTokens: tokensSoFar,
                    FinishReason: chunk.IsComplete ? finishReason : null));
            }
        }
        catch (OperationCanceledException)
        {
            var elapsedNow = (long)Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;
            errorMessage = "Duel stopped by user.";
            finishReason = "cancelled";
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, provider!.Id, modelInfo!.Id, string.Empty,
                IsComplete: true, ErrorMessage: errorMessage, ElapsedMilliseconds: elapsedNow, FinishReason: finishReason));
        }
        catch (Exception ex)
        {
            var elapsedNow = (long)Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;
            errorMessage = ex.Message;
            finishReason = "error";
            await NotifyAsync(onUpdate, new DuelStreamUpdate(
                targetIndex, provider!.Id, modelInfo!.Id, string.Empty,
                IsComplete: true, ErrorMessage: errorMessage, ElapsedMilliseconds: elapsedNow, FinishReason: finishReason));
        }

        var elapsedMs = (long)Stopwatch.GetElapsedTime(startTime).TotalMilliseconds;
        var text = buffer.ToString();
        var inputTokens = reportedInputTokens ?? EstimateWordCount(request.Prompt);
        var outputTokens = reportedOutputTokens ?? (text.Length == 0 ? 0 : Math.Max(1, streamedChunkCount));
        var cost = errorMessage is null ? modelInfo!.CalculateCost(inputTokens, outputTokens) : 0m;
        var tokensPerSecond = elapsedMs > 0 && outputTokens > 0
            ? Math.Round(outputTokens / (elapsedMs / 1000.0), 1)
            : 0;
        var responseBytes = Encoding.UTF8.GetByteCount(text);

        return new ModelDuelOutcome(
            TargetIndex: targetIndex,
            ProviderId: provider!.Id,
            ModelId: modelInfo!.Id,
            DisplayName: modelInfo.DisplayName,
            ResponseText: text,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            EstimatedCostUsd: cost,
            ElapsedMilliseconds: elapsedMs,
            ErrorMessage: errorMessage,
            TimeToFirstTokenMilliseconds: ttftMs,
            TokensPerSecond: tokensPerSecond,
            ResponseBytes: responseBytes,
            FinishReason: finishReason);
    }

    private bool TryResolveTarget(
        DuelTarget target,
        out IModelProvider? provider,
        out ModelInfo? modelInfo,
        out string? errorMessage)
    {
        provider = _providers.FirstOrDefault(
            p => string.Equals(p.Id, target.ProviderId, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            modelInfo = null;
            errorMessage = $"Provider '{target.ProviderId}' is not registered.";
            return false;
        }

        modelInfo = provider.SupportedModels.FirstOrDefault(
            m => string.Equals(m.Id, target.ModelId, StringComparison.OrdinalIgnoreCase));

        if (modelInfo is null)
        {
            errorMessage = $"Model '{target.ModelId}' was not found on provider '{provider.DisplayName}'.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    private static int EstimateWordCount(string text) =>
        Math.Max(1, text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);

    private static Task NotifyAsync(Func<DuelStreamUpdate, Task>? onUpdate, DuelStreamUpdate update) =>
        onUpdate is null ? Task.CompletedTask : onUpdate(update);
}
