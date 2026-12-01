using Gloria.Services;

namespace Gloria.Graphics;

/// <summary>Players and paths on a radar, shared by the encounter map and the round replay.</summary>
public static class MapPainter
{
	public static readonly Color Background = Color.FromArgb("#111316");

	/// <summary>A polyline through the points from <paramref name="from"/> to <paramref name="to"/>.</summary>
	public static void DrawPath(ICanvas canvas, float[] xs, float[] ys, int from, int to, Color color, Func<float, float, PointF> toScreen, float width = 2)
	{
		if (to <= from)
			return;

		var path = new PathF(toScreen(xs[from], ys[from]));
		for (var i = from + 1; i <= to; i++)
			path.LineTo(toScreen(xs[i], ys[i]));

		canvas.StrokeColor = color;
		canvas.StrokeSize = width;
		canvas.StrokeLineJoin = LineJoin.Round;
		canvas.DrawPath(path);
	}

	/// <summary>A cross where a player died.</summary>
	public static void DrawDeath(ICanvas canvas, PointF at, Color color, float size = 6, float width = 2.5f)
	{
		canvas.StrokeColor = color;
		canvas.StrokeSize = width;
		canvas.DrawLine(at.X - size, at.Y - size, at.X + size, at.Y + size);
		canvas.DrawLine(at.X - size, at.Y + size, at.X + size, at.Y - size);
	}

	/// <summary>The view cone; yaw is the game's, counter-clockwise from world +X, and screen y points down.</summary>
	public static void DrawCone(ICanvas canvas, PointF at, float yaw, Color color, float length, float alpha = 0.22f)
	{
		const float halfCone = 22;
		var cone = new PathF(at);
		for (var a = -halfCone; a <= halfCone; a += 4)
		{
			var radians = float.DegreesToRadians(yaw + a);
			cone.LineTo(at.X + MathF.Cos(radians) * length, at.Y - MathF.Sin(radians) * length);
		}

		cone.Close();
		canvas.FillColor = color.WithAlpha(alpha);
		canvas.FillPath(cone);
	}

	/// <summary>A dot with a white rim.</summary>
	public static void DrawDot(ICanvas canvas, PointF at, Color color, float radius = 6)
	{
		canvas.FillColor = color;
		canvas.StrokeColor = Colors.White;
		canvas.StrokeSize = 1.5f;
		canvas.FillCircle(at, radius);
		canvas.DrawCircle(at, radius);
	}

	/// <summary>A dot with a view cone and a label, or a cross when dead.</summary>
	public static void DrawPlayer(ICanvas canvas, PointF at, float yaw, Color color, bool dead, string label)
	{
		if (dead)
		{
			DrawDeath(canvas, at, color);
		}
		else
		{
			DrawCone(canvas, at, yaw, color, 46);
			DrawDot(canvas, at, color);
		}

		canvas.FontColor = Display.Text;
		canvas.FontSize = 11;
		canvas.DrawString(label, at.X + 9, at.Y + 4, 140, 14, HorizontalAlignment.Left, VerticalAlignment.Top);
	}
}
