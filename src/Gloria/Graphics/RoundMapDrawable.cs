using Gloria.Core.Ingestion;
using Gloria.Core.Maps;
using Gloria.Core.Replays;
using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>
/// A whole round from above on the full radar: every player with their view cone and a short trail, kills, smokes,
/// fires, flashes, HEs and the bomb. Positions are interpolated between the replay's samples, so playback is smooth.
/// </summary>
public sealed class RoundMapDrawable : IDrawable
{
	// Radii in world units: a smoke is about 144 across its middle, a fire spreads to about 120.
	private const float SmokeRadius = 144;
	private const float FireRadius = 120;
	private const float HeRadius = 350;
	private const float BurstSeconds = 0.8f;
	private const float TrailSeconds = 3f;
	private const float KillLineSeconds = 1.5f;
	// The view shows at least this much of the world across, so a round spent in one corner still shows the map.
	private const float MinViewUnits = 3000;

	private static readonly Color SmokeColor = Color.FromArgb("#c9ccd3");
	private static readonly Color FireColor = Color.FromArgb("#f06a23");
	private static readonly Color BombColor = Color.FromArgb("#ff4d4d");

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

		var tick = Tick;
		var sample = replay.SampleOf(tick);
		var i = (int)sample;
		var j = Math.Min(i + 1, replay.SampleCount - 1);
		var t = (float)(sample - i);

		DrawUtility(canvas, replay, tick, ToScreen, Units, LevelAlpha);

		// Trails: where each living player was over the last few seconds.
		var trailFrom = (int)Math.Max(0, replay.SampleOf(tick - TrailSeconds * replay.TickRate));
		foreach (var p in replay.Players)
		{
			if (!IsAlive(replay, p, i, tick))
				continue;

			var from = trailFrom;
			while (from < i && !p.Has(from, ReplayFlags.Alive))
				from++;
			MapPainter.DrawPath(canvas, p.X, p.Y, from, i, TeamColor(p.Team).WithAlpha(0.35f * LevelAlpha(p.Z[i])), ToScreen, 2);
		}

		// Where players died, in their team's color.
		// Plain loops from here on: this runs every frame, and LINQ would allocate for each player and kill.
		foreach (var kill in replay.Kills)
		{
			if (kill.Tick > tick)
				continue;

			var victim = PlayerOf(replay, kill.Victim);
			var color = TeamColor(victim?.Team ?? Team.None).WithAlpha(0.9f * LevelAlpha(kill.Position.Z));
			MapPainter.DrawDeath(canvas, ToScreen(kill.Position.X, kill.Position.Y), color, 5, 2.5f);
		}

		DrawBomb(canvas, replay, tick, ToScreen, Units, LevelAlpha);

		// Living players, the viewed one last so it is on top.
		for (var n = 0; n <= replay.Players.Count; n++)
		{
			var p = n < replay.Players.Count ? replay.Players[n] : PlayerOf(replay, ViewedSteamId);
			if (p is null || (n < replay.Players.Count && p.SteamId == ViewedSteamId))
				continue;

			if (!p.Has(i, ReplayFlags.Present) || !IsAlive(replay, p, i, tick))
				continue;

			var bothPresent = p.Has(j, ReplayFlags.Present) && p.Has(j, ReplayFlags.Alive);
			var x = bothPresent ? Lerp(p.X[i], p.X[j], t) : p.X[i];
			var y = bothPresent ? Lerp(p.Y[i], p.Y[j], t) : p.Y[i];
			var yaw = bothPresent ? LerpAngle(p.Yaw[i], p.Yaw[j], t) : p.Yaw[i];
			var at = ToScreen(x, y);
			var alpha = LevelAlpha(p.Z[i]);
			var color = TeamColor(p.Team);

			MapPainter.DrawCone(canvas, at, yaw, color, 30, 0.25f * alpha);
			if (p.SteamId == ViewedSteamId)
			{
				canvas.StrokeColor = Colors.White.WithAlpha(alpha);
				canvas.StrokeSize = 2;
				canvas.DrawCircle(at, 10);
			}

			if (alpha < 1)
			{
				canvas.StrokeColor = color.WithAlpha(alpha + 0.3f);
				canvas.StrokeSize = 2;
				canvas.DrawCircle(at, 5);
			}
			else
			{
				MapPainter.DrawDot(canvas, at, color, 5.5f);
			}

			if (p.Has(i, ReplayFlags.HasBomb))
			{
				canvas.FillColor = BombColor;
				canvas.FillRectangle(at.X + 3, at.Y - 9, 6, 6);
			}

			canvas.FontColor = Display.Text.WithAlpha(0.9f * alpha);
			canvas.FontSize = 10;
			canvas.DrawString(Short(Names.GetValueOrDefault(p.SteamId, "")), at.X + 8, at.Y + 2, 110, 13, HorizontalAlignment.Left, VerticalAlignment.Top);
		}

