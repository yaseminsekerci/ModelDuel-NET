using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ModelDuel.Application;
using ModelDuel.Application.Models;
using ModelDuel.Core;
using ModelDuel.Core.Models;
using ModelDuel.Providers;

namespace ModelDuel.Tests;

public class DuelServiceTests
{
    [Fact]
    public void GetAvailableModels_ReturnsAllProviderModels()
    {
        var service = new DuelService([new MockModelProvider(TimeSpan.Zero)]);

        var models = service.GetAvailableModels();

        Assert.Equal(2, models.Count);
        Assert.Contains(models, m => m.ProviderId == "mock" && m.Model.Id == "mock-fast");
        Assert.Contains(models, m => m.ProviderId == "mock" && m.Model.Id == "mock-smart");
    }

    [Fact]
    public async Task RunDuelAsync_ThreeModelsInParallel_ReturnsAllOutcomesAndStreamsUpdates()
    {
        var service = new DuelService(
        [
            new MockModelProvider(TimeSpan.Zero),
            new FailingOrCustomProvider("custom", "Custom AI", new ModelInfo("custom-1", "Custom 1", 1m, 2m), fail: false)
        ]);

        var updates = new ConcurrentBag<DuelStreamUpdate>();
        var request = new DuelRequest(
            Prompt: "Yapay zeka nedir?",
            Targets:
            [
                new DuelTarget("mock", "mock-fast"),
                new DuelTarget("mock", "mock-smart"),
                new DuelTarget("custom", "custom-1")
            ]);

        var result = await service.RunDuelAsync(request, update =>
        {
            updates.Add(update);
            return Task.CompletedTask;
        });

        Assert.Equal(3, result.Outcomes.Count);
        Assert.All(result.Outcomes, outcome =>
        {
            Assert.True(outcome.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(outcome.ResponseText));
            Assert.True(outcome.EstimatedCostUsd > 0m);
        });
        Assert.Contains(updates, u => u.TargetIndex == 2 && u.IsComplete);
    }

    [Fact]
    public async Task RunDuelAsync_OneProviderFails_OtherModelsStillSucceed()
    {
        var service = new DuelService(
        [
            new MockModelProvider(TimeSpan.Zero),
            new FailingOrCustomProvider("broken", "Broken AI", new ModelInfo("broken-1", "Broken 1", 1m, 1m), fail: true)
        ]);

        var request = new DuelRequest(
            Prompt: "Test sorusu",
            Targets:
            [
                new DuelTarget("mock", "mock-fast"),
                new DuelTarget("broken", "broken-1"),
                new DuelTarget("missing", "nope")
            ]);

        var result = await service.RunDuelAsync(request);

        Assert.Equal(3, result.Outcomes.Count);
        Assert.True(result.Outcomes[0].IsSuccess);
        Assert.False(result.Outcomes[1].IsSuccess);
        Assert.Contains("Simulated API error", result.Outcomes[1].ErrorMessage);
        Assert.False(result.Outcomes[2].IsSuccess);
        Assert.Contains("not registered", result.Outcomes[2].ErrorMessage);
    }

    [Fact]
    public async Task RunDuelAsync_EmptyPrompt_ThrowsArgumentException()
    {
        var service = new DuelService([new MockModelProvider(TimeSpan.Zero)]);
        var request = new DuelRequest("   ", [new DuelTarget("mock", "mock-fast")]);

        await Assert.ThrowsAsync<ArgumentException>(() => service.RunDuelAsync(request));
    }

    private sealed class FailingOrCustomProvider(
        string id,
        string displayName,
        ModelInfo model,
        bool fail) : IModelProvider
    {
        public string Id => id;
        public string DisplayName => displayName;
        public IReadOnlyList<ModelInfo> SupportedModels { get; } = [model];

        public async IAsyncEnumerable<ModelStreamChunk> StreamResponseAsync(
            ModelRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (fail)
            {
                throw new InvalidOperationException("Simulated API error");
            }

            yield return new ModelStreamChunk("Merhaba ", false);
            yield return new ModelStreamChunk("dunya", false);
            yield return new ModelStreamChunk(string.Empty, true, InputTokens: 5, OutputTokens: 2);
        }
    }
}
