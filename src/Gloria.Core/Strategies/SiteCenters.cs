using System.Numerics;

namespace Gloria.Core.Strategies;

/// <summary>
/// Where a map's bombsites are, taken as the median of where the bomb was planted on each in the imported rounds. The
/// demos only name the site of a plant, not where the sites are.
/// </summary>
public sealed record SiteCenters(Vector3? A, Vector3? B)
{
    public static readonly SiteCenters None = new(null, null);

    public static SiteCenters From(IEnumerable<(char Site, Vector3 Position)> plants)
    {
        var list = plants.ToList();
        return new SiteCenters(Median(list.Where(p => p.Site == 'A')), Median(list.Where(p => p.Site == 'B')));
    }

    /// <summary>The nearer site within <paramref name="within"/> units, or null.</summary>
    public char? Near(Vector3 at, float within)
    {
        var da = A is { } a ? Vector2.Distance(Flat(a), Flat(at)) : float.PositiveInfinity;
        var db = B is { } b ? Vector2.Distance(Flat(b), Flat(at)) : float.PositiveInfinity;
        if (Math.Min(da, db) > within)
            return null;
        return da <= db ? 'A' : 'B';
    }

    /// <summary>Distance to the nearer known site, flat; null when no site is known.</summary>
    public float? DistanceToNearest(Vector3 at)
    {
        float? best = null;
        foreach (var site in new[] { A, B })
        {
            if (site is { } s)
            {
                var d = Vector2.Distance(Flat(s), Flat(at));
                best = best is null ? d : Math.Min(best.Value, d);
            }
        }

        return best;
    }

    private static Vector2 Flat(Vector3 v) => new(v.X, v.Y);

    private static Vector3? Median(IEnumerable<(char Site, Vector3 Position)> plants)
    {
        var points = plants.Select(p => p.Position).ToList();
        if (points.Count == 0)
            return null;
        return new Vector3(
            Middle(points.Select(p => p.X)),
            Middle(points.Select(p => p.Y)),
            Middle(points.Select(p => p.Z)));
    }

    internal static float Middle(IEnumerable<float> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
            return float.NaN;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
