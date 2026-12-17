using ModelDuel.Application.Models;

namespace ModelDuel.Application;

/// <summary>
/// Thread-safe in-memory store for completed duel runs during the current server session.
/// </summary>
public sealed class DuelHistoryService
{
    private const int MaxEntries = 50;
    private readonly List<DuelHistoryEntry> _entries = [];
    private readonly Lock _lock = new();

    public DuelHistoryEntry Record(DuelResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var totalCost = result.Outcomes.Sum(o => o.EstimatedCostUsd);
        var entry = new DuelHistoryEntry(Guid.NewGuid(), DateTimeOffset.UtcNow, result, totalCost);

        lock (_lock)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveAt(_entries.Count - 1);
            }
        }

        return entry;
    }

    public IReadOnlyList<DuelHistoryEntry> GetRecent()
    {
        lock (_lock)
        {
            return _entries.ToList();
        }
    }

    public SessionStats GetStats()
    {
        lock (_lock)
        {
            if (_entries.Count == 0)
            {
                return new SessionStats(0, 0m, 0, 0);
            }

            var totalCost = _entries.Sum(e => e.TotalCostUsd);
            var avgLatencyMs = _entries
                .SelectMany(e => e.Result.Outcomes)
                .Where(o => o.ElapsedMilliseconds > 0)
                .Select(o => (double)o.ElapsedMilliseconds)
                .DefaultIfEmpty(0)
                .Average();

            return new SessionStats(
                TotalRuns: _entries.Count,
                TotalCostUsd: totalCost,
                AverageLatencySeconds: Math.Round(avgLatencyMs / 1000.0, 2),
                HistoryCount: _entries.Count);
        }
    }
}
