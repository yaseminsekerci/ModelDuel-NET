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
        _chunkDelay = chunkDelay ?? TimeSpan.FromMilliseconds(22);
    }

    public string Id => "mock";

    public string DisplayName => "Mock AI (Demo)";

    public IReadOnlyList<ModelInfo> SupportedModels { get; } =
    [
        new ModelInfo("mock-fast", "Mock Fast (Demo)", 0.10m, 0.30m, ContextWindowTokens: 128_000, RequiresApiKey: false),
        new ModelInfo("mock-smart", "Mock Smart (Demo)", 0.50m, 1.50m, ContextWindowTokens: 200_000, RequiresApiKey: false)
    ];

    public async IAsyncEnumerable<ModelStreamChunk> StreamResponseAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var validationError = ProviderStreamHelper.ValidateRequest(
            SupportedModels, DisplayName, request, requireApiKey: false, out var model);

        if (validationError is not null || model is null)
        {
            yield return validationError!;
            yield break;
        }

        var reply = BuildSampleReply(model, request.Prompt);
        var tokens = TokenizePreservingLayout(reply);
        var perChunkDelay = model.Id == "mock-smart"
            ? TimeSpan.FromMilliseconds(_chunkDelay.TotalMilliseconds * 1.45)
            : _chunkDelay;

        for (var i = 0; i < tokens.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (perChunkDelay > TimeSpan.Zero)
            {
                await Task.Delay(perChunkDelay, cancellationToken);
            }

            yield return new ModelStreamChunk(ContentDelta: tokens[i]);
        }

        var inputTokens = EstimateTokens(request.Prompt, request.SystemPrompt);
        var outputTokens = Math.Max(1, tokens.Count);

        yield return new ModelStreamChunk(
            ContentDelta: string.Empty,
            IsComplete: true,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            FinishReason: "stop_token");
    }

    private static List<string> TokenizePreservingLayout(string text)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (var ch in text)
        {
            current.Append(ch);
            if (ch is ' ' or '\n')
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static string BuildSampleReply(ModelInfo model, string prompt)
    {
        var lower = prompt.ToLowerInvariant();
        var isSmart = model.Id == "mock-smart";

        if (lower.Contains("signalr") || lower.Contains("hub") || lower.Contains("c#") || lower.Contains(".net"))
        {
            return isSmart
                ? $"// [{model.DisplayName}] Prompt: \"{prompt}\"\n" +
                  "using System.Collections.Concurrent;\n" +
                  "using Microsoft.AspNetCore.SignalR;\n\n" +
                  "public class GameLobbyHub : Hub<ILobbyClient>\n{\n" +
                  "    private static readonly ConcurrentDictionary<string, string> _players = new();\n\n" +
                  "    public async Task JoinLobby(string lobbyId, string userName)\n    {\n" +
                  "        _players[Context.ConnectionId] = userName;\n" +
                  "        await Groups.AddToGroupAsync(Context.ConnectionId, lobbyId);\n" +
                  "        await Clients.Group(lobbyId).UserJoined(userName);\n" +
                  "    }\n\n" +
                  "    public override async Task OnDisconnectedAsync(Exception? ex)\n    {\n" +
                  "        if (_players.TryRemove(Context.ConnectionId, out var user))\n" +
                  "            await Clients.All.UserLeft(user);\n" +
                  "        await base.OnDisconnectedAsync(ex);\n" +
                  "    }\n}"
                : $"// [{model.DisplayName}] Prompt: \"{prompt}\"\n" +
                  "using Microsoft.AspNetCore.SignalR;\n\n" +
                  "public class LobbyHub : Hub\n{\n" +
                  "    private readonly ILobbyManager _manager;\n" +
                  "    public LobbyHub(ILobbyManager manager) => _manager = manager;\n\n" +
                  "    public override async Task OnConnectedAsync()\n    {\n" +
                  "        await Groups.AddToGroupAsync(Context.ConnectionId, \"GlobalLobby\");\n" +
                  "        await Clients.Caller.SendAsync(\"OnWelcome\", \"Connected.\");\n" +
                  "        await base.OnConnectedAsync();\n" +
                  "    }\n\n" +
                  "    public Task BroadcastMessage(string msg) =>\n" +
                  "        Clients.All.SendAsync(\"ReceiveMessage\", msg);\n}";
        }

        if (lower.Contains("json"))
        {
            return isSmart
                ? $"/* [{model.DisplayName}] Prompt: \"{prompt}\" */\n" +
                  "{\n  \"status\": \"ok\",\n  \"provider\": \"mock-smart\",\n  \"analysis\": {\n    \"clarity\": 9.4,\n    \"structure\": \"valid-json\",\n    \"recommendations\": [\"Add schema validation\", \"Track token cost\"]\n  }\n}"
                : $"/* [{model.DisplayName}] Prompt: \"{prompt}\" */\n" +
                  "{\n  \"status\": \"ok\",\n  \"provider\": \"mock-fast\",\n  \"summary\": \"Compact JSON payload ready.\"\n}";
        }

        if (lower.Contains("debug") || lower.Contains("hata") || lower.Contains("bug"))
        {
            return isSmart
                ? $"[{model.DisplayName}] Hata Analizi (\"{prompt}\"):\n1. Kok neden: Null referans veya eksik async await zinciri.\n2. Cozum: ArgumentNullException.ThrowIfNull kullanin ve CancellationToken iletin.\n3. Test: Edge-case icin birim testi ekleyin."
                : $"[{model.DisplayName}] Hizli Tespit (\"{prompt}\"): Null kontrolu ekleyin ve async metotlari await ile cagirin.";
        }

        return isSmart
            ? $"[{model.DisplayName}] Detayli yanit: \"{prompt}\" sorusu icin adim adim dusunulmus ornek cikti.\n\n- Mimari netlik: Yuksek\n- Maliyet/performans dengesi: Karmasik gorevler icin uygun\n- Oneri: Gercek anahtar ekleyerek OpenAI ve Gemini ile kiyaslayin."
            : $"[{model.DisplayName}] Hizli yanit: \"{prompt}\" icin kisa ve dusuk gecikmeli ornek cikti.";
    }

    private static int EstimateTokens(string prompt, string? systemPrompt)
    {
        var combined = string.IsNullOrWhiteSpace(systemPrompt)
            ? prompt
            : $"{systemPrompt} {prompt}";
        return Math.Max(1, combined.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
