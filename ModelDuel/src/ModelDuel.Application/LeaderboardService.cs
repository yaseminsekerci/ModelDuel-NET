namespace ModelDuel.Application;

/// <summary>
/// Input sent when the user picks a winning model at the end of a duel.
/// </summary>
public sealed record VoteRequest(
    string WinnerModelId,
    string WinnerDisplayName,
    string LoserModelId,
    string LoserDisplayName);

/// <summary>
/// Aggregated win/loss standing for a single model.
/// </summary>
public sealed record LeaderboardEntry(
    string ModelId,
    string DisplayName,
    int Wins,
    int Matches,
    double WinRatePercent);

/// <summary>
/// Tracks user duel votes in memory so models can be ranked by real win rate.
/// </summary>
public sealed class LeaderboardService
{
    private readonly Dictionary<string, ModelScore> _scores = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public void RecordVote(VoteRequest vote)
    {
        ArgumentNullException.ThrowIfNull(vote);

        if (string.IsNullOrWhiteSpace(vote.WinnerModelId) || string.IsNullOrWhiteSpace(vote.LoserModelId))
        {
            throw new ArgumentException("Winner and loser model IDs are required.", nameof(vote));
        }

        lock (_lock)
        {
            IncrementScore(vote.WinnerModelId, vote.WinnerDisplayName, won: true);
            if (!string.Equals(vote.WinnerModelId, vote.LoserModelId, StringComparison.OrdinalIgnoreCase))
            {
                IncrementScore(vote.LoserModelId, vote.LoserDisplayName, won: false);
            }
        }
    }

    public IReadOnlyList<LeaderboardEntry> GetStandings()
    {
        lock (_lock)
        {
            return _scores.Values
                .Select(s => new LeaderboardEntry(
                    s.ModelId,
                    s.DisplayName,
                    s.Wins,
                    s.Matches,
                    s.Matches == 0 ? 0 : Math.Round((double)s.Wins / s.Matches * 100.0, 1)))
                .OrderByDescending(e => e.Wins)
                .ThenByDescending(e => e.WinRatePercent)
                .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _scores.Clear();
        }
    }

    private void IncrementScore(string modelId, string displayName, bool won)
    {
        if (!_scores.TryGetValue(modelId, out var score))
        {
            score = new ModelScore(modelId, string.IsNullOrWhiteSpace(displayName) ? modelId : displayName);
            _scores[modelId] = score;
        }

        score.Matches++;
        if (won)
        {
            score.Wins++;
        }
    }

    private sealed class ModelScore(string modelId, string displayName)
    {
        public string ModelId { get; } = modelId;
        public string DisplayName { get; } = displayName;
        public int Wins { get; set; }
        public int Matches { get; set; }
    }
}
