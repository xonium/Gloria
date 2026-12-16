using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Gloria.Data;
using Microsoft.Extensions.Logging;

namespace Gloria.Services;

/// <summary>Where HLAE and FFmpeg are, once <see cref="RecordingTools.EnsureAsync"/> has them.</summary>
public sealed record RecordingToolPaths(string HlaeFolder, string Ffmpeg)
{
	public string HlaeExe => Path.Combine(HlaeFolder, "HLAE.exe");
}

/// <summary>
/// Downloads the two tools a clip needs, from their GitHub releases, into the data folder (outside the Velopack install
/// folder, which updates replace): HLAE (advancedfx, MIT), which starts CS2 with its recording hook, and FFmpeg, which
/// HLAE pipes the frames into. Neither is bundled: CS2 updates break old HLAE builds, so it is kept current, checked
/// at most once a day. An FFmpeg on PATH that has x264 is used as it is.
/// </summary>
public sealed partial class RecordingTools(AppSettings settings, ILogger<RecordingTools> logger)
{
	private const string HlaeCheckedKey = "hlae-checked";
	private const string HlaeRepo = "advancedfx/advancedfx";
	private const string FfmpegRepo = "BtbN/FFmpeg-Builds";

	private static readonly HttpClient Http = CreateClient();

	private static string Root => Path.Combine(DatabaseLocation.DataDirectory, "tools");

	private static string HlaeRoot => Path.Combine(Root, "hlae");

	private static string FfmpegRoot => Path.Combine(Root, "ffmpeg");

	/// <summary>
	/// The tools, downloading what is missing (after asking) and a newer HLAE when one is out, unless
	/// <paramref name="mayUpdate"/> is false because CS2 is running on the current one.
	/// </summary>
	/// <returns>The paths, or null with why not.</returns>
	public async Task<(RecordingToolPaths? Paths, string Failure)> EnsureAsync(
		bool mayUpdate, IProgress<string> progress, Func<string, string, string, Task<bool>> confirm, CancellationToken ct)
	{
		var hlae = CurrentHlae();
		var ffmpeg = await FindFfmpegAsync(ct);
		if (hlae is null || ffmpeg is null)
		{
			var missing = (hlae, ffmpeg) switch
			{
				(null, null) => "HLAE (about 10 MB) and FFmpeg (about 90 MB)",
				(null, _) => "HLAE (about 10 MB)",
				_ => "FFmpeg (about 90 MB)",
			};
			if (!await confirm(
				"Download the recording tools?",
				$"Recording a clip needs {missing}, downloaded once from GitHub. HLAE starts CS2 in insecure mode, without VAC, "
				+ "so it can record each frame; play matchmaking again after restarting CS2 from Steam.",
				"Download"))
				return (null, "Recording needs HLAE and FFmpeg; nothing was downloaded.");
		}

		try
		{
			if (ffmpeg is null)
			{
				progress.Report("Downloading FFmpeg…");
				ffmpeg = await DownloadFfmpegAsync(progress, ct);
			}

			if (hlae is null || (mayUpdate && DueForCheck()))
			{
				if (hlae is null)
					progress.Report("Downloading HLAE…");
				hlae = await UpdateHlaeAsync(hlae, progress, ct) ?? hlae;
			}
		}
		catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
		{
			logger.LogWarning(ex, "Downloading the recording tools failed");
			if (hlae is null || ffmpeg is null)
				return (null, $"Couldn't download the recording tools: {ex.Message}");
		}

		if (hlae is null || ffmpeg is null)
			return (null, "Couldn't find the recording tools after downloading them.");

		WriteFfmpegIni(hlae, ffmpeg);
		return (new RecordingToolPaths(hlae, ffmpeg), "");
	}

	/// <summary>The HLAE folder named in <c>hlae\current</c>, if it is complete.</summary>
	private static string? CurrentHlae()
	{
		var current = Path.Combine(HlaeRoot, "current");
		if (!File.Exists(current))
			return null;

		var folder = Path.Combine(HlaeRoot, File.ReadAllText(current).Trim());
		return File.Exists(Path.Combine(folder, "HLAE.exe")) && File.Exists(Path.Combine(folder, "x64", "AfxHookSource2.dll")) ? folder : null;
	}

	private bool DueForCheck() =>
		!DateTimeOffset.TryParse(settings.Get(HlaeCheckedKey), out var checkedAt) || DateTimeOffset.UtcNow - checkedAt > TimeSpan.FromDays(1);

