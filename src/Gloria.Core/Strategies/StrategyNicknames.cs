namespace Gloria.Core.Strategies;

/// <summary>A name the user gave a strategy, kept with the rounds it had then, so it finds the strategy again.</summary>
/// <param name="Rounds">Keys of the strategy's rounds when it was named (a demo's content hash and the round number).</param>
public sealed record StrategyNickname(string Name, IReadOnlyCollection<string> Rounds);

/// <summary>
/// Strategies are found again on every load, and new demos change them: a group grows, two groups merge, one splits.
/// So a nickname goes with the strategy that holds most of the rounds it was given (at least <see cref="MinShare"/>),
/// each strategy taking one nickname and each nickname one strategy, best overlaps first. A nickname whose rounds are
/// spread out finds no strategy and stays saved, in case they come together again.
/// </summary>
public static class StrategyNicknames
{
    /// <summary>The share of a nickname's rounds a strategy must hold to take it.</summary>
    public const double MinShare = 0.5;

    /// <param name="strategies">Each strategy's round keys.</param>
    /// <returns>Each strategy's nickname, or null.</returns>
    public static IReadOnlyList<StrategyNickname?> Match(
        IReadOnlyList<IReadOnlyCollection<string>> strategies, IReadOnlyList<StrategyNickname> nicknames)
    {
        var sets = strategies.Select(s => s.ToHashSet()).ToList();
        var pairs = new List<(int Strategy, int Nickname, double Share, double Jaccard)>();
        for (var n = 0; n < nicknames.Count; n++)
        {
            var named = nicknames[n].Rounds;
            if (named.Count == 0)
                continue;
            for (var s = 0; s < sets.Count; s++)
            {
                var common = named.Count(sets[s].Contains);
                var share = common / (double)named.Count;
                if (share >= MinShare)
                    pairs.Add((s, n, share, common / (double)(named.Count + sets[s].Count - common)));
            }
        }

        var result = new StrategyNickname?[strategies.Count];
        var used = new HashSet<int>();
        foreach (var (s, n, _, _) in pairs.OrderByDescending(p => p.Share).ThenByDescending(p => p.Jaccard))
        {
            if (result[s] is null && used.Add(n))
                result[s] = nicknames[n];
        }

        return result;
    }
}
