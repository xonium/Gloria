using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>One way a side played a map, found in the imported rounds.</summary>
/// <param name="Rounds">The rounds played this way, the most typical first.</param>
/// <param name="Response">What the other side most often did in those rounds; null when no round has it.</param>
public sealed record Strategy(
    string Name,
    Team Side,
    BuyType? Buy,
    StrategyStats Stats,
    StrategyPlan Plan,
    IReadOnlyList<StrategyRound> Rounds,
    StrategyResponse? Response = null);

/// <summary>The strategies for one map, side and buy, best first, with what they rest on.</summary>
/// <param name="Rounds">Every round of the bucket, clustered or not.</param>
/// <param name="Unclustered">Rounds that fit no strategy.</param>
public sealed record StrategyBook(
    string Map,
    Team Side,
    BuyType? Buy,
    IReadOnlyList<Strategy> Strategies,
    IReadOnlyList<StrategyRound> Rounds,
    int Unclustered,
    double Baseline,
    SiteCenters Sites);

/// <summary>Groups one side's rounds on a map into strategies, rates them and synthesizes each one's plan.</summary>
public static class StrategyMiner
{
    /// <param name="rounds">Rounds of one map and side; <paramref name="buy"/> filters them (null: all buys).</param>
    public static StrategyBook Mine(string map, Team side, BuyType? buy, IReadOnlyList<StrategyRound> rounds, SiteCenters sites)
    {
        var bucket = rounds
            .Where(r => r.Side == side && (buy is null || r.Buy == buy))
            .OrderBy(r => r.Source.DemoId)
            .ThenBy(r => r.Source.Round)
            .ToList();
        var baseline = StrategyStats.BaselineOf(bucket);
        var distances = StrategyDistance.Matrix(bucket);
        var clusters = StrategyClusterer.Cluster(distances);

        var strategies = new List<Strategy>();
        foreach (var cluster in clusters)
        {
            var members = cluster.Members
                .OrderBy(i => i == cluster.Medoid ? 0 : 1)
                .ThenBy(i => distances[i, cluster.Medoid])
                .Select(i => bucket[i])
                .ToList();
            var stats = StrategyStats.Of(members, baseline);
            var plan = PlanSynthesizer.Synthesize(members, 0, "");
            var name = StrategyNamer.Name(plan, side, sites);
            plan = plan with { Recording = plan.Recording with { Name = name } };
            strategies.Add(new Strategy(name, side, buy, stats, plan, members, ResponseSynthesizer.Of(members, plan, side, sites)));
        }

        // Two groups can end up with the same name; number them so the list tells them apart.
        foreach (var same in strategies.GroupBy(s => s.Name).Where(g => g.Count() > 1))
        {
            var n = 1;
            foreach (var s in same.ToList())
            {
                var i = strategies.IndexOf(s);
                var name = $"{s.Name} ({n++})";
                strategies[i] = s with { Name = name, Plan = s.Plan with { Recording = s.Plan.Recording with { Name = name } } };
            }
        }

        var clustered = clusters.Sum(c => c.Members.Count);
        return new StrategyBook(
            map,
            side,
            buy,
            strategies.OrderByDescending(s => s.Stats.Rank).ThenByDescending(s => s.Stats.Rounds).ToList(),
            bucket,
            bucket.Count - clustered,
            baseline,
            sites);
    }
}

/// <summary>Short names for strategies, from what their plans do.</summary>
public static class StrategyNamer
{
    /// <summary>A plant before this many seconds is a fast execute.</summary>
    public const float FastBefore = 35f;

    /// <summary>A plant after this many seconds is a late one.</summary>
    public const float LateAfter = 70f;

    /// <summary>Within this many units of a site's center a player holds that site.</summary>
    public const float OnSite = 1100f;

    /// <summary>When a CT setup is read.</summary>
    public const float SetupSeconds = 20f;

    public static string Name(StrategyPlan plan, Team side, SiteCenters sites) =>
        side == Team.Terrorist ? TName(plan, sites) : CtName(plan.Recording, sites);

    private static string TName(StrategyPlan plan, SiteCenters sites)
    {
        var parts = new List<string>();
        if (plan.PlantSite is { } site)
        {
            parts.Add($"{site} execute");
            parts.Add(plan.PlantSeconds switch
            {
                < FastBefore => "fast",
                > LateAfter => "late",
                _ => "default",
            });
        }
        else
        {
            // The winning rounds mostly ended without a plant: name it by where the players were heading.
            var heading = plan.Recording.Roles
                .Select(r => r.At(StrategyRound.CompareWindow(Team.Terrorist)) ?? (r.LastAlive is { } last ? r.At(last) : null))
                .OfType<Vector3>()
                .Select(p => sites.Near(p, OnSite))
                .Where(s => s is not null)
                .GroupBy(s => s)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault()?.Key;
            parts.Add(heading is { } h ? $"{h} pressure" : "Map control");
        }

        if (UtilitySummary(plan.Recording) is { Length: > 0 } utility)
            parts.Add(utility);
        return string.Join(" · ", parts);
    }

    private static string CtName(TacticRecording plan, SiteCenters sites)
    {
        int a = 0, b = 0, other = 0;
        foreach (var role in plan.Roles)
        {
            var at = role.At(SetupSeconds) ?? (role.LastAlive is { } last ? role.At(last) : null);
            if (at is not { } p)
                continue;
            switch (sites.Near(p, OnSite))
            {
                case 'A': a++; break;
                case 'B': b++; break;
                default: other++; break;
            }
        }

        var name = $"{a} A · {other} mid · {b} B";
        return UtilitySummary(plan) is { Length: > 0 } utility ? $"{name} · {utility}" : name;
    }

    private static string UtilitySummary(TacticRecording plan)
    {
        string Count(GrenadeKind kind, string one, string many)
        {
            var n = plan.Utility.Count(u => u.Kind == kind);
            return n switch { 0 => "", 1 => $"1 {one}", _ => $"{n} {many}" };
        }

        return string.Join(", ", new[]
        {
            Count(GrenadeKind.Smoke, "smoke", "smokes"),
            Count(GrenadeKind.Flash, "flash", "flashes"),
            Count(GrenadeKind.Fire, "molly", "mollies"),
            Count(GrenadeKind.HE, "HE", "HEs"),
        }.Where(s => s.Length > 0));
    }
}
