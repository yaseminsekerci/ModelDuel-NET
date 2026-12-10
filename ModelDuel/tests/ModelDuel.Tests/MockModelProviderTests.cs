using ModelDuel.Core.Models;
using ModelDuel.Providers;

namespace ModelDuel.Tests;

public class MockModelProviderTests
{
    [Fact]
    public async Task StreamResponseAsync_ValidRequest_StreamsTextAndCompletesWithTokens()
    {
        var provider = new MockModelProvider(TimeSpan.Zero);
        var request = new ModelRequest("mock-fast", "Merhaba dunya");
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(request))
        {
            chunks.Add(chunk);
        }

        var fullText = string.Concat(chunks.Select(c => c.ContentDelta));
        var lastChunk = chunks[^1];

        Assert.Contains("Mock Fast", fullText);
        Assert.Contains("Merhaba dunya", fullText);
        Assert.True(lastChunk.IsComplete);
        Assert.Null(lastChunk.ErrorMessage);
        Assert.Equal(2, lastChunk.InputTokens);
        Assert.True(lastChunk.OutputTokens > 0);
    }

    [Fact]
    public async Task StreamResponseAsync_UnsupportedModel_ReturnsErrorChunk()
    {
        var provider = new MockModelProvider(TimeSpan.Zero);
        var request = new ModelRequest("unknown-model", "Test");
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(request))
        {
            chunks.Add(chunk);
        }

        var single = Assert.Single(chunks);
        Assert.True(single.IsComplete);
        Assert.NotNull(single.ErrorMessage);
    }

    [Fact]
    public async Task StreamResponseAsync_EmptyPrompt_ReturnsErrorChunk()
    {
        var provider = new MockModelProvider(TimeSpan.Zero);
        var request = new ModelRequest("mock-smart", "   ");
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(request))
        {
            chunks.Add(chunk);
        }

        var single = Assert.Single(chunks);
        Assert.True(single.IsComplete);
        Assert.NotNull(single.ErrorMessage);
    }

    [Fact]
    public async Task StreamResponseAsync_Cancelled_ThrowsOperationCanceledException()
    {
        var provider = new MockModelProvider(TimeSpan.FromMilliseconds(50));
        var request = new ModelRequest("mock-fast", "Uzun bir test");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in provider.StreamResponseAsync(request, cts.Token))
            {
            }
        });
    }
}
