using System.Net;
using System.Text;
using ModelDuel.Application;
using ModelDuel.Application.Models;
using ModelDuel.Core.Models;
using ModelDuel.Providers;

namespace ModelDuel.Tests;

public class ProviderAndHistoryTests
{
    [Fact]
    public async Task OpenAiProvider_MissingApiKey_ReturnsFriendlyErrorChunk()
    {
        var provider = new OpenAiProvider(new HttpClient(new StubSseHandler(string.Empty)));
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(new ModelRequest("gpt-4o-mini", "Hello", ApiKey: null)))
        {
            chunks.Add(chunk);
        }

        var single = Assert.Single(chunks);
        Assert.True(single.IsComplete);
        Assert.Contains("API key is required", single.ErrorMessage);
    }

    [Fact]
    public async Task OpenAiProvider_ValidSseStream_StreamsChunksAndUsage()
    {
        const string sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hello \"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"world\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2}}\n\n" +
            "data: [DONE]\n\n";

        var provider = new OpenAiProvider(new HttpClient(new StubSseHandler(sse)));
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(new ModelRequest("gpt-4o-mini", "Hi", ApiKey: "sk-test")))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("Hello world", string.Concat(chunks.Select(c => c.ContentDelta)));
        var finalChunk = chunks[^1];
        Assert.True(finalChunk.IsComplete);
        Assert.Equal(10, finalChunk.InputTokens);
        Assert.Equal(2, finalChunk.OutputTokens);
        Assert.Equal("stop", finalChunk.FinishReason);
    }

    [Fact]
    public async Task GeminiProvider_MissingApiKey_ReturnsFriendlyErrorChunk()
    {
        var provider = new GeminiProvider(new HttpClient(new StubSseHandler(string.Empty)));
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(new ModelRequest("gemini-3.8-flash", "Hello", ApiKey: " ")))
        {
            chunks.Add(chunk);
        }

        var single = Assert.Single(chunks);
        Assert.True(single.IsComplete);
        Assert.Contains("API key is required", single.ErrorMessage);
    }

    [Fact]
    public async Task GeminiProvider_ValidSseStream_StreamsChunksAndUsage()
    {
        const string sse =
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Selam \"}]}}]}\n\n" +
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"dunya\"}]},\"finishReason\":\"STOP\"}],\"usageMetadata\":{\"promptTokenCount\":7,\"candidatesTokenCount\":2}}\n\n";

        var provider = new GeminiProvider(new HttpClient(new StubSseHandler(sse)));
        var chunks = new List<ModelStreamChunk>();

        await foreach (var chunk in provider.StreamResponseAsync(new ModelRequest("gemini-3.8-flash", "Selam", ApiKey: "AIza-test")))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("Selam dunya", string.Concat(chunks.Select(c => c.ContentDelta)));
        var finalChunk = chunks[^1];
        Assert.True(finalChunk.IsComplete);
        Assert.Equal(7, finalChunk.InputTokens);
        Assert.Equal(2, finalChunk.OutputTokens);
        Assert.Equal("stop", finalChunk.FinishReason);
    }

    [Fact]
    public async Task GeminiProvider_VerifyKeyAsync_ParsesAvailableGeminiModels()
    {
        const string modelsJson =
            "{\"models\":[{\"name\":\"models/gemini-3.8-flash\",\"supportedGenerationMethods\":[\"generateContent\"]}," +
            "{\"name\":\"models/embedding-001\",\"supportedGenerationMethods\":[\"embedContent\"]}]}";

        var provider = new GeminiProvider(new HttpClient(new StubSseHandler(modelsJson)));
        var (isValid, models, _) = await provider.VerifyKeyAsync("AIza-test");

        Assert.True(isValid);
        var model = Assert.Single(models);
        Assert.Equal("gemini-3.8-flash", model);
    }

    [Fact]
    public void DuelHistoryService_RecordsAndCalculatesSessionStats()
    {
        var history = new DuelHistoryService();
        var result = new DuelResult(
            "Test prompt",
            [
                new ModelDuelOutcome(0, "mock", "mock-fast", "Mock Fast", "Fast", 10, 20, 0.001m, 1000),
                new ModelDuelOutcome(1, "mock", "mock-smart", "Mock Smart", "Smart", 10, 40, 0.003m, 2000)
            ]);

        var entry = history.Record(result);
        var stats = history.GetStats();

        Assert.Equal(0.004m, entry.TotalCostUsd);
        Assert.Equal(1, stats.TotalRuns);
        Assert.Equal(0.004m, stats.TotalCostUsd);
        Assert.Equal(1.5, stats.AverageLatencySeconds);
        Assert.Single(history.GetRecent());
    }

    [Fact]
    public void LeaderboardService_RecordsVotesAndSortsByWins()
    {
        var board = new LeaderboardService();
        board.RecordVote(new VoteRequest("gemini-3.8-flash", "Gemini 3.8 Flash", "mock-fast", "Mock Fast"));
        board.RecordVote(new VoteRequest("gemini-3.8-flash", "Gemini 3.8 Flash", "mock-fast", "Mock Fast"));
        board.RecordVote(new VoteRequest("mock-fast", "Mock Fast", "gemini-3.8-flash", "Gemini 3.8 Flash"));

        var standings = board.GetStandings();

        Assert.Equal(2, standings.Count);
        Assert.Equal("gemini-3.8-flash", standings[0].ModelId);
        Assert.Equal(2, standings[0].Wins);
        Assert.Equal(3, standings[0].Matches);
        Assert.Equal(66.7, standings[0].WinRatePercent);

        board.Reset();
        Assert.Empty(board.GetStandings());
    }

    private sealed class StubSseHandler(string sseBody) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
            };
            return Task.FromResult(response);
        }
    }
}
