using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Microsoft.Maui.Graphics.Platform;
using IImage = Microsoft.Maui.Graphics.IImage;

namespace Gloria.Services;

/// <summary>A map's radar images and how they line up with the world.</summary>
/// <param name="Lower">The lower level's radar, for maps that have one (Nuke, Vertigo, Train).</param>
public sealed record MapArt(MapProjection Projection, IImage Upper, IImage? Lower);

/// <summary>
/// Pre-rendered frames of a team's agent model (tools/Gloria.Sprites), one per pose and yaw step. Each frame spans
/// [<see cref="Bottom"/>, <see cref="Top"/>] game units around the feet vertically and ±<see cref="HalfWidth"/> across.
/// </summary>
public sealed class AgentSprites(int step, float bottom, float top, float halfWidth, IReadOnlyDictionary<(bool Crouch, int Yaw), IImage> frames)
{
	public float Bottom { get; } = bottom;

	public float Top { get; } = top;

	public float HalfWidth { get; } = halfWidth;

	/// <summary>
	/// The frame for an agent turned <paramref name="yaw"/> degrees counter-clockwise (seen from above) from facing the viewer.
	/// </summary>
	public IImage? Frame(bool crouch, float yaw)
	{
		var snapped = (int)MathF.Round(yaw / step) * step;
		snapped = ((snapped % 360) + 360) % 360;
		return frames.GetValueOrDefault((crouch, snapped));
	}
}

/// <summary>
/// Loads the bundled game art (Resources/Raw, from build/fetch-assets.ps1) once and keeps it: radars here, so
/// drawables never touch files while they draw.
/// </summary>
public sealed class GameArt
{
	private readonly Dictionary<string, MapArt?> _maps = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, AgentSprites?> _agents = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, float[]?> _masks = new(StringComparer.OrdinalIgnoreCase);
	private IReadOnlyDictionary<string, MapProjection>? _catalog;

	/// <summary>The radar of <paramref name="mapName"/>, or null when none is bundled.</summary>
	public async Task<MapArt?> MapAsync(string? mapName)
	{
		// Workshop maps come as "workshop/<id>/<name>".
		var name = mapName?.Split('/').Last() ?? "";
		if (_maps.TryGetValue(name, out var cached))
			return cached;

		MapArt? art = null;
		try
		{
			_catalog ??= MapProjection.ParseCatalog(await ReadTextAsync("maps/maps.json"));
			if (_catalog.TryGetValue(name, out var projection))
			{
				var upper = await LoadImageAsync($"maps/{projection.Name}.png");
				var lower = projection.LowerBelow is not null ? await LoadImageAsync($"maps/{projection.Name}_lower.png") : null;
				art = upper is null ? null : new MapArt(projection, upper, lower);
			}
		}
		catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
		{
			System.Diagnostics.Debug.WriteLine($"No radar for {name}: {ex.Message}");
		}

		_maps[name] = art;
		return art;
	}

	/// <summary>
	/// How much of each cell of a <see cref="HeatGrid.DefaultCells"/>-wide grid over the radar is map (opaque), 0 to 1,
	/// row by row; null when there is no radar. The radars are transparent off the map.
	/// </summary>
	public async Task<float[]?> MaskAsync(MapArt art, bool lower)
	{
		var name = lower ? $"{art.Projection.Name}_lower" : art.Projection.Name;
		if (_masks.TryGetValue(name, out var cached))
			return cached;

		float[]? mask = null;
		try
		{
			mask = await LoadMaskAsync($"maps/{name}.png", HeatGrid.DefaultCells);
		}
		catch (Exception ex) when (ex is IOException or ArgumentException or System.Runtime.InteropServices.COMException)
		{
			System.Diagnostics.Debug.WriteLine($"No mask for {name}: {ex.Message}");
		}

		_masks[name] = mask;
		return mask;
	}

	/// <summary>The agent frames of a team ("ct" or "t"), or null when none are bundled.</summary>
	public async Task<AgentSprites?> AgentAsync(string team)
	{
		if (_agents.TryGetValue(team, out var cached))
			return cached;

		AgentSprites? sprites = null;
		try
		{
			using var meta = System.Text.Json.JsonDocument.Parse(await ReadTextAsync("agents/agents.json"));
			var root = meta.RootElement;
			var step = root.GetProperty("step").GetInt32();
			var frames = new Dictionary<(bool, int), IImage>();
			foreach (var crouch in new[] { false, true })
			{
				for (var yaw = 0; yaw < 360; yaw += step)
				{
					if (await LoadImageAsync($"agents/{team}_{(crouch ? "crouch" : "stand")}_{yaw:000}.png") is { } image)
						frames[(crouch, yaw)] = image;
				}
			}

			if (frames.Count > 0)
			{
				sprites = new AgentSprites(
					step,
					root.GetProperty("bottom").GetSingle(),
					root.GetProperty("top").GetSingle(),
					root.GetProperty("halfWidth").GetSingle(),
					frames);
			}
		}
		catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or KeyNotFoundException)
		{
			System.Diagnostics.Debug.WriteLine($"No agent sprites for {team}: {ex.Message}");
		}

		_agents[team] = sprites;
		return sprites;
	}

	private static async Task<string> ReadTextAsync(string path)
	{
		await using var stream = await FileSystem.OpenAppPackageFileAsync(path);
		using var reader = new StreamReader(stream);
		return await reader.ReadToEndAsync();
	}

	private static async Task<float[]?> LoadMaskAsync(string path, int cells)
	{
#if WINDOWS
		await using var stream = await FileSystem.OpenAppPackageFileAsync(path);
		var buffer = new MemoryStream();
		await stream.CopyToAsync(buffer);
		buffer.Position = 0;
		var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(buffer.AsRandomAccessStream());
		var pixels = await decoder.GetPixelDataAsync(
			Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
			Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
			new Windows.Graphics.Imaging.BitmapTransform(),
			Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
			Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
		var data = pixels.DetachPixelData();
		var width = (int)decoder.PixelWidth;
		var height = (int)decoder.PixelHeight;
		return await Task.Run(() =>
		{
			// Mostly opaque counts as map: the lower radars draw the upper level faintly.
			const byte opaque = 128;
			var mask = new float[cells * cells];
			var counts = new int[cells * cells];
			for (var y = 0; y < height; y++)
			{
				var cy = y * cells / height;
				for (var x = 0; x < width; x++)
				{
					var cell = cy * cells + x * cells / width;
					counts[cell]++;
					if (data[(y * width + x) * 4 + 3] >= opaque)
						mask[cell]++;
				}
			}

			for (var i = 0; i < mask.Length; i++)
				mask[i] = counts[i] == 0 ? 0 : mask[i] / counts[i];
			return mask;
		});
#else
		await Task.CompletedTask;
		return null;
#endif
	}

	private static async Task<IImage?> LoadImageAsync(string path)
	{
		try
		{
			await using var stream = await FileSystem.OpenAppPackageFileAsync(path);
			// PlatformImage reads the whole stream; copy it so the package stream can close.
			var buffer = new MemoryStream();
			await stream.CopyToAsync(buffer);
			buffer.Position = 0;
			return PlatformImage.FromStream(buffer);
		}
		catch (FileNotFoundException)
		{
			return null;
		}
	}
}