		// The killer's line to the victim, fading out.
		foreach (var kill in replay.Kills)
		{
			if (kill.Tick > tick || tick - kill.Tick >= KillLineSeconds * replay.TickRate)
				continue;

			if (kill.Attacker is not { } attacker || PlayerOf(replay, attacker) is not { } killer)
				continue;

			var at = (int)replay.SampleOf(kill.Tick);
			var fade = 1 - (float)((tick - kill.Tick) / (KillLineSeconds * replay.TickRate));
			canvas.StrokeColor = Colors.White.WithAlpha(0.8f * fade);
			canvas.StrokeSize = 1.5f;
			canvas.StrokeDashPattern = [5, 3];
			canvas.DrawLine(ToScreen(killer.X[at], killer.Y[at]), ToScreen(kill.Position.X, kill.Position.Y));
			canvas.StrokeDashPattern = null;
		}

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

	public static Color TeamColor(Team team) => team switch
	{
		Team.CounterTerrorist => Display.CtColor,
		Team.Terrorist => Display.TColor,
		_ => Display.Muted,
	};

	/// <summary>Alive at the sample and not killed by this tick (the kill is exact, the sample can lag).</summary>
	private static bool IsAlive(RoundReplay replay, ReplayPlayer p, int sample, double tick)
	{
		if (!p.Has(sample, ReplayFlags.Alive))
			return false;

		foreach (var kill in replay.Kills)
		{
			if (kill.Victim == p.SteamId && kill.Tick <= tick)
				return false;
		}

		return true;
	}

	private static ReplayPlayer? PlayerOf(RoundReplay replay, ulong steamId)
	{
		foreach (var p in replay.Players)
		{
			if (p.SteamId == steamId)
				return p;
		}

		return null;
	}

	private static void DrawUtility(ICanvas canvas, RoundReplay replay, double tick, Func<float, float, PointF> toScreen, Func<float, float> units, Func<float, float> levelAlpha)
	{
		var rate = replay.TickRate;
		foreach (var u in replay.Utility)
		{
			var age = (float)((tick - u.StartTick) / rate);
			if (age < 0)
				continue;

			var at = toScreen(u.Position.X, u.Position.Y);
			var level = levelAlpha(u.Position.Z);
			var thrower = u.Thrower is { } by ? PlayerOf(replay, by) : null;
			var team = TeamColor(thrower?.Team ?? Team.None);
			var left = (float)((u.EndTick - tick) / rate);
			switch (u.Kind)
			{
				case GrenadeKind.Smoke when left > 0:
				{
					// Blooms over a second, thins out over the last two.
					var fade = Math.Clamp(Math.Min(age / 1f, left / 2f), 0, 1);
					var radius = units(SmokeRadius) * (0.6f + 0.4f * Math.Min(age, 1));
					canvas.FillColor = SmokeColor.WithAlpha(0.7f * fade * level);
					canvas.FillCircle(at, radius);
					canvas.StrokeColor = team.WithAlpha(0.8f * fade * level);
					canvas.StrokeSize = 1.5f;
					canvas.DrawCircle(at, radius);
					break;
				}
				case GrenadeKind.Fire when left > 0:
				{
					var fade = Math.Clamp(Math.Min(age / 0.5f, left / 1f), 0, 1);
					var radius = units(FireRadius) * (0.5f + 0.5f * Math.Min(age / 2f, 1));
					canvas.FillColor = FireColor.WithAlpha(0.45f * fade * level);
					canvas.FillCircle(at, radius);
					canvas.StrokeColor = FireColor.WithAlpha(0.9f * fade * level);
					canvas.StrokeSize = 1.5f;
					canvas.StrokeDashPattern = [3, 3];
					canvas.DrawCircle(at, radius);
					canvas.StrokeDashPattern = null;
					break;
				}
				case GrenadeKind.Flash when age < BurstSeconds:
				{
					var fade = 1 - age / BurstSeconds;
					canvas.FillColor = Colors.White.WithAlpha(0.85f * fade * level);
					canvas.FillCircle(at, 4 + 14 * age / BurstSeconds);
					break;
				}
				case GrenadeKind.HE when age < BurstSeconds:
				{
					var fade = 1 - age / BurstSeconds;
					canvas.StrokeColor = FireColor.WithAlpha(0.9f * fade * level);
					canvas.StrokeSize = 2;
					canvas.DrawCircle(at, units(HeRadius) * (0.3f + 0.7f * age / BurstSeconds));
					canvas.FillColor = FireColor.WithAlpha(0.8f * fade * level);
					canvas.FillCircle(at, 4);
					break;
				}
				case GrenadeKind.Decoy when left > 0:
					canvas.StrokeColor = team.WithAlpha(0.7f * level);
					canvas.StrokeSize = 1.5f;
					canvas.StrokeDashPattern = [2, 2];
					canvas.DrawCircle(at, 6);
					canvas.StrokeDashPattern = null;
					break;
			}
		}
	}