	/// <summary>
	/// Downloads the latest HLAE release unless it is <paramref name="installed"/>. Each version gets its own folder, so
	/// a running CS2 that holds the old hook doesn't block the update.
	/// </summary>
	private async Task<string?> UpdateHlaeAsync(string? installed, IProgress<string> progress, CancellationToken ct)
	{
		var release = await LatestReleaseAsync(HlaeRepo, "latest", ct);
		settings.Set(HlaeCheckedKey, DateTimeOffset.UtcNow.ToString("O"));
		var asset = release?.Assets.FirstOrDefault(a => HlaeZip().IsMatch(a.Name));
		if (release is null || asset is null)
			return null;

		var version = FolderName(release.TagName);
		if (installed is not null && string.Equals(Path.GetFileName(installed), version, StringComparison.OrdinalIgnoreCase))
			return installed;

		if (installed is not null)
			progress.Report($"Updating HLAE to {release.TagName}…");
		var folder = Path.Combine(HlaeRoot, version);
		await DownloadAndExtractAsync(asset, folder, progress, ct);
		await File.WriteAllTextAsync(Path.Combine(HlaeRoot, "current"), version, ct);
		RemoveOldFolders(HlaeRoot, keep: version);
		return folder;
	}

	/// <summary>FFmpeg in the tools folder, else one on PATH that can encode x264.</summary>
	private static async Task<string?> FindFfmpegAsync(CancellationToken ct)
	{
		if (Directory.Exists(FfmpegRoot)
			&& Directory.EnumerateFiles(FfmpegRoot, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault() is { } ours)
			return ours;

		var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "")
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select(p => Path.Combine(p, "ffmpeg.exe"))
			.FirstOrDefault(File.Exists);
		if (onPath is null)
			return null;

		try
		{
			var (exit, output) = await RunAsync(onPath, ["-hide_banner", "-encoders"], ct);
			return exit == 0 && output.Contains("libx264", StringComparison.Ordinal) ? onPath : null;
		}
		catch (System.ComponentModel.Win32Exception)
		{
			return null;
		}
	}

