using Gloria.Core.Ingestion;
using Gloria.Core.Maps;
using Gloria.Core.Replays;
using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>
/// A whole round from above, zoomed to where its players went. The round itself is drawn by
/// <see cref="RoundScenePainter"/>, shared with the duel map.
/// </summary>
public sealed class RoundMapDrawable : IDrawable
{
	// The view shows at least this much of the world across, so a round spent in one corner still shows the map.
	private const float MinViewUnits = 3000;

	public RoundReplay? Replay { get; set; }

	public MapArt? Art { get; set; }

	/// <summary>Shown instead of the map when there is no replay or no radar.</summary>
	public string Message { get; set; } = "";

	public IReadOnlyDictionary<ulong, string> Names { get; set; } = new Dictionary<ulong, string>();

	/// <summary>The viewed profile, drawn with a ring.</summary>
	public ulong ViewedSteamId { get; set; }

	/// <summary>Demo tick to draw, fractional while playing.</summary>
	public double Tick { get; set; }

	/// <summary>Which radar to show on two-level maps.</summary>
	public bool Lower { get; set; }

	public void Draw(ICanvas canvas, RectF rect)
	{
		canvas.FillColor = MapPainter.Background;
		canvas.FillRoundedRectangle(rect, 8);
		if (Replay is not { } replay || Art is not { } art)
		{
			canvas.FontColor = Display.Muted;
			canvas.FontSize = 13;
			canvas.DrawString(Message, rect.Inflate(-24, -24), HorizontalAlignment.Center, VerticalAlignment.Center);
			return;
		}

		var map = art.Projection;
		var view = ViewOf(replay, map);
		var zoom = Math.Min(rect.Width / view.Width, rect.Height / view.Height);
		var origin = new PointF(rect.Center.X - view.Center.X * zoom, rect.Center.Y - view.Center.Y * zoom);
		var size = MapProjection.ImageSize * zoom;
		PointF ToScreen(float wx, float wy)
		{
			var (px, py) = map.ToImage(wx, wy);
			return new PointF(origin.X + px * zoom, origin.Y + py * zoom);
		}

		float Units(float worldUnits) => worldUnits / map.Scale * zoom;
		var lower = Lower && art.Lower is not null;
		// Things on the other level of a two-level map are drawn faintly.
		float LevelAlpha(float z) => art.Lower is not null && map.IsLower(z) != lower ? 0.35f : 1f;

		canvas.SaveState();
		var clip = new PathF();
		clip.AppendRoundedRectangle(rect, 8);
		canvas.ClipPath(clip);

		canvas.DrawImage(lower ? art.Lower! : art.Upper, origin.X, origin.Y, size, size);
		canvas.FillColor = MapPainter.Background.WithAlpha(0.2f);
		canvas.FillRectangle(rect);

		RoundScenePainter.Draw(canvas, replay, Tick, new MapFrame(ToScreen, Units, LevelAlpha), new RoundSceneStyle(Names, ViewedSteamId, RoundSceneStyle.NoneHidden));

		canvas.RestoreState();

		canvas.FontColor = Display.Text2;
		canvas.FontSize = 12;
		var levelText = art.Lower is null ? "" : lower ? " · lower level" : " · upper level";
		canvas.DrawString($"{map.Name}{levelText}", rect.X + 10, rect.Y + 8, rect.Width - 20, 16, HorizontalAlignment.Left, VerticalAlignment.Top);
	}

	/// <summary>
	/// The part of the radar to show, in radar pixels: everywhere the round's players went, with a margin, so the
	/// map fills the view instead of the radar's empty corners. Cached per replay; it doesn't move while playing.
	/// </summary>
	private RectF ViewOf(RoundReplay replay, MapProjection map)
	{
		if (ReferenceEquals(_viewOf, replay) && _viewMap == map)
			return _view;

		float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
		void Add(float wx, float wy)
		{
			var (px, py) = map.ToImage(wx, wy);
			minX = Math.Min(minX, px);
			maxX = Math.Max(maxX, px);
			minY = Math.Min(minY, py);
			maxY = Math.Max(maxY, py);
		}

		foreach (var p in replay.Players)
		{
			for (var s = 0; s < replay.SampleCount; s++)
			{
				if (p.Has(s, ReplayFlags.Present))
					Add(p.X[s], p.Y[s]);
			}
		}

		foreach (var u in replay.Utility)
			Add(u.Position.X, u.Position.Y);

		var view = minX > maxX
			? new RectF(0, 0, MapProjection.ImageSize, MapProjection.ImageSize)
			: new RectF(minX, minY, maxX - minX, maxY - minY);
		var span = Math.Max(Math.Max(view.Width, view.Height) * 1.12f, MinViewUnits / map.Scale);
		var width = Math.Max(view.Width * 1.12f, span * 0.6f);
		var height = Math.Max(view.Height * 1.12f, span * 0.6f);
		_view = new RectF(view.Center.X - width / 2, view.Center.Y - height / 2, width, height);
		_viewOf = replay;
		_viewMap = map;
		return _view;
	}

	private RoundReplay? _viewOf;
	private MapProjection? _viewMap;
	private RectF _view;

	public static Color TeamColor(Team team) => RoundScenePainter.TeamColor(team);
}
