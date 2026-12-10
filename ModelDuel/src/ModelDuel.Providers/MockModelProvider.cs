using System.Runtime.CompilerServices;
using ModelDuel.Core;
using ModelDuel.Core.Models;

namespace ModelDuel.Providers;

/// <summary>
/// Local mock implementation of <see cref="IModelProvider"/> for testing and demos without API keys.
/// </summary>
public sealed class MockModelProvider : IModelProvider
{
    private readonly TimeSpan _chunkDelay;

    public MockModelProvider(TimeSpan? chunkDelay = null)
    {
        _chunkDelay = chunkDelay ?? TimeSpan.FromMilliseconds(25);
    }

    public string Id => "mock";

    public string DisplayName => "Mock AI (Demo)";

    public IReadOnlyList<ModelInfo> SupportedModels { get; } =
    [
        new ModelInfo("mock-fast", "Mock Fast", 0.10m, 0.30m),
        new ModelInfo("mock-smart", "Mock Smart", 0.50m, 1.50m)
    ];

    public async IAsyncEnumerable<ModelStreamChunk> StreamResponseAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            yield return new ModelStreamChunk(
                ContentDelta: string.Empty,
                IsComplete: true,
                ErrorMessage: "Prompt cannot be empty.");
            yield break;
        }

        var model = SupportedModels.FirstOrDefault(
            m => string.Equals(m.Id, request.ModelId, StringComparison.OrdinalIgnoreCase));

        if (model is null)
        {
            yield return new ModelStreamChunk(
                ContentDelta: string.Empty,
                IsComplete: true,
                ErrorMessage: $"Model '{request.ModelId}' is not supported by {DisplayName}.");
            yield break;
        }

        var reply = BuildSampleReply(model, request.Prompt);
        var words = reply.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < words.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_chunkDelay > TimeSpan.Zero)
            {
                await Task.Delay(_chunkDelay, cancellationToken);
            }

            var piece = i == 0 ? words[i] : $" {words[i]}";
            yield return new ModelStreamChunk(ContentDelta: piece);
        }

        var inputTokens = EstimateTokens(request.Prompt, request.SystemPrompt);
        var outputTokens = words.Length;

        yield return new ModelStreamChunk(
            ContentDelta: string.Empty,
            IsComplete: true,
            InputTokens: inputTokens,
            OutputTokens: outputTokens);
    }

    private static string BuildSampleReply(ModelInfo model, string prompt)
    {
        return model.Id == "mock-smart"
            ? $"[{model.DisplayName}] Detayli yanit: \"{prompt}\" sorusu icin adim adim dusunulmus ornek cikti."
            : $"[{model.DisplayName}] Hizli yanit: \"{prompt}\" icin kisa ornek cikti.";
    }

    private static int EstimateTokens(string prompt, string? systemPrompt)
    {
        var combined = string.IsNullOrWhiteSpace(systemPrompt)
            ? prompt
            : $"{systemPrompt} {prompt}";
        return Math.Max(1, combined.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
