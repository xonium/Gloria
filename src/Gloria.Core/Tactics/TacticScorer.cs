using System.Numerics;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Tactics;

/// <summary>Full points up to <see cref="Full"/>, none from <see cref="Zero"/>, linear between.</summary>
public readonly record struct Tolerance(double Full, double Zero)
{
    public double Closeness(double value) =>
        value <= Full ? 1 : value >= Zero ? 0 : 1 - (value - Full) / (Zero - Full);
}

/// <param name="Thrown">The attempt's grenade matched to the planned one, or null when none came close.</param>
/// <param name="Points">0 to 1: how well it matched, place times timing.</param>
public readonly record struct UtilityScore(TacticUtility Planned, TacticUtility? Thrown, double Distance, double SecondsOff, double Points);

/// <param name="Attempt">The attempt's role that played this planned role, or null when nobody did.</param>
/// <param name="Path">0 to 1: how close the role stayed to the planned path, by checkpoint.</param>
/// <param name="Finish">0 to 1: how close it ended to where the plan ended.</param>
public readonly record struct RoleScore(int Role, int? Attempt, double Path, double Finish);

/// <summary>A run's score out of 100, with each part's share of it.</summary>
public sealed record TacticScore(
    double Total,
    double Utility,
    double Movement,
    double Finish,
    IReadOnlyList<UtilityScore> Items,
    IReadOnlyList<RoleScore> Roles);

/// <summary>
/// Scores an attempt at a tactic against its plan (docs/tactics-builder.md). Utility counts most: a grenade is matched
/// to the planned one of the same kind from the same role, and earns points by where and when it went off. Movement is
/// the distance to the planned path every second; Finish where each role ended. The tolerances are a first guess, to
/// be tuned on real attempts.
/// </summary>
public static class TacticScorer
{
    public const double UtilityPoints = 60, MovementPoints = 30, FinishPoints = 10;

    public static readonly Tolerance Timing = new(1, 4);
    public static readonly Tolerance PathDistance = new(100, 500);
    public static readonly Tolerance FinishDistance = new(64, 300);

    public static Tolerance Placement(GrenadeKind kind) => kind switch
    {
        GrenadeKind.Smoke or GrenadeKind.Fire => new(64, 256),
        GrenadeKind.Flash => new(150, 600),
        _ => new(100, 400),
    };

    /// <summary>Scores with the roles matched by <see cref="MatchRoles"/>.</summary>
    public static TacticScore Score(TacticRecording plan, TacticRecording attempt) =>
        Score(plan, attempt, MatchRoles(plan, attempt));

    /// <param name="roles">For each planned role, the attempt's role that played it, or null.</param>
    public static TacticScore Score(TacticRecording plan, TacticRecording attempt, IReadOnlyList<int?> roles)
    {
        var used = new HashSet<int>();
        var items = plan.Utility.Select(planned =>
        {
            var best = new UtilityScore(planned, null, double.NaN, double.NaN, 0);
            var bestIndex = -1;
            if (roles[planned.Role] is { } role)
            {
                for (var i = 0; i < attempt.Utility.Count; i++)
                {
                    var thrown = attempt.Utility[i];
                    if (used.Contains(i) || thrown.Role != role || thrown.Kind != planned.Kind)
                        continue;
                    var distance = Vector3.Distance(thrown.Position, planned.Position);
                    var off = thrown.Seconds - planned.Seconds;
                    var points = Placement(planned.Kind).Closeness(distance) * Timing.Closeness(Math.Abs(off));
                    if (points > best.Points || bestIndex < 0)
                    {
                        best = new UtilityScore(planned, thrown, distance, off, points);
                        bestIndex = i;
                    }
                }
            }

            if (bestIndex >= 0)
                used.Add(bestIndex);
            return best;
        }).ToList();

        var roleScores = plan.Roles.Select((role, r) =>
        {
            if (roles[r] is not { } a)
                return new RoleScore(r, null, 0, 0);
            var played = attempt.Roles[a];
            var checkpoints = new List<double>();
            for (var s = 1f; s <= plan.Seconds; s += 1)
            {
                if (role.At(s) is { } want)
                    checkpoints.Add(played.At(s) is { } got ? PathDistance.Closeness(Vector3.Distance(want, got)) : 0);
            }

            var finish = 0d;
            if (role.LastAlive is { } last && role.At(last) is { } end)
                finish = played.At(last) is { } there ? FinishDistance.Closeness(Vector3.Distance(end, there)) : 0;
            return new RoleScore(r, a, checkpoints.Count > 0 ? checkpoints.Average() : 1, finish);
        }).ToList();

        // A plan without utility (or without roles) scores on what it has.
        var parts = new List<(double Weight, double Share)>();
        if (items.Count > 0)
            parts.Add((UtilityPoints, items.Average(i => i.Points)));
        if (roleScores.Count > 0)
        {
            parts.Add((MovementPoints, roleScores.Average(r => r.Path)));
            parts.Add((FinishPoints, roleScores.Average(r => r.Finish)));
        }

        var scale = parts.Count > 0 ? 100 / parts.Sum(p => p.Weight) : 0;
        double Part(double weight) => parts.Where(p => p.Weight == weight).Sum(p => p.Weight * p.Share) * scale;
        return new TacticScore(
            Total: parts.Sum(p => p.Weight * p.Share) * scale,
            Utility: Part(UtilityPoints),
            Movement: Part(MovementPoints),
            Finish: Part(FinishPoints),
            items,
            roleScores);
    }

    /// <summary>
    /// The attempt's role for each planned role: the same player when they took part in both, otherwise the remaining
    /// players of the same team in order.
    /// </summary>
    public static IReadOnlyList<int?> MatchRoles(TacticRecording plan, TacticRecording attempt)
    {
        var result = new int?[plan.Roles.Count];
        var taken = new HashSet<int>();
        for (var r = 0; r < plan.Roles.Count; r++)
        {
            var same = attempt.Roles.ToList().FindIndex(a => a.SteamId == plan.Roles[r].SteamId);
            if (same >= 0 && taken.Add(same))
                result[r] = same;
        }

        for (var r = 0; r < plan.Roles.Count; r++)
        {
            if (result[r] is not null)
                continue;
            for (var a = 0; a < attempt.Roles.Count; a++)
            {
                if (attempt.Roles[a].Team == plan.Roles[r].Team && taken.Add(a))
                {
                    result[r] = a;
                    break;
                }
            }
        }

        return result;
    }
}
