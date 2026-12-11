using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>How a map projects the world, built by each drawable per frame.</summary>
/// <param name="ToScreen">World x, y to a point on the canvas.</param>
/// <param name="Units">A length in world units to canvas pixels.</param>
/// <param name="LevelAlpha">The alpha for something at world altitude z: faint on the other level of a two-level map.</param>
public readonly record struct MapFrame(Func<float, float, PointF> ToScreen, Func<float, float> Units, Func<float, float> LevelAlpha);

/// <summary>What the caller of <see cref="RoundScenePainter"/> wants of the players.</summary>
/// <param name="ViewedSteamId">Drawn last, with a ring; 0 for none.</param>
/// <param name="Hidden">Players the caller draws itself: no trail, dot, label or death cross from the painter.</param>
/// <param name="PlayerAlpha">Multiplies the players' trails, cones, dots, labels and death crosses, not the utility or the bomb.</param>
public sealed record RoundSceneStyle(
	IReadOnlyDictionary<ulong, string> Names,
	ulong ViewedSteamId,
	IReadOnlySet<ulong> Hidden,
	float PlayerAlpha = 1f)
{
	public static readonly IReadOnlySet<ulong> NoneHidden = new HashSet<ulong>();
}

/// <summary>
/// What happened in a round at a tick, drawn on a radar: smokes, fires, flashes, HEs, decoys, the bomb, trails,
/// where players died, the living players with their view cones, and kill lines. Positions are interpolated between
/// the replay's samples, so playback is smooth.
/// <para>
/// Shared by the Match page's round map and the Encounter page's duel map, so both show the same round. Anything that
/// belongs to the round goes here; each map draws only what is its own (the duel map's paths, shots and duelists).
/// </para>
/// </summary>
public static class RoundScenePainter
{
	// Radii in world units: a smoke is about 144 across its middle, a fire spreads to about 120.
	private const float SmokeRadius = 144;
	private const float FireRadius = 120;
	private const float HeRadius = 350;
	private const float BurstSeconds = 0.8f;
	private const float TrailSeconds = 3f;
	private const float KillLineSeconds = 1.5f;

	private static readonly Color SmokeColor = Color.FromArgb("#c9ccd3");
	private static readonly Color FireColor = Color.FromArgb("#f06a23");
	private static readonly Color BombColor = Color.FromArgb("#ff4d4d");

	public static Color TeamColor(Team team) => team switch
	{
		Team.CounterTerrorist => Display.CtColor,
		Team.Terrorist => Display.TColor,
		_ => Display.Muted,
	};

	/// <summary>Draws the round at <paramref name="tick"/>, in order: utility, trails, deaths, bomb, players, kill lines.</summary>
	public static void Draw(ICanvas canvas, RoundReplay replay, double tick, MapFrame frame, RoundSceneStyle style)
	{
		var toScreen = frame.ToScreen;
		var levelAlpha = frame.LevelAlpha;
		var faint = style.PlayerAlpha;
		var sample = replay.SampleOf(tick);
		var i = (int)sample;
		var j = Math.Min(i + 1, replay.SampleCount - 1);
		var t = (float)(sample - i);

		DrawUtility(canvas, replay, tick, frame);

		// Trails: where each living player was over the last few seconds.
		var trailFrom = (int)Math.Max(0, replay.SampleOf(tick - TrailSeconds * replay.TickRate));
		foreach (var p in replay.Players)
		{
			if (style.Hidden.Contains(p.SteamId) || !IsAlive(replay, p, i, tick))
				continue;

			var from = trailFrom;
			while (from < i && !p.Has(from, ReplayFlags.Alive))
				from++;
			MapPainter.DrawPath(canvas, p.X, p.Y, from, i, TeamColor(p.Team).WithAlpha(0.35f * faint * levelAlpha(p.Z[i])), toScreen, 2);
		}

		// Where players died, in their team's color.
		// Plain loops from here on: this runs every frame, and LINQ would allocate for each player and kill.
		foreach (var kill in replay.Kills)
		{
			if (kill.Tick > tick || style.Hidden.Contains(kill.Victim))
				continue;

			var victim = PlayerOf(replay, kill.Victim);
			var color = TeamColor(victim?.Team ?? Team.None).WithAlpha(0.9f * faint * levelAlpha(kill.Position.Z));
			MapPainter.DrawDeath(canvas, toScreen(kill.Position.X, kill.Position.Y), color, 5, 2.5f);
		}

		DrawBomb(canvas, replay, tick, frame);

		// Living players, the viewed one last so it is on top.
		var viewed = style.ViewedSteamId;
		for (var n = 0; n <= replay.Players.Count; n++)
		{
			var p = n < replay.Players.Count ? replay.Players[n] : viewed == 0 ? null : PlayerOf(replay, viewed);
			if (p is null || (n < replay.Players.Count && p.SteamId == viewed) || style.Hidden.Contains(p.SteamId))
				continue;

			if (!p.Has(i, ReplayFlags.Present) || !IsAlive(replay, p, i, tick))
				continue;

			var bothPresent = p.Has(j, ReplayFlags.Present) && p.Has(j, ReplayFlags.Alive);
			var x = bothPresent ? Lerp(p.X[i], p.X[j], t) : p.X[i];
			var y = bothPresent ? Lerp(p.Y[i], p.Y[j], t) : p.Y[i];
			var yaw = bothPresent ? LerpAngle(p.Yaw[i], p.Yaw[j], t) : p.Yaw[i];
			var at = toScreen(x, y);
			var level = levelAlpha(p.Z[i]);
			var alpha = level * faint;
			var color = TeamColor(p.Team);

			MapPainter.DrawCone(canvas, at, yaw, color, 30, 0.25f * alpha);
			if (p.SteamId == viewed)
			{
				canvas.StrokeColor = Colors.White.WithAlpha(alpha);
				canvas.StrokeSize = 2;
				canvas.DrawCircle(at, 10);
			}

			if (level < 1)
			{
				canvas.StrokeColor = color.WithAlpha((level + 0.3f) * faint);
				canvas.StrokeSize = 2;
				canvas.DrawCircle(at, 5);
			}
			else if (faint < 1)
			{
				canvas.FillColor = color.WithAlpha(faint);
				canvas.FillCircle(at, 4.5f);
			}
			else
			{
				MapPainter.DrawDot(canvas, at, color, 5.5f);
			}

			if (p.Has(i, ReplayFlags.HasBomb))
			{
				canvas.FillColor = BombColor.WithAlpha(faint);
				canvas.FillRectangle(at.X + 3, at.Y - 9, 6, 6);
			}

			canvas.FontColor = Display.Text.WithAlpha(0.9f * alpha);
			canvas.FontSize = 10;
			canvas.DrawString(Short(style.Names.GetValueOrDefault(p.SteamId, "")), at.X + 8, at.Y + 2, 110, 13, HorizontalAlignment.Left, VerticalAlignment.Top);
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
			canvas.DrawLine(toScreen(killer.X[at], killer.Y[at]), toScreen(kill.Position.X, kill.Position.Y));
			canvas.StrokeDashPattern = null;
		}
	}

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

