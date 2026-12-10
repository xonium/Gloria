using System.Numerics;
using Gloria.Core.Ingestion;

namespace Gloria.Core.OffAngles;

/// <summary>How uncommon the spot a frag was made from is, among the kills made by the same side on the same map.</summary>
/// <param name="Rarity">
/// 0 to 1: the share of the side's kills made from a more common spot. 0.95 means only 5% came from spots as rare.
/// </param>
/// <param name="Nearby">
/// Kills from within <see cref="FragDensity.NearbyRadius"/> units (and about a floor's height) in other demos, by other players.
/// </param>
/// <param name="LowConfidence">The side has fewer than <see cref="FragDensity.MinFrags"/> kills on the map, so the rarity is rough.</param>
public readonly record struct FragScore(Frag Frag, double Rarity, int Nearby, bool LowConfidence);

/// <summary>
/// A kernel density over where kills were made from, per side. A frag is scored by the density at its spot, counted
/// without its own demo and without its killer's other kills, so a player's favourite spot isn't common because they
/// use it. The density is then ranked among every kill of the side, each counted the same way.
/// </summary>
/// <remarks>
/// Density and not the distance to the nearest peak: a frag is a small peak of its own, and a spot on the slope of a
/// big peak can be far from its top and still common.
/// </remarks>
public sealed class FragDensity
{
    /// <summary>Horizontal spread of each kill, in world units (a standard deviation).</summary>
    public const float Bandwidth = 200f;

    /// <summary>
    /// Vertical spread of each kill: a box or a ledge is another spot than the floor beside it, a ramp is roughly one.
    /// </summary>
    public const float HeightBandwidth = 64f;

    /// <summary>The radius of <see cref="FragScore.Nearby"/>.</summary>
    public const float NearbyRadius = 250f;

    /// <summary>Below this many kills of a side on a map, rarities are marked rough.</summary>
    public const int MinFrags = 200;

    /// <summary>Kills at least this rare count as from a rare spot.</summary>
    public const double RareFrom = 0.9;

    // Kernels further than this are ignored; the spatial index is built on it.
    private const float Cutoff = 3 * Bandwidth;

    private readonly Dictionary<Team, Side> _sides = [];

    public FragDensity(IEnumerable<Frag> frags)
    {
        foreach (var group in frags.GroupBy(f => f.Side))
            _sides[group.Key] = new Side(group.ToArray());
    }

    /// <summary>How many kills the side has on the map.</summary>
    public int Count(Team side) => _sides.TryGetValue(side, out var s) ? s.Frags.Length : 0;

    /// <summary>The side's kills.</summary>
    public IReadOnlyList<Frag> Frags(Team side) => _sides.TryGetValue(side, out var s) ? s.Frags : [];

    /// <summary>Scores a kill against the side's other kills; it need not be one of them.</summary>
    public FragScore Score(Frag frag)
    {
        if (!_sides.TryGetValue(frag.Side, out var side))
            return new FragScore(frag, 1, 0, true);

        var (density, nearby) = side.DensityAt(frag);
        return new FragScore(frag, side.Rarity(density), nearby, side.Frags.Length < MinFrags);
    }

    private sealed class Side
    {
        private readonly Dictionary<(int, int), List<int>> _cells = [];
        // Every kill's own density, counted as a scored kill's is, in order.
        private readonly float[] _sorted;

        public Side(Frag[] frags)
        {
            Frags = frags;
            for (var i = 0; i < frags.Length; i++)
            {
                var cell = CellOf(frags[i].KillerAt);
                if (!_cells.TryGetValue(cell, out var list))
                    _cells[cell] = list = [];
                list.Add(i);
            }

            _sorted = frags.Select(f => DensityAt(f).Density).Order().ToArray();
        }

        public Frag[] Frags { get; }

        public (float Density, int Nearby) DensityAt(Frag frag)
        {
            var at = frag.KillerAt;
            var (cx, cy) = CellOf(at);
            var density = 0f;
            var nearby = 0;
            for (var x = cx - 1; x <= cx + 1; x++)
            {
                for (var y = cy - 1; y <= cy + 1; y++)
                {
                    if (!_cells.TryGetValue((x, y), out var list))
                        continue;

                    foreach (var i in list)
                    {
                        var other = Frags[i];
                        if (other.Demo == frag.Demo || other.Killer == frag.Killer)
                            continue;

                        var dx = other.KillerAt.X - at.X;
                        var dy = other.KillerAt.Y - at.Y;
                        var dz = other.KillerAt.Z - at.Z;
                        var flat = dx * dx + dy * dy;
                        if (flat > Cutoff * Cutoff)
                            continue;

                        density += MathF.Exp(-flat / (2 * Bandwidth * Bandwidth) - dz * dz / (2 * HeightBandwidth * HeightBandwidth));
                        if (flat <= NearbyRadius * NearbyRadius && MathF.Abs(dz) <= 2 * HeightBandwidth)
                            nearby++;
                    }
                }
            }

            return (density, nearby);
        }

        /// <summary>The share of the side's kills from denser spots; ties count half.</summary>
        public double Rarity(float density)
        {
            var sorted = _sorted;
            if (sorted.Length == 0)
                return 1;

            var below = LowerBound(sorted, density);
            var notAbove = UpperBound(sorted, density);
            var denser = sorted.Length - notAbove;
            var ties = notAbove - below;
            return (denser + ties / 2.0) / sorted.Length;
        }

        private static (int, int) CellOf(Vector3 at) => ((int)MathF.Floor(at.X / Cutoff), (int)MathF.Floor(at.Y / Cutoff));

        private static int LowerBound(float[] sorted, float value)
        {
            int lo = 0, hi = sorted.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (sorted[mid] < value)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        private static int UpperBound(float[] sorted, float value)
        {
            int lo = 0, hi = sorted.Length;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (sorted[mid] <= value)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }
    }
}
