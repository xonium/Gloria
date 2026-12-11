namespace Gloria.Core.Strategies;

/// <summary>A group of rounds played alike.</summary>
/// <param name="Medoid">Index of the most typical round: the one with the least distance to the others.</param>
/// <param name="Members">Indexes of the rounds in the group, the medoid included.</param>
public sealed record RoundCluster(int Medoid, IReadOnlyList<int> Members);

/// <summary>
/// Groups rounds that were played alike (<see cref="StrategyDistance"/>). Rounds in these demos don't fall into a few
/// clean groups (the silhouette of k-medoids stays near 0 for every k), so a strategy is a dense pocket instead: the
/// round with the most others within <see cref="Radius"/> of it, together with them, then the next densest among the
/// rest, and so on. Each group is built around a real round (its medoid), so its plan is a way a team actually played;
/// rounds in no pocket of at least <see cref="MinRounds"/> are left out.
/// </summary>
public static class StrategyClusterer
{
    public const int MinRounds = 3;

    public const int MaxGroups = 10;

    /// <summary>The radius is this share of the bucket's pairwise distances: rounds closer than most pairs.</summary>
    public const double RadiusPercentile = 0.12;

    /// <summary>Never wider than this, however spread the rounds are: past it, rounds have little in common.</summary>
    public const double MaxRadius = 75;

    /// <param name="distances">A symmetric matrix, e.g. from <see cref="StrategyDistance.Matrix"/>.</param>
    public static IReadOnlyList<RoundCluster> Cluster(double[,] distances)
    {
        var n = distances.GetLength(0);
        if (n < MinRounds)
            return [];

        var radius = Radius(distances);
        var remaining = Enumerable.Range(0, n).ToHashSet();
        var clusters = new List<RoundCluster>();
        while (clusters.Count < MaxGroups && remaining.Count >= MinRounds)
        {
            List<int>? best = null;
            var bestSpread = double.PositiveInfinity;
            foreach (var i in remaining.Order())
            {
                var near = remaining.Where(j => distances[i, j] <= radius).ToList();
                var spread = near.Sum(j => distances[i, j]);
                if (best is null || near.Count > best.Count || (near.Count == best.Count && spread < bestSpread))
                {
                    best = near;
                    bestSpread = spread;
                }
            }

            if (best is null || best.Count < MinRounds)
                break;

            var medoid = best.MinBy(i => best.Sum(j => distances[i, j]));
            clusters.Add(new RoundCluster(medoid, best));
            remaining.ExceptWith(best);
        }

        return clusters;
    }

    /// <summary>The distance within which two rounds count as played alike, for this bucket.</summary>
    public static double Radius(double[,] distances)
    {
        var n = distances.GetLength(0);
        var all = new List<double>(n * (n - 1) / 2);
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
                all.Add(distances[i, j]);
        }

        if (all.Count == 0)
            return 0;
        all.Sort();
        return Math.Min(MaxRadius, all[(int)(RadiusPercentile * (all.Count - 1))]);
    }

    /// <summary>
    /// k-medoids: a greedy start (BUILD), then swaps while any lowers the total distance (SWAP). Not used for the page
    /// (see the class remarks); kept with <see cref="Silhouette"/> to check whether a corpus has clean groups.
    /// </summary>
    public static IReadOnlyList<RoundCluster> Pam(double[,] d, int k)
    {
        var n = d.GetLength(0);
        var medoids = new List<int>();

        // BUILD: first the round closest to all others, then each time the one that lowers the total most.
        var nearest = Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
        for (var m = 0; m < k; m++)
        {
            var pick = -1;
            var pickTotal = double.PositiveInfinity;
            for (var c = 0; c < n; c++)
            {
                if (medoids.Contains(c))
                    continue;
                var total = 0d;
                for (var i = 0; i < n; i++)
                    total += Math.Min(nearest[i], d[i, c]);
                if (total < pickTotal)
                {
                    pickTotal = total;
                    pick = c;
                }
            }

            medoids.Add(pick);
            for (var i = 0; i < n; i++)
                nearest[i] = Math.Min(nearest[i], d[i, pick]);
        }

        // SWAP
        var cost = Cost(d, medoids);
        for (var pass = 0; pass < 100; pass++)
        {
            var improved = false;
            for (var mi = 0; mi < medoids.Count; mi++)
            {
                for (var c = 0; c < n; c++)
                {
                    if (medoids.Contains(c))
                        continue;
                    var old = medoids[mi];
                    medoids[mi] = c;
                    var trial = Cost(d, medoids);
                    if (trial < cost - 1e-9)
                    {
                        cost = trial;
                        improved = true;
                    }
                    else
                    {
                        medoids[mi] = old;
                    }
                }
            }

            if (!improved)
                break;
        }

        var members = medoids.Select(_ => new List<int>()).ToList();
        for (var i = 0; i < n; i++)
            members[Closest(d, medoids, i)].Add(i);

        return medoids.Select((m, i) => new RoundCluster(m, members[i])).ToList();
    }

    /// <summary>The mean silhouette over all rounds: how much closer each is to its own group than to the next.</summary>
    public static double Silhouette(double[,] d, IReadOnlyList<RoundCluster> clusters)
    {
        var total = 0d;
        var count = 0;
        foreach (var cluster in clusters)
        {
            foreach (var i in cluster.Members)
            {
                count++;
                if (cluster.Members.Count == 1)
                    continue;
                var a = cluster.Members.Where(j => j != i).Average(j => d[i, j]);
                var b = clusters.Where(c => c != cluster && c.Members.Count > 0)
                    .Select(c => c.Members.Average(j => d[i, j]))
                    .DefaultIfEmpty(a)
                    .Min();
                var max = Math.Max(a, b);
                total += max > 0 ? (b - a) / max : 0;
            }
        }

        return count == 0 ? 0 : total / count;
    }

    private static double Cost(double[,] d, List<int> medoids)
    {
        var n = d.GetLength(0);
        var total = 0d;
        for (var i = 0; i < n; i++)
            total += d[i, medoids[Closest(d, medoids, i)]];
        return total;
    }

    private static int Closest(double[,] d, List<int> medoids, int i)
    {
        var best = 0;
        for (var m = 1; m < medoids.Count; m++)
        {
            if (d[i, medoids[m]] < d[i, medoids[best]])
                best = m;
        }

        return best;
    }
}
