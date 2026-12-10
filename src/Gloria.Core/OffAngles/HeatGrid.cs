using System.Numerics;
using Gloria.Core.Maps;

namespace Gloria.Core.OffAngles;

/// <summary>
/// A heat map over a radar: kills binned into square cells of the 1024 px radar and blurred, then scaled so the
/// hot spots reach 1. A mask (the radar's opaque share per cell) keeps heat from bleeding off the map.
/// </summary>
public sealed class HeatGrid
{
    /// <summary>Cells across the radar: 4 px each.</summary>
    public const int DefaultCells = 256;

    /// <summary>
    /// The spread drawn, in world units. Tighter than <see cref="FragDensity.Bandwidth"/>, which smooths for scoring;
    /// on the map, spots should stay apart.
    /// </summary>
    public const float DisplaySpread = 110f;

    /// <summary>
    /// The share of heated cells that stay below 1. Scaling to the single hottest cell left everything else faint.
    /// </summary>
    public const double ScalePercentile = 0.98;

    private HeatGrid(int cells, float[] values)
    {
        Cells = cells;
        Values = values;
    }

    /// <summary>Cells across (and down) the radar.</summary>
    public int Cells { get; }

    /// <summary>Row by row from the radar's top left, 0 to 1.</summary>
    public float[] Values { get; }

    /// <summary>The size of a cell in radar pixels.</summary>
    public float CellSize => MapProjection.ImageSize / Cells;

    public float this[int x, int y] => Values[y * Cells + x];

    /// <param name="mask">
    /// Per cell, row by row, how much of it is on the map (0 to 1); null for no mask. Its length must be
    /// <paramref name="cells"/> squared.
    /// </param>
    public static HeatGrid Build(
        IEnumerable<Vector2> worldPoints,
        MapProjection map,
        int cells = DefaultCells,
        float spread = DisplaySpread,
        float[]? mask = null)
    {
        if (mask is not null && mask.Length != cells * cells)
            throw new ArgumentException($"The mask needs {cells * cells} cells, not {mask.Length}.", nameof(mask));

        var grid = new float[cells * cells];
        var cellSize = MapProjection.ImageSize / cells;
        foreach (var p in worldPoints)
        {
            var (px, py) = map.ToImage(p.X, p.Y);
            var x = (int)(px / cellSize);
            var y = (int)(py / cellSize);
            if (x >= 0 && y >= 0 && x < cells && y < cells)
                grid[y * cells + x]++;
        }

        var sigma = spread / map.Scale / cellSize;
        var kernel = Kernel(sigma);
        var blurred = Blur(Blur(grid, cells, kernel, horizontal: true), cells, kernel, horizontal: false);
        if (mask is not null)
        {
            for (var i = 0; i < blurred.Length; i++)
                blurred[i] *= mask[i];
        }

        var heated = blurred.Where(v => v > 0).Order().ToArray();
        if (heated.Length > 0)
        {
            var top = heated[(int)Math.Min(heated.Length - 1, Math.Floor(heated.Length * ScalePercentile))];
            for (var i = 0; i < blurred.Length; i++)
                blurred[i] = Math.Min(1f, blurred[i] / top);
        }

        return new HeatGrid(cells, blurred);
    }

    private static float[] Kernel(float sigma)
    {
        var radius = Math.Max(1, (int)MathF.Ceiling(3 * sigma));
        var kernel = new float[2 * radius + 1];
        for (var i = -radius; i <= radius; i++)
            kernel[i + radius] = sigma <= 0 ? (i == 0 ? 1 : 0) : MathF.Exp(-i * i / (2 * sigma * sigma));
        return kernel;
    }

    private static float[] Blur(float[] source, int cells, float[] kernel, bool horizontal)
    {
        var radius = kernel.Length / 2;
        var result = new float[source.Length];
        for (var y = 0; y < cells; y++)
        {
            for (var x = 0; x < cells; x++)
            {
                var value = source[y * cells + x];
                if (value == 0)
                    continue;

                for (var k = -radius; k <= radius; k++)
                {
                    var tx = horizontal ? x + k : x;
                    var ty = horizontal ? y : y + k;
                    if (tx >= 0 && ty >= 0 && tx < cells && ty < cells)
                        result[ty * cells + tx] += value * kernel[k + radius];
                }
            }
        }

        return result;
    }
}
