using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Gloria.Core.Replays;
using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>
/// A strategy's plan on the radar: each role's whole path faintly, the plan played back at <see cref="Tick"/> by
/// <see cref="RoundScenePainter"/> (players, utility with its throw lines, the plant), and optionally a heat map of
/// where the strategy's winning rounds had their players at that moment.
/// </summary>
public sealed class StrategyMapDrawable : IDrawable
{
	// Heat below this share of the hottest cell isn't drawn.
	private const float MinHeat = 0.08f;

	public RoundReplay? Plan { get; set; }

	public MapArt? Art { get; set; }

	public IReadOnlyDictionary<ulong, string> Names { get; set; } = new Dictionary<ulong, string>();

	/// <summary>Plan tick (0 is the freeze end), fractional while playing.</summary>
	public double Tick { get; set; }

	public HeatGrid? Heat { get; set; }

	/// <summary>Recent deaths in the strategy's real rounds: where, whose, and how faint (1 just now, toward 0 older).</summary>
	public IReadOnlyList<(System.Numerics.Vector3 At, Core.Ingestion.Team Team, float Alpha)> Deaths { get; set; } = [];

	/// <summary>The part of the radar to show, in radar pixels.</summary>
	public RectF View { get; set; } = new(0, 0, MapProjection.ImageSize, MapProjection.ImageSize);

	public bool Lower { get; set; }

	/// <summary>Shown instead of the map when there is nothing to draw.</summary>
	public string Message { get; set; } = "";

	public void Draw(ICanvas canvas, RectF rect)
	{
		canvas.FillColor = MapPainter.Background;
		canvas.FillRoundedRectangle(rect, 8);
		if (Art is not { } art || Plan is not { } plan || Message != "")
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

		float Units(float worldUnits) => worldUnits / map.Scale * zoom;
		var lower = Lower && art.Lower is not null;
		float LevelAlpha(float z) => art.Lower is not null && map.IsLower(z) != lower ? 0.35f : 1f;

		canvas.SaveState();
		var clip = new PathF();
		clip.AppendRoundedRectangle(rect, 8);
		canvas.ClipPath(clip);

		var size = MapProjection.ImageSize * zoom;
		canvas.DrawImage(lower ? art.Lower! : art.Upper, origin.X, origin.Y, size, size);
		canvas.FillColor = MapPainter.Background.WithAlpha(0.3f);
		canvas.FillRectangle(rect);

		if (Heat is { } heat)
		{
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
					canvas.FillColor = OffAngleMapDrawable.HeatColor(v).WithAlpha(0.75f);
					canvas.FillRectangle(left, top, right - left, bottom - top);
				}
			}

			canvas.Antialias = true;
		}

		foreach (var (at, team, alpha) in Deaths)
			MapPainter.DrawDeath(canvas, ToScreen(at.X, at.Y), RoundScenePainter.TeamColor(team).WithAlpha(alpha * LevelAlpha(at.Z)), 5, 2f);

		// The whole plan faintly, so where each role is heading shows before it gets there.
		foreach (var p in plan.Players)
		{
			var last = p.Flags.Length - 1;
			while (last > 0 && !p.Has(last, ReplayFlags.Alive))
				last--;
			MapPainter.DrawPath(canvas, p.X, p.Y, 0, last, RoundScenePainter.TeamColor(p.Team).WithAlpha(0.22f), ToScreen, 1.5f);
		}

		foreach (var u in plan.Utility)
		{
			if (u.StartTick <= Tick)
				continue;
			var at = ToScreen(u.Position.X, u.Position.Y);
			canvas.StrokeColor = Display.Text2.WithAlpha(0.5f * LevelAlpha(u.Position.Z));
			canvas.StrokeSize = 1;
			canvas.StrokeDashPattern = [2, 3];
			canvas.DrawCircle(at, u.Kind == Core.Ingestion.GrenadeKind.Smoke ? Units(144) : 5);
			canvas.StrokeDashPattern = null;
		}

		RoundScenePainter.Draw(canvas, plan, Tick, new MapFrame(ToScreen, Units, LevelAlpha), new RoundSceneStyle(Names, 0, RoundSceneStyle.NoneHidden));
		canvas.RestoreState();

		canvas.FontColor = Display.Text2;
		canvas.FontSize = 12;
		var level = art.Lower is null ? "" : lower ? " · lower level" : " · upper level";
		canvas.DrawString($"{map.Name}{level}", rect.X + 10, rect.Y + 8, rect.Width - 20, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
	}
}
