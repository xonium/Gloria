using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>
/// How differently two rounds were played by one side, from 0 (the same) to 100 (nothing alike), judged on what the
/// side set out to do rather than on how it went:
/// <list type="bullet">
/// <item>Only the opening (<see cref="StrategyRound.CompareSeconds"/>) counts, before most fights are decided.</item>
/// <item>Paths are compared only while both players are alive: an early death says how the round went, not the plan.
/// The tactics builder's scorer counts a dead role as off the plan, so it isn't used here.</item>
/// <item>Where the bomb went down isn't used either: only a side that is winning gets to plant.</item>
/// </list>
/// Roles are paired by who went where, since the players differ between teams. Utility weighs
/// <see cref="UtilityWeight"/> and movement the rest; a grenade matches one of the same kind from the paired role,
/// by spot (<see cref="TacticScorer.Placement"/>) and time (<see cref="Timing"/>).
/// </summary>
public static class StrategyDistance
{
    public const double UtilityWeight = 0.5;

    /// <summary>Teams run the same plan at different paces, so timing is looser than the tactics builder's.</summary>
    public static readonly Tolerance Timing = new(3, 12);

    /// <summary>How far apart two paired players may be and still go the same way.</summary>
    public static readonly Tolerance PathDistance = new(150, 900);

    /// <summary>Seconds both of a pair must be alive for their paths to be compared.</summary>
    private const int MinCommonSeconds = 5;

    /// <summary>What a pair that can't be compared costs when pairing roles, in units.</summary>
    private const float NoOverlapCost = 900;

    public static double Between(StrategyRound a, StrategyRound b)
    {
        var seconds = Math.Min(a.CompareSeconds, b.CompareSeconds);
        var roles = MatchRoles(a.Recording, b.Recording, seconds);

        var movement = new List<double>();
        for (var r = 0; r < roles.Count; r++)
        {
            if (roles[r] is { } o && PathCloseness(a.Recording.Roles[r], b.Recording.Roles[o], seconds) is { } closeness)
                movement.Add(closeness);
        }

        var utilityA = a.Recording.Utility.Where(u => u.Seconds <= seconds).ToList();
        var utilityB = b.Recording.Utility.Where(u => u.Seconds <= seconds).ToList();
        double? utility = utilityA.Count + utilityB.Count == 0 ? null : UtilityCloseness(utilityA, utilityB, roles);

        var move = movement.Count > 0 ? movement.Average() : 0;
        var score = utility is { } u ? UtilityWeight * u + (1 - UtilityWeight) * move : move;
        return 100 * (1 - score);
    }

    /// <summary>A symmetric matrix of <see cref="Between"/> for every pair.</summary>
    public static double[,] Matrix(IReadOnlyList<StrategyRound> rounds)
    {
        var n = rounds.Count;
        var d = new double[n, n];
        Parallel.For(0, n, i =>
        {
            for (var j = i + 1; j < n; j++)
            {
                var value = Between(rounds[i], rounds[j]);
                d[i, j] = value;
                d[j, i] = value;
            }
        });
        return d;
    }

    /// <summary>
    /// For each role of <paramref name="plan"/>, the role of <paramref name="other"/> that went the most similar way
    /// over the first <paramref name="seconds"/>, pairing the closest pair first.
    /// </summary>
    public static IReadOnlyList<int?> MatchRoles(TacticRecording plan, TacticRecording other, float seconds)
    {
        var costs = new List<(float Cost, int Plan, int Other)>();
        for (var p = 0; p < plan.Roles.Count; p++)
        {
            for (var o = 0; o < other.Roles.Count; o++)
                costs.Add((PathCost(plan.Roles[p], other.Roles[o], seconds), p, o));
        }

        var result = new int?[plan.Roles.Count];
        var taken = new HashSet<int>();
        foreach (var (_, p, o) in costs.OrderBy(c => c.Cost).ThenBy(c => c.Plan).ThenBy(c => c.Other))
        {
            if (result[p] is null && !taken.Contains(o))
            {
                result[p] = o;
                taken.Add(o);
            }
        }

        return result;
    }

    /// <summary>The mean distance between two paths, a second apart, while both are alive.</summary>
    public static float PathCost(TacticRole a, TacticRole b, float seconds)
    {
        var total = 0f;
        var count = 0;
        for (var s = 1f; s <= seconds; s += 1)
        {
            if (a.At(s) is { } x && b.At(s) is { } y)
            {
                total += Vector3.Distance(x, y);
                count++;
            }
        }

        return count < MinCommonSeconds ? NoOverlapCost : total / count;
    }

    /// <summary>0 to 1 by the paths' distance while both were alive; null when they overlap too little to say.</summary>
    private static double? PathCloseness(TacticRole a, TacticRole b, float seconds)
    {
        var values = new List<double>();
        for (var s = 1f; s <= seconds; s += 1)
        {
            if (a.At(s) is { } x && b.At(s) is { } y)
                values.Add(PathDistance.Closeness(Vector3.Distance(x, y)));
        }

        return values.Count < MinCommonSeconds ? null : values.Average();
    }

    /// <summary>
    /// 0 to 1: each grenade of <paramref name="a"/> paired with the closest of the same kind from the paired role of
    /// <paramref name="b"/>, summed both ways over all grenades (so a grenade only one round threw counts against).
    /// </summary>
    private static double UtilityCloseness(List<TacticUtility> a, List<TacticUtility> b, IReadOnlyList<int?> roles)
    {
        var used = new bool[b.Count];
        var total = 0d;
        foreach (var ua in a.OrderBy(u => u.Seconds))
        {
            if (ua.Role >= roles.Count || roles[ua.Role] is not { } role)
                continue;
            var best = -1;
            var bestPoints = 0d;
            for (var i = 0; i < b.Count; i++)
            {
                var ub = b[i];
                if (used[i] || ub.Role != role || ub.Kind != ua.Kind)
                    continue;
                var points = TacticScorer.Placement(ua.Kind).Closeness(Vector3.Distance(ua.Position, ub.Position))
                    * Timing.Closeness(Math.Abs(ua.Seconds - ub.Seconds));
                if (points > bestPoints)
                {
                    best = i;
                    bestPoints = points;
                }
            }

            if (best >= 0)
            {
                used[best] = true;
                total += bestPoints;
            }
        }

        // Each match covers one grenade of each round.
        return 2 * total / (a.Count + b.Count);
    }
}