	/// <summary>The newest numbered FFmpeg release build with x264 (GPL), as shared libraries to keep it small.</summary>
	private async Task<string?> DownloadFfmpegAsync(IProgress<string> progress, CancellationToken ct)
	{
		var release = await LatestReleaseAsync(FfmpegRepo, "tags/latest", ct);
		var asset = release?.Assets
			.Select(a => (Asset: a, Match: FfmpegZip().Match(a.Name)))
			.Where(x => x.Match.Success)
			.OrderByDescending(x => Version.TryParse(x.Match.Groups[1].Value, out var v) ? v : new Version())
			.Select(x => x.Asset)
			.FirstOrDefault();
		if (asset is null)
			return null;

		var folder = Path.Combine(FfmpegRoot, FolderName(Path.GetFileNameWithoutExtension(asset.Name)));
		await DownloadAndExtractAsync(asset, folder, progress, ct);
		return Directory.EnumerateFiles(folder, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
	}

	/// <summary>Downloads into a temp file, extracts into a fresh folder beside the target, then moves it into place.</summary>
	private static async Task DownloadAndExtractAsync(GitHubAsset asset, string folder, IProgress<string> progress, CancellationToken ct)
	{
		Directory.CreateDirectory(Root);
		var zip = Path.Combine(Root, $"download-{Guid.NewGuid():N}.zip");
		var staging = folder + $".partial-{Guid.NewGuid():N}";
		try
		{
			using (var response = await Http.GetAsync(asset.BrowserDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
			{
				response.EnsureSuccessStatusCode();
				var total = response.Content.Headers.ContentLength ?? asset.Size;
				await using var source = await response.Content.ReadAsStreamAsync(ct);
				await using var target = File.Create(zip);
				var buffer = new byte[1 << 16];
				long read = 0;
				var reported = -1;
				int n;
				while ((n = await source.ReadAsync(buffer, ct)) > 0)
				{
					await target.WriteAsync(buffer.AsMemory(0, n), ct);
					read += n;
					var percent = total > 0 ? (int)(read * 100 / total) : 0;
					if (percent / 5 != reported / 5)
					{
						reported = percent;
						progress.Report($"Downloading {asset.Name}… {percent}%");
					}
				}
			}

			progress.Report($"Unpacking {asset.Name}…");
			ZipFile.ExtractToDirectory(zip, staging);
			if (Directory.Exists(folder))
				Directory.Delete(folder, recursive: true);
			Directory.Move(staging, folder);
		}
		finally
		{
			TryDelete(() => File.Delete(zip));
			if (Directory.Exists(staging))
				TryDelete(() => Directory.Delete(staging, recursive: true));
		}
	}

	/// <summary>HLAE finds FFmpeg through <c>ffmpeg\ffmpeg.ini</c> beside it.</summary>
	private static void WriteFfmpegIni(string hlaeFolder, string ffmpeg)
	{
		var folder = Path.Combine(hlaeFolder, "ffmpeg");
		Directory.CreateDirectory(folder);
		var ini = Path.Combine(folder, "ffmpeg.ini");
		var content = $"[Ffmpeg]\nPath={ffmpeg}\n";
		if (!File.Exists(ini) || File.ReadAllText(ini) != content)
			File.WriteAllText(ini, content);
	}

	private static void RemoveOldFolders(string root, string keep)
	{
		foreach (var old in Directory.EnumerateDirectories(root).Where(d => !string.Equals(Path.GetFileName(d), keep, StringComparison.OrdinalIgnoreCase)))
			TryDelete(() => Directory.Delete(old, recursive: true)); // a running CS2 may still hold the old hook
	}

	private static async Task<GitHubRelease?> LatestReleaseAsync(string repo, string which, CancellationToken ct) =>
		await Http.GetFromJsonAsync<GitHubRelease>($"https://api.github.com/repos/{repo}/releases/{which}", ct);

	/// <summary>Runs a tool without a window; returns its exit code and what it printed.</summary>
	public static async Task<(int Exit, string Output)> RunAsync(string exe, IEnumerable<string> arguments, CancellationToken ct)
	{
		var start = new ProcessStartInfo(exe)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach (var argument in arguments)
			start.ArgumentList.Add(argument);

		using var process = Process.Start(start) ?? throw new IOException($"Couldn't start {exe}.");
		var stdout = process.StandardOutput.ReadToEndAsync(ct);
		var stderr = process.StandardError.ReadToEndAsync(ct);
		try
		{
			await process.WaitForExitAsync(ct);
		}
		catch (OperationCanceledException)
		{
			TryDelete(() => process.Kill(entireProcessTree: true));
			throw;
		}

		return (process.ExitCode, await stdout + await stderr);
	}

	/// <summary>
	/// Runs a tool without a window, handing each line it writes to stdout to <paramref name="onLine"/> as it comes
	/// (FFmpeg's <c>-progress pipe:1</c>); returns the exit code and what it wrote to stderr.
	/// </summary>
	public static async Task<(int Exit, string Output)> RunAsync(string exe, IEnumerable<string> arguments, Action<string> onLine, CancellationToken ct)
	{
		var start = new ProcessStartInfo(exe)
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		foreach (var argument in arguments)
			start.ArgumentList.Add(argument);

		using var process = Process.Start(start) ?? throw new IOException($"Couldn't start {exe}.");
		var stderr = process.StandardError.ReadToEndAsync(ct);
		var stdout = Task.Run(async () =>
		{
			while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
				onLine(line);
		}, ct);
		try
		{
			await process.WaitForExitAsync(ct);
			await stdout;
		}
		catch (OperationCanceledException)
		{
			TryDelete(() => process.Kill(entireProcessTree: true));
			throw;
		}

		return (process.ExitCode, await stderr);
	}

	private static string FolderName(string text) => new(text.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());

	private static void TryDelete(Action delete)
	{
		try
		{
			delete();
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
		{
		}
	}

	private static HttpClient CreateClient()
	{
		var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
		client.DefaultRequestHeaders.UserAgent.ParseAdd("Gloria");
		return client;
	}

	[GeneratedRegex(@"^hlae_[\d_]+\.zip$", RegexOptions.IgnoreCase)]
	private static partial Regex HlaeZip();

	[GeneratedRegex(@"^ffmpeg-n([\d.]+)-latest-win64-gpl-shared-[\d.]+\.zip$", RegexOptions.IgnoreCase)]
	private static partial Regex FfmpegZip();

	private sealed record GitHubRelease(
		[property: JsonPropertyName("tag_name")] string TagName,
		[property: JsonPropertyName("assets")] IReadOnlyList<GitHubAsset> Assets);

	private sealed record GitHubAsset(
		[property: JsonPropertyName("name")] string Name,
		[property: JsonPropertyName("size")] long Size,
		[property: JsonPropertyName("browser_download_url")] string BrowserDownloadUrl);
}
