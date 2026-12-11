using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>
/// Where a side's kills on a map were made from, as a heat map over the radar, with the viewed player's kills on top:
/// a dot where they stood, colored by how rare the spot is, and a faint line to where the victim fell.
/// </summary>
public sealed class OffAngleMapDrawable : IDrawable
{
	// Heat below this share of the hottest cell isn't drawn.
	private const float MinHeat = 0.05f;

	public MapArt? Art { get; init; }

	/// <summary>Shown instead of the map when there is nothing to draw.</summary>
	public string Message { get; init; } = "";

	public HeatGrid? Heat { get; init; }

	/// <summary>The viewed player's kills to mark.</summary>
	public IReadOnlyList<FragScore> Frags { get; init; } = [];

	/// <summary>A kill picked in the list, drawn larger with its victim.</summary>
	public Frag? Highlight { get; init; }

	/// <summary>The part of the radar to show, in radar pixels.</summary>
	public RectF View { get; init; } = new(0, 0, MapProjection.ImageSize, MapProjection.ImageSize);

	/// <summary>Which radar to show on two-level maps.</summary>
	public bool Lower { get; init; }

	public void Draw(ICanvas canvas, RectF rect)
	{
		canvas.FillColor = MapPainter.Background;
		canvas.FillRoundedRectangle(rect, 8);
		if (Art is not { } art || Message != "")
		{
			canvas.FontColor = Display.Muted;
			canvas.FontSize = 13;
			canvas.DrawString(Message, rect.Inflate(-24, -24), HorizontalAlignment.Center, VerticalAlignment.Center);
			return;
		}

		var map = art.Projection;
		var zoom = Math.Min(rect.Width / View.Width, rect.Height / View.Height);
		var origin = new PointF(rect.Center.X - View.Center.X * zoom, rect.Center.Y - View.Center.Y * zoom);
		PointF ToScreen(float wx, float wy)
		{
			var (px, py) = map.ToImage(wx, wy);
			return new PointF(origin.X + px * zoom, origin.Y + py * zoom);
		}

		canvas.SaveState();
		var clip = new PathF();
		clip.AppendRoundedRectangle(rect, 8);
		canvas.ClipPath(clip);

		var size = MapProjection.ImageSize * zoom;
		canvas.DrawImage(Lower && art.Lower is not null ? art.Lower : art.Upper, origin.X, origin.Y, size, size);
		canvas.FillColor = MapPainter.Background.WithAlpha(0.35f);
		canvas.FillRectangle(rect);

		if (Heat is { } heat)
		{
			// Whole pixels and no antialiasing, so neighbouring cells meet without seams.
			canvas.Antialias = false;
			var cell = heat.CellSize * zoom;
			for (var y = 0; y < heat.Cells; y++)
			{
				var top = MathF.Floor(origin.Y + y * cell);
				var bottom = MathF.Floor(origin.Y + (y + 1) * cell);
				for (var x = 0; x < heat.Cells; x++)
				{
					var v = heat[x, y];
					if (v < MinHeat)
						continue;

					var left = MathF.Floor(origin.X + x * cell);
					var right = MathF.Floor(origin.X + (x + 1) * cell);
					canvas.FillColor = HeatColor(v);
					canvas.FillRectangle(left, top, right - left, bottom - top);
				}
			}

			canvas.Antialias = true;
		}

		var dim = Highlight is not null;
		foreach (var f in Frags.OrderBy(f => f.Rarity))
		{
			var at = ToScreen(f.Frag.KillerAt.X, f.Frag.KillerAt.Y);
			var victim = ToScreen(f.Frag.VictimAt.X, f.Frag.VictimAt.Y);
			var color = RarityColor(f.Rarity);
			canvas.StrokeColor = color.WithAlpha(dim ? 0.15f : 0.45f);
			canvas.StrokeSize = 1;
			canvas.DrawLine(at, victim);
			// A dark rim, so the dot stands out on the hottest heat.
			canvas.FillColor = color.WithAlpha(dim ? 0.35f : 1f);
			canvas.FillCircle(at, 4.5f);
			canvas.StrokeColor = MapPainter.Background.WithAlpha(dim ? 0.35f : 0.9f);
			canvas.StrokeSize = 1.5f;
			canvas.DrawCircle(at, 4.5f);
		}

		if (Highlight is { } h && Frags.Select(f => (FragScore?)f).FirstOrDefault(f => f!.Value.Frag == h) is { } picked)
		{
			var at = ToScreen(h.KillerAt.X, h.KillerAt.Y);
			var victim = ToScreen(h.VictimAt.X, h.VictimAt.Y);
			var color = RarityColor(picked.Rarity);
			canvas.StrokeColor = color;
			canvas.StrokeSize = 2;
			canvas.StrokeDashPattern = [5, 4];
			canvas.DrawLine(at, victim);
			canvas.StrokeDashPattern = null;
			MapPainter.DrawDeath(canvas, victim, Display.Text2, 5, 2);
			MapPainter.DrawDot(canvas, at, color, 7);
		}

		canvas.RestoreState();

		canvas.FontColor = Display.Text2;
		canvas.FontSize = 12;
		var level = art.Lower is null ? "" : Lower ? " · lower level" : " · upper level";
		canvas.DrawString($"{map.Name}{level}", rect.X + 10, rect.Y + 8, rect.Width - 20, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
	}

	/// <summary>Common spots white, rare ones magenta: a hue the heat map doesn't use.</summary>
	public static readonly Color Common = Color.FromArgb("#f2f2ee");

	public static readonly Color Rare = Color.FromArgb("#e45cf5");

	public static Color RarityColor(double rarity) =>
		Lerp(Common, Rare, (float)Math.Clamp((rarity - 0.3) / (FragDensity.RareFrom - 0.3), 0, 1));

	// The heat ramp: few kills dark blue and see-through, through cyan, green and yellow, to red for the most.
	private static readonly (float At, Color Color, float Alpha)[] Ramp =
	[
		(0.00f, Color.FromArgb("#1d4ed8"), 0.10f),
		(0.20f, Color.FromArgb("#2563eb"), 0.40f),
		(0.40f, Color.FromArgb("#06b6d4"), 0.50f),
		(0.60f, Color.FromArgb("#22c55e"), 0.55f),
		(0.80f, Color.FromArgb("#facc15"), 0.62f),
		(1.00f, Color.FromArgb("#ef4444"), 0.70f),
	];

	/// <summary>The heat ramp's color for a cell, 0 to 1; shared with the Strategies map.</summary>
	public static Color HeatColor(float v)
	{
		for (var i = 1; i < Ramp.Length; i++)
		{
			if (v > Ramp[i].At)
				continue;

			var (a, b) = (Ramp[i - 1], Ramp[i]);
			var t = (v - a.At) / (b.At - a.At);
			return Lerp(a.Color, b.Color, t).WithAlpha(a.Alpha + (b.Alpha - a.Alpha) * t);
		}

		return Ramp[^1].Color.WithAlpha(Ramp[^1].Alpha);
	}

	private static Color Lerp(Color a, Color b, float t)
	{
		t = Math.Clamp(t, 0, 1);
		return new Color(a.Red + (b.Red - a.Red) * t, a.Green + (b.Green - a.Green) * t, a.Blue + (b.Blue - a.Blue) * t);
	}
}
