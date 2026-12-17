using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using ModelDuel.Application;
using ModelDuel.Application.Models;

namespace ModelDuel.Web.Hubs;

/// <summary>
/// Tracks active duel cancellation tokens per SignalR connection so users can stop a live run.
/// </summary>
public sealed class DuelCancellationRegistry
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeRuns = new();

    public CancellationTokenSource BeginRun(string connectionId, CancellationToken connectionAborted)
    {
        CancelRun(connectionId);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(connectionAborted);
        _activeRuns[connectionId] = linked;
        return linked;
    }

    public void CancelRun(string connectionId)
    {
        if (_activeRuns.TryRemove(connectionId, out var existing))
        {
            existing.Cancel();
            existing.Dispose();
        }
    }

    public void CompleteRun(string connectionId, CancellationTokenSource cts)
    {
        if (_activeRuns.TryGetValue(connectionId, out var current) && ReferenceEquals(current, cts))
        {
            _activeRuns.TryRemove(connectionId, out _);
        }

        cts.Dispose();
    }
}

/// <summary>
/// Real-time SignalR hub streaming model responses chunk by chunk to the comparison dashboard.
/// </summary>
public sealed class DuelHub : Hub
{
    private readonly DuelService _duelService;
    private readonly DuelHistoryService _historyService;
    private readonly DuelCancellationRegistry _cancellationRegistry;

    public DuelHub(
        DuelService duelService,
        DuelHistoryService historyService,
        DuelCancellationRegistry cancellationRegistry)
    {
        _duelService = duelService;
        _historyService = historyService;
        _cancellationRegistry = cancellationRegistry;
    }

    public async Task StartDuel(DuelRequest request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            await Clients.Caller.SendAsync("DuelError", "Lütfen yarışma için bir prompt yazın.");
            return;
        }

        if (request.Targets is null || request.Targets.Count == 0)
        {
            await Clients.Caller.SendAsync("DuelError", "En az bir model seçmelisiniz.");
            return;
        }

        var cts = _cancellationRegistry.BeginRun(Context.ConnectionId, Context.ConnectionAborted);

        try
        {
            var caller = Clients.Caller;
            var result = await _duelService.RunDuelAsync(
                request,
                update => caller.SendAsync("ReceiveStreamUpdate", update, CancellationToken.None),
                cts.Token);

            var entry = _historyService.Record(result);
            var stats = _historyService.GetStats();

            await caller.SendAsync("DuelCompleted", new { entry, stats }, CancellationToken.None);
        }
        catch (ArgumentException ex)
        {
            await Clients.Caller.SendAsync("DuelError", ex.Message, CancellationToken.None);
        }
        finally
        {
            _cancellationRegistry.CompleteRun(Context.ConnectionId, cts);
        }
    }

    public Task StopDuel()
    {
        _cancellationRegistry.CancelRun(Context.ConnectionId);
        return Task.CompletedTask;
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _cancellationRegistry.CancelRun(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
