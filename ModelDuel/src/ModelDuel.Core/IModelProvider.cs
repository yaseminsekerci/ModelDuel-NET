using ModelDuel.Core.Models;

namespace ModelDuel.Core;

/// <summary>
/// Common contract implemented by every AI model provider (OpenAI, Gemini, Claude, Hugging Face, etc.).
/// Adding a new provider only requires implementing this interface in ModelDuel.Providers.
/// </summary>
public interface IModelProvider
{
    string Id { get; }
    string DisplayName { get; }
    IReadOnlyList<ModelInfo> SupportedModels { get; }

    IAsyncEnumerable<ModelStreamChunk> StreamResponseAsync(
        ModelRequest request,
        CancellationToken cancellationToken = default);
}
