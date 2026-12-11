using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>A strategy's plan: role paths and utility, plus where and when the bomb goes down.</summary>
public sealed record StrategyPlan(TacticRecording Recording, char? PlantSite, float? PlantSeconds, Vector3? PlantPosition);

/// <summary>
/// Turns a group of rounds into one plan, from the rounds it won (all of them when it won fewer than two).
/// <list type="bullet">
/// <item>Roles come from the most typical winning round; every other round's players are paired with them by who went
/// where in the opening (<see cref="StrategyDistance.MatchRoles"/>).</item>
/// <item>Each role's path is the most typical of the paths its players took (the medoid), not an average: an average of
/// two ways around a wall goes through it. Only paths that lasted (<see cref="LastedShare"/>) are picked from.</item>
/// <item>A grenade is in the plan when the role threw one of that kind to about the same spot in at least
/// <see cref="UtilityShare"/> of the rounds, at the median time and spot.</item>
/// </list>
/// </summary>
public static class PlanSynthesizer
{
    /// <summary>Grenades of one kind from one role within this many units are the same grenade.</summary>
    public const float SameSpot = 300f;

    /// <summary>A role's path is picked among those alive for at least this share of the longest one.</summary>
    public const float LastedShare = 0.8f;

    /// <summary>The share of the rounds a grenade must be in to be part of the plan.</summary>
    public const double UtilityShare = 0.5;

    /// <param name="rounds">The group's rounds.</param>
    /// <param name="medoid">Index into <paramref name="rounds"/> of the group's most typical round.</param>
    /// <param name="fromWinners">
    /// Build from the winning rounds (a plan to copy); false builds from every round (what a side most often did).
    /// </param>
    public static StrategyPlan Synthesize(IReadOnlyList<StrategyRound> rounds, int medoid, string name, bool fromWinners = true)
    {
        var winners = rounds.Where(r => r.Won).ToList();
        var source = fromWinners && winners.Count >= 2 ? winners : rounds.ToList();
        var reference = source.Contains(rounds[medoid])
            ? rounds[medoid]
            : source.MinBy(a => source.Sum(b => StrategyDistance.Between(a, b)))!;

        var plan = reference.Recording;
        var seconds = source.Max(r => r.Recording.Seconds);

        // Every round's role for each reference role.
        var pairings = source.Select(r => (Round: r, Roles: r == reference
            ? Enumerable.Range(0, plan.Roles.Count).Select(i => (int?)i).ToList()
            : StrategyDistance.MatchRoles(plan, r.Recording, Math.Min(reference.CompareSeconds, r.CompareSeconds)))).ToList();

        var roles = new List<TacticRole>();
        for (var role = 0; role < plan.Roles.Count; role++)
        {
            var paths = pairings
                .Where(p => p.Roles[role] is not null)
                .Select(p => p.Round.Recording.Roles[p.Roles[role]!.Value])
                .ToList();
            // A player who died early matches everyone on the walk out of spawn, so only paths that lasted are candidates.
            var longest = paths.Max(p => p.LastAlive ?? 0);
            var candidates = paths.Where(p => (p.LastAlive ?? 0) >= LastedShare * longest).ToList();
            var typical = candidates.MinBy(a => paths.Sum(b => StrategyDistance.PathCost(a, b, seconds)))!;
            roles.Add(new TacticRole($"Player {role + 1}", (ulong)(role + 1), plan.Roles[role].Team, typical.X, typical.Y, typical.Z));
        }

        var utility = ConsensusUtility(pairings, source.Count);
        var plants = source.Where(r => r.PlantSite is not null).ToList();
        var site = plants.Count * 2 >= source.Count
            ? plants.GroupBy(r => r.PlantSite).MaxBy(g => g.Count())!.Key
            : null;
        var onSite = plants.Where(r => r.PlantSite == site).ToList();

        return new StrategyPlan(
            new TacticRecording(plan.Map, name, seconds, roles, utility),
            site,
            site is null ? null : SiteCenters.Middle(onSite.Select(r => r.PlantSeconds!.Value)),
            site is null ? null : MedianPoint(onSite.Select(r => r.PlantPosition).OfType<Vector3>()));
    }

    private static List<TacticUtility> ConsensusUtility(
        IReadOnlyList<(StrategyRound Round, IReadOnlyList<int?> Roles)> pairings, int rounds)
    {
        var groups = new List<(GrenadeKind Kind, int Role, List<(int Round, TacticUtility Item)> Items)>();
        for (var r = 0; r < pairings.Count; r++)
        {
            var (round, roles) = pairings[r];
            foreach (var item in round.Recording.Utility)
            {
                var role = Array.IndexOf(roles.ToArray(), (int?)item.Role);
                if (role < 0)
                    continue;

                var group = groups.FirstOrDefault(g => g.Kind == item.Kind && g.Role == role
                    && Vector3.Distance(MedianPoint(g.Items.Select(i => i.Item.Position)), item.Position) <= SameSpot);
                if (group.Items is null)
                    groups.Add((item.Kind, role, [(r, item)]));
                else
                    group.Items.Add((r, item));
            }
        }

        var needed = Math.Max(rounds >= 2 ? 2 : 1, (int)Math.Ceiling(rounds * UtilityShare));
        return groups
            .Where(g => g.Items.Select(i => i.Round).Distinct().Count() >= needed)
            .Select(g =>
            {
                var items = g.Items.Select(i => i.Item).ToList();
                var origins = items.Select(i => i.Origin).OfType<Vector3>().ToList();
                var thrown = items.Select(i => i.ThrownSeconds).OfType<float>().ToList();
                return new TacticUtility(
                    g.Role,
                    g.Kind,
                    SiteCenters.Middle(items.Select(i => i.Seconds)),
                    MedianPoint(items.Select(i => i.Position)),
                    origins.Count > 0 ? MedianPoint(origins) : null,
                    thrown.Count > 0 ? SiteCenters.Middle(thrown) : null);
            })
            .OrderBy(u => u.Seconds)
            .ToList();
    }

    private static Vector3 MedianPoint(IEnumerable<Vector3> points)
    {
        var list = points.ToList();
        return new Vector3(
            SiteCenters.Middle(list.Select(p => p.X)),
            SiteCenters.Middle(list.Select(p => p.Y)),
            SiteCenters.Middle(list.Select(p => p.Z)));
    }
}