	private static void DrawUtility(ICanvas canvas, RoundReplay replay, double tick, MapFrame frame)
	{
		var rate = replay.TickRate;
		foreach (var u in replay.Utility)
		{
			var age = (float)((tick - u.StartTick) / rate);
			if (age < 0)
			{
				DrawFlight(canvas, replay, u, tick, frame);
				continue;
			}

			var at = frame.ToScreen(u.Position.X, u.Position.Y);
			var level = frame.LevelAlpha(u.Position.Z);
			var thrower = u.Thrower is { } by ? PlayerOf(replay, by) : null;
			var team = TeamColor(thrower?.Team ?? Team.None);
			var left = (float)((u.EndTick - tick) / rate);
			switch (u.Kind)
			{
				case GrenadeKind.Smoke when left > 0:
				{
					// Blooms over a second, thins out over the last two.
					var fade = Math.Clamp(Math.Min(age / 1f, left / 2f), 0, 1);
					var radius = frame.Units(SmokeRadius) * (0.6f + 0.4f * Math.Min(age, 1));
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
					var radius = frame.Units(FireRadius) * (0.5f + 0.5f * Math.Min(age / 2f, 1));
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
					canvas.DrawCircle(at, frame.Units(HeRadius) * (0.3f + 0.7f * age / BurstSeconds));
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

	/// <summary>
	/// A grenade on its way: a faint dashed line from where it was thrown to where it goes off, with a dot moving along
	/// it. Only replays with throws (version 2 and later) have them.
	/// </summary>
	private static void DrawFlight(ICanvas canvas, RoundReplay replay, ReplayUtility u, double tick, MapFrame frame)
	{
		if (u.ThrowOrigin is not { } origin || u.ThrowTick is not { } thrown || tick < thrown || u.StartTick <= thrown)
			return;

		var from = frame.ToScreen(origin.X, origin.Y);
		var to = frame.ToScreen(u.Position.X, u.Position.Y);
		var level = frame.LevelAlpha(u.Position.Z);
		var color = u.Kind switch
		{
			GrenadeKind.Smoke => SmokeColor,
			GrenadeKind.Fire or GrenadeKind.HE => FireColor,
			GrenadeKind.Flash => Colors.White,
			_ => TeamColor(u.Thrower is { } by ? PlayerOf(replay, by)?.Team ?? Team.None : Team.None),
		};
		canvas.StrokeColor = color.WithAlpha(0.45f * level);
		canvas.StrokeSize = 1.25f;
		canvas.StrokeDashPattern = [4, 4];
		canvas.DrawLine(from, to);
		canvas.StrokeDashPattern = null;
		var t = (float)((tick - thrown) / (u.StartTick - thrown));
		canvas.FillColor = color.WithAlpha(0.9f * level);
		canvas.FillCircle(new PointF(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t), 3f);
	}

	private static void DrawBomb(ICanvas canvas, RoundReplay replay, double tick, MapFrame frame)
	{
		var state = BombState.At(replay, tick);
		if (state.Position is not { } position)
			return;

		var at = frame.ToScreen(position.X, position.Y);
		var level = frame.LevelAlpha(position.Z);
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
				canvas.FillCircle(at, frame.Units(500) * Math.Min(1, 0.3f + age));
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