	private static void DrawBomb(ICanvas canvas, RoundReplay replay, double tick, Func<float, float, PointF> toScreen, Func<float, float> units, Func<float, float> levelAlpha)
	{
		var state = BombState.At(replay, tick);
		if (state.Position is not { } position)
			return;

		var at = toScreen(position.X, position.Y);
		var level = levelAlpha(position.Z);
		switch (state.Kind)
		{
			case BombStateKind.Dropped:
				canvas.FillColor = BombColor.WithAlpha(level);
				canvas.FillRectangle(at.X - 4, at.Y - 4, 8, 8);
				canvas.StrokeColor = Colors.White.WithAlpha(0.8f * level);
				canvas.StrokeSize = 1;
				canvas.DrawRectangle(at.X - 4, at.Y - 4, 8, 8);
				break;
			case BombStateKind.Planted:
			{
				// Pulses faster as the timer runs down, like the game's beep.
				var left = state.SecondsLeft ?? BombState.TimerSeconds;
				var period = Math.Max(0.25, left / BombState.TimerSeconds * 1.2);
				var phase = (float)((replay.Seconds(tick - state.Since) % period) / period);
				canvas.StrokeColor = BombColor.WithAlpha((1 - phase) * level);
				canvas.StrokeSize = 2;
				canvas.DrawCircle(at, 7 + 12 * phase);
				canvas.FillColor = BombColor.WithAlpha(level);
				canvas.FillRectangle(at.X - 5, at.Y - 5, 10, 10);
				break;
			}
			case BombStateKind.Defused:
				canvas.FillColor = Display.CtColor.WithAlpha(level);
				canvas.FillRectangle(at.X - 5, at.Y - 5, 10, 10);
				break;
			case BombStateKind.Exploded:
			{
				var age = (float)replay.Seconds(tick - state.Since);
				var fade = Math.Clamp(1 - age / 2f, 0, 1);
				canvas.FillColor = FireColor.WithAlpha(0.5f * fade * level);
				canvas.FillCircle(at, units(500) * Math.Min(1, 0.3f + age));
				canvas.FillColor = BombColor.WithAlpha(level);
				canvas.FillRectangle(at.X - 5, at.Y - 5, 10, 10);
				break;
			}
		}
	}

	private static string Short(string name) => name.Length <= 14 ? name : name[..13] + "…";

	private static float Lerp(float a, float b, float t) => a + (b - a) * t;

	private static float LerpAngle(float a, float b, float t)
	{
		var delta = ((b - a) % 360 + 540) % 360 - 180;
		return a + delta * t;
	}
}
