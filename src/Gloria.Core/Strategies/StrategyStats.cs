namespace Gloria.Core.Strategies;

/// <summary>
/// How well a strategy did. A handful of rounds says little, so the win rate is pulled toward the bucket's baseline
/// (a Beta prior worth <see cref="PriorRounds"/> rounds), and so is the win probability added.
/// </summary>
/// <param name="Rounds">Rounds the strategy was played.</param>
/// <param name="Wins">Rounds it won.</param>
/// <param name="Baseline">The win rate of every round of the same map, side and buy.</param>
/// <param name="SmoothedWinRate">The win rate pulled toward <paramref name="Baseline"/>.</param>
/// <param name="Expected">The mean chance the win-probability model gave these rounds at the freeze end; null without a model.</param>
/// <param name="WinProbabilityAdded">
/// How much more often it won than the model expected from the buys, shrunk toward 0; null without a model.
/// </param>
public sealed record StrategyStats(
    int Rounds,
    int Wins,
    double Baseline,
    double SmoothedWinRate,
    double? Expected,
    double? WinProbabilityAdded)
{
    /// <summary>How many rounds' worth of weight the baseline gets.</summary>
    public const double PriorRounds = 5;

    /// <summary>Under this many rounds a strategy is marked as resting on little data.</summary>
    public const int FewRounds = 8;

    public double WinRate => Rounds == 0 ? 0 : Wins / (double)Rounds;

    public bool LowData => Rounds < FewRounds;

    /// <summary>What strategies are ranked by: the win probability added, or without a model the smoothed win rate over the baseline.</summary>
    public double Rank => WinProbabilityAdded ?? SmoothedWinRate - Baseline;

    public static StrategyStats Of(IReadOnlyList<StrategyRound> rounds, double baseline)
    {
        var n = rounds.Count;
        var wins = rounds.Count(r => r.Won);
        var smoothed = (wins + PriorRounds * baseline) / (n + PriorRounds);

        double? expected = null, added = null;
        if (n > 0 && rounds.All(r => r.ExpectedWin is not null))
        {
            expected = rounds.Average(r => r.ExpectedWin!.Value);
            added = rounds.Average(r => (r.Won ? 1 : 0) - r.ExpectedWin!.Value) * n / (n + PriorRounds);
        }

        return new StrategyStats(n, wins, baseline, smoothed, expected, added);
    }

    /// <summary>The win rate of a set of rounds, or 0.5 for none.</summary>
    public static double BaselineOf(IReadOnlyList<StrategyRound> rounds) =>
        rounds.Count == 0 ? 0.5 : rounds.Count(r => r.Won) / (double)rounds.Count;
}
