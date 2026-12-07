using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Gloria.Core.Game;
using Gloria.Data;
using Microsoft.Extensions.Logging;

namespace Gloria.Services;

/// <summary>What to watch: a demo file, the tick to start at, and the player to follow.</summary>
public sealed record DemoWatchRequest(string DemoFile, int Tick, string? PlayerName);

/// <summary>What to record: a demo file, the demo ticks the clip starts and ends at, the player to follow (by name, and by SteamID for the kill feed), and a file name.</summary>
public sealed record ClipRequest(string DemoFile, int StartTick, int EndTick, int TickRate, string? PlayerName, ulong? PlayerSteamId, string FileName)
{
	/// <summary>What is on screen besides the game; chosen in the clip options before recording.</summary>
	public ClipLook Look { get; init; } = ClipLook.Minimal;
}

/// <summary>What a recording did, for the status line, and the clip it saved.</summary>
public sealed record ClipResult(string Status, string? File);

/// <summary>
/// Plays a demo in CS2 from a tick, following a player, or sets up a moment of a round on a practice server, through
/// the game's VConsole socket (see <see cref="VConsole"/>). Starts CS2 through Steam when it isn't running; launch
/// arguments aren't needed, so nothing in the game's files changes. One of these runs at a time: a new one cancels
/// the one before. Recording a clip is the exception to "through Steam": it needs CS2 started by HLAE (see
/// <see cref="ClipCommands"/>).
/// </summary>
public sealed class Cs2Launcher(RecordingTools tools, ILogger<Cs2Launcher> logger)
{
	private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(3);
	private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(90);
	private static readonly TimeSpan SeekTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan RestartTimeout = TimeSpan.FromSeconds(8);

	// After a map loads or a round restarts, the player's pawn takes a moment to appear.
	private static readonly TimeSpan SpawnDelay = TimeSpan.FromSeconds(3);

	// A grenade takes over a second to come out, and a press shorter than this doesn't throw it.
	private static readonly TimeSpan SmokeDrawDelay = TimeSpan.FromSeconds(1.5);
	private static readonly TimeSpan SmokeThrowDelay = TimeSpan.FromSeconds(0.7);

	// CS2 skips to the first playable tick about 3 s after a demo loads; a jump sent before that would be undone.
	private static readonly TimeSpan AutoSkipTimeout = TimeSpan.FromSeconds(6);

	private static readonly TimeSpan HlaeStartTimeout = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(15);
	private static readonly TimeSpan VideoTimeout = TimeSpan.FromSeconds(60);

	private CancellationTokenSource? _current;

	/// <summary>Whether CS2 is installed in a Steam library.</summary>
	public bool IsInstalled { get; } = SteamLibraries.HasCs2();

	/// <summary>Plays the demo; returns what happened, for the status line.</summary>
	/// <param name="confirmLeaveGame">Asked when CS2 is in a game that loading the demo would leave.</param>
	public async Task<string> WatchAsync(DemoWatchRequest request, IProgress<string> progress, Func<Task<bool>> confirmLeaveGame)
	{
		var cts = new CancellationTokenSource();
		Interlocked.Exchange(ref _current, cts)?.Cancel();
		var ct = cts.Token;

		try
		{
			if (!File.Exists(request.DemoFile))
				return $"The demo file is no longer at {request.DemoFile}.";

			var (opened, launched, failure) = await OpenAsync(progress, ct);
			if (opened is null)
				return failure;

			await using var console = opened;
			var state = DemoWatch.StateOf(await console.QueryAsync("status", ct));
			var alreadyPlaying = state == Cs2State.Demo && await IsPlayingAsync(console, request.DemoFile, ct);

			// Right after a cold start, status can look like a game while the menu's map loads; a CS2 that Gloria just
			// started can't be in one.
			if (state == Cs2State.InGame && !launched && !await MainThread.InvokeOnMainThreadAsync(confirmLeaveGame))
				return "Left CS2 as it was.";

			// A recording hides the playback bar, which only comes back for a demo loaded after it is turned on.
			if (await DemoUiModeAsync(console, ct) == 0)
			{
				await console.SendAsync(ClipCommands.ShowDemoUi, ct);
				alreadyPlaying = false;
			}

			if (!alreadyPlaying && !await LoadDemoAsync(console, request.DemoFile, progress, ct))
				return "CS2 didn't start the demo. Check its console for errors.";

			progress.Report("Jumping to the moment…");
			console.Drain();
			foreach (var command in DemoWatch.Seek(request.Tick))
				await console.SendAsync(command, ct);
			var reached = await console.WaitForAsync(l => DemoWatch.SkipFinishedTick(l) is not null, SeekTimeout, ct);

			foreach (var command in DemoWatch.Follow(request.PlayerName))
				await console.SendAsync(command, ct);

			BringToFront();
			return reached is null
				? "The demo is playing in CS2, but the jump wasn't confirmed."
				: $"Paused in CS2 at tick {request.Tick}" + (request.PlayerName is { } name ? $", following {name}." : ".") + " Press play there.";
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			return "";
		}
		catch (Exception ex) when (ex is SocketException or IOException or System.ComponentModel.Win32Exception)
		{
			return $"Couldn't control CS2: {ex.Message}";
		}
		finally
		{
			Interlocked.CompareExchange(ref _current, null, cts);
			cts.Dispose();
		}
	}

	/// <summary>
	/// Sets up the scenario on a local practice server: loads the map unless CS2 is already on it, then puts the
	/// player and the opponents in place. Returns what happened, for the status line.
	/// </summary>
	/// <param name="bots">What the opponents do once everyone is in place, from the scenario options.</param>
	/// <param name="confirmLeaveGame">Asked when CS2 is in a game that loading the map would leave.</param>
	public async Task<string> PlayScenarioAsync(Scenario scenario, ScenarioBots bots, IProgress<string> progress, Func<Task<bool>> confirmLeaveGame)
	{
		var cts = new CancellationTokenSource();
		Interlocked.Exchange(ref _current, cts)?.Cancel();
		var ct = cts.Token;

		try
		{
			if (!scenario.IsStockMap)
				return $"{scenario.Map} is a workshop map, which a scenario can't load yet.";

			var (opened, launched, failure) = await OpenAsync(progress, ct);
			if (opened is null)
				return failure;

			await using var console = opened;
			var status = await console.QueryAsync("status", ct);
			if (!ScenarioCommands.IsOn(status, scenario.Map))
			{
				if (DemoWatch.StateOf(status) == Cs2State.InGame && !launched && !await MainThread.InvokeOnMainThreadAsync(confirmLeaveGame))
					return "Left CS2 as it was.";

				progress.Report($"Loading {scenario.Map} in CS2…");
				console.Drain();
				foreach (var command in ScenarioCommands.LoadMap(scenario.Map))
					await console.SendAsync(command, ct);
				if (await console.WaitForAsync(l => ScenarioCommands.IsMapLoaded(l, scenario.Map), LoadTimeout, ct) is null)
					return $"CS2 didn't load {scenario.Map}. Check its console for errors.";

				await Task.Delay(SpawnDelay, ct);
			}

			progress.Report("Setting up the round…");
			console.Drain();
			foreach (var command in ScenarioCommands.Rules(scenario.Player.Team))
				await console.SendAsync(command, ct);
			await console.WaitForAsync(ScenarioCommands.IsRestarted, RestartTimeout, ct);
			await Task.Delay(SpawnDelay, ct);

			progress.Report("Placing the players…");
			await console.SendAsync(ScenarioCommands.KickBots, ct);
			var pawns = await PawnsAsync(console, ct);
			if (pawns.Count != 1)
				return "Couldn't find your player in CS2. Pick a team there, then try again.";

			var mine = pawns.Single();
			foreach (var command in ScenarioCommands.BeforeBots(bots, bots.Behavior == BotBehavior.HoldAndShoot ? WriteBotFiles(bots.Difficulty) : null))
				await console.SendAsync(command, ct);

			var placed = 0;
			foreach (var bot in scenario.Opponents)
			{
				foreach (var command in ScenarioCommands.AddBot(bot))
					await console.SendAsync(command, ct);

				// The bot's pawn is the one that wasn't there before; it takes a moment to spawn.
				for (var attempt = 0; attempt < 6; attempt++)
				{
					var now = await PawnsAsync(console, ct);
					var added = now.Except(pawns).ToList();
					pawns = now;
					if (added.Count == 0)
					{
						await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
						continue;
					}

					foreach (var command in ScenarioCommands.PlaceBot(added[0], bot))
						await console.SendAsync(command, ct);
					placed++;
					break;
				}
			}

			if (scenario.Opponents.Count > 0)
			{
				foreach (var command in ScenarioCommands.ResetDefaults(scenario.Opponents[0].Team).Concat(ScenarioCommands.AfterBots()))
					await console.SendAsync(command, ct);
			}

			// Last, so the smokes have most of their time left: the player drops each one where it went off.
			if (scenario.Smokes.Count > 0)
				progress.Report("Throwing the smokes…");
			foreach (var smoke in scenario.Smokes)
			{
				foreach (var command in ScenarioCommands.HoldSmokeAt(smoke))
					await console.SendAsync(command, ct);
				await Task.Delay(SmokeDrawDelay, ct);
				await console.SendAsync(ScenarioCommands.ThrowPress, ct);
				await Task.Delay(SmokeThrowDelay, ct);
				await console.SendAsync(ScenarioCommands.ThrowRelease, ct);
				await Task.Delay(SmokeThrowDelay, ct);
			}

			foreach (var command in ScenarioCommands.PlacePlayer(mine, scenario.Player))
				await console.SendAsync(command, ct);

			// A spot inside the floor turns noclip on. Flipping it says which way it was; flip it back if it was off.
			var noclip = await console.QueryAsync(ScenarioCommands.ToggleNoclip, TimeSpan.FromSeconds(1), ScenarioCommands.IsNoclipAnswer, ct);
			if (noclip.Any(ScenarioCommands.IsNoclipOn))
				await console.SendAsync(ScenarioCommands.ToggleNoclip, ct);

			// Last, so no bot reacts while the others are placed or the smokes are thrown.
			if (scenario.Opponents.Count > 0)
			{
				foreach (var command in ScenarioCommands.Release(bots, scenario.Opponents[0].Team))
					await console.SendAsync(command, ct);
			}

			BringToFront();
			var opponents = placed == 1 ? "1 opponent" : $"{placed} opponents";
			var smokes = scenario.Smokes.Count switch { 0 => "", 1 => " and 1 smoke", var n => $" and {n} smokes" };
			var what = bots.Behavior switch
			{
				BotBehavior.HoldAndShoot => "The opponents hold their spots and shoot back, after about 1.5 s",
				BotBehavior.PlayFreely => "The opponents fight back, after about 1.5 s, and move freely",
				_ => "The opponents stand still",
			};
			return placed < scenario.Opponents.Count
				? $"In CS2 on {scenario.Map}, but only {opponents} of {scenario.Opponents.Count} could be placed."
				: $"In CS2 on {scenario.Map} with {opponents}{smokes} in place. {what}; press again to reset.";
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			return "";
		}
		catch (Exception ex) when (ex is SocketException or IOException or System.ComponentModel.Win32Exception)
		{
			return $"Couldn't control CS2: {ex.Message}";
		}
		finally
		{
			Interlocked.CompareExchange(ref _current, null, cts);
			cts.Dispose();
		}
	}

	/// <summary>
	/// Records a clip of the demo through HLAE: starts CS2 with it (closing a CS2 that runs without it, after asking),
	/// loads the demo without the playback bar, follows the player and records from the start tick to the end tick at a
	/// fixed frame rate, then puts the sound beside the video in <c>Videos\Gloria</c>.
	/// </summary>
	/// <param name="confirm">Asks the user: title, message, accept button.</param>
	public async Task<ClipResult> RecordClipAsync(ClipRequest request, IProgress<string> progress, Func<string, string, string, Task<bool>> confirm)
	{
		var cts = new CancellationTokenSource();
		Interlocked.Exchange(ref _current, cts)?.Cancel();
		var ct = cts.Token;
		VConsoleClient? console = null;
		string? folder = null;
		var recording = false;
		var looked = false;
		int? xray = null;
		Task<bool> Ask(string title, string message, string accept) => MainThread.InvokeOnMainThreadAsync(() => confirm(title, message, accept));
		static ClipResult Fail(string status) => new(status, null);

		try
		{
			if (!File.Exists(request.DemoFile))
				return Fail($"The demo file is no longer at {request.DemoFile}.");
			if (SteamLibraries.Cs2Executable() is not { } cs2Exe)
				return Fail("CS2 isn't installed in a Steam library.");

			var hlaeRunning = false;
			if (IsRunning())
			{
				console = await ConnectAsync(ct);
				if (console is null)
					return Fail("Couldn't reach CS2's console. Is it starting?");
				var probe = await console.QueryAsync(ClipCommands.ProbeHlae, TimeSpan.FromSeconds(1), ClipCommands.IsHlaeAnswer, ct);
				hlaeRunning = probe.Any(ClipCommands.IsHlaeAnswer);
			}

			var (paths, failure) = await tools.EnsureAsync(!hlaeRunning, progress, Ask, ct);
			if (paths is null)
				return Fail(failure);

			if (console is not null && !hlaeRunning)
			{
				if (!await Ask("Restart CS2 to record?",
					"Recording starts CS2 through HLAE in insecure mode, without VAC, so the CS2 that is running now has to close. Close it?",
					"Close and record"))
					return Fail("Left CS2 as it was.");

				progress.Report("Closing CS2…");
				await QuitAsync(console, ct);
				console = null;
			}

			if (console is null)
			{
				progress.Report("Starting CS2 with HLAE…");
				if (await StartWithHlaeAsync(paths, cs2Exe, ct) is { } startFailure)
					return Fail(startFailure);

				console = await ConnectAsync(ct);
				if (console is null)
					return Fail("Couldn't reach CS2's console. Is it starting?");

				progress.Report("Waiting for CS2's menu…");
				if (!await WaitUntilReadyAsync(console, launched: true, ct))
					return Fail("CS2 didn't reach its menu in time.");
			}

			// The playback bar stays hidden only in a demo loaded after demo_ui_mode 0.
			var loaded = DemoWatch.StateOf(await console.QueryAsync("status", ct)) == Cs2State.Demo
				&& await IsPlayingAsync(console, request.DemoFile, ct)
				&& await DemoUiModeAsync(console, ct) == 0;
			if (!loaded)
			{
				foreach (var command in ClipCommands.BeforeLoad)
					await console.SendAsync(command, ct);
				if (!await LoadDemoAsync(console, request.DemoFile, progress, ct))
					return Fail("CS2 didn't start the demo. Check its console for errors.");
			}

			folder = Path.Combine(Path.GetTempPath(), "Gloria", $"clip-{Guid.NewGuid():N}");
			Directory.CreateDirectory(folder);
			foreach (var command in ClipCommands.Setup(folder))
				await console.SendAsync(command, ct);

			// The look chosen for the clip (see ClipCommands.Look); the x-ray setting is the user's, so it goes back.
			xray = ClipCommands.IntConvar(
				await console.QueryAsync(ClipCommands.XrayConvar, TimeSpan.FromSeconds(1), l => ClipCommands.IntConvar([l], ClipCommands.XrayConvar) is not null, ct),
				ClipCommands.XrayConvar);
			looked = true;
			foreach (var command in ClipCommands.Look(request.Look, request.PlayerSteamId))
				await console.SendAsync(command, ct);

			// Wait paused a second ahead, so following the player settles before the first frame (CS2 can ignore
			// spec_player sent with the jump).
			progress.Report("Jumping to the moment…");
			console.Drain();
			foreach (var command in DemoWatch.Seek(ClipCommands.SetupTick(request.StartTick, request.TickRate)))
				await console.SendAsync(command, ct);
			if (await console.WaitForAsync(l => DemoWatch.SkipFinishedTick(l) is not null, SeekTimeout, ct) is null)
				return Fail("CS2 didn't jump to the moment. Try again.");

			foreach (var command in DemoWatch.Follow(request.PlayerName))
				await console.SendAsync(command, ct);
			foreach (var command in ClipCommands.Schedule(request.StartTick, request.EndTick))
				await console.SendAsync(command, ct);

			var seconds = (request.EndTick - request.StartTick) / (double)Math.Max(request.TickRate, 1);
			progress.Report($"Recording {seconds:0.#} s in CS2…");
			console.Drain();
			recording = true;
			await console.SendAsync(ClipCommands.Resume, ct);
			var finished = await console.WaitForAsync(l => ClipCommands.FinishedFrames(l) is not null, TimeSpan.FromSeconds(60 + seconds * 10), ct);
			if (finished is null)
				return Fail("CS2 didn't finish the recording in time. Check its console for errors.");
			recording = false;

			progress.Report("Saving the clip…");
			if (await FinishedVideoAsync(folder, ct) is not { } video)
				return Fail("HLAE recorded no video. Check CS2's console for errors.");

			var audio = Path.Combine(Path.GetDirectoryName(video)!, "audio.wav");
			var output = FreePath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Gloria"), request.FileName);
			var (exit, log) = await RecordingTools.RunAsync(paths.Ffmpeg, ClipCommands.MuxArguments(video, File.Exists(audio) ? audio : null, output), ct);
			if (exit != 0 || !File.Exists(output))
			{
				logger.LogWarning("FFmpeg exited with {Exit} saving {Output}: {Log}", exit, output, log);
				return Fail($"FFmpeg couldn't save the clip: {log.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim()}");
			}

			return new ClipResult($"Saved {Path.GetFileName(output)} in Videos\\Gloria. CS2 stays in insecure mode until you restart it from Steam.", output);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			return Fail("");
		}
		catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
		{
			logger.LogWarning(ex, "Recording a clip failed");
			return Fail($"Couldn't record the clip: {ex.Message}");
		}
		finally
		{
			if (console is not null)
			{
				try
				{
					// A clip that didn't finish mustn't go on recording whatever plays next.
					if (recording)
					{
						foreach (var command in ClipCommands.Abort)
							await console.SendAsync(command, CancellationToken.None);
					}

					if (looked)
					{
						foreach (var command in ClipCommands.AfterClip(xray))
							await console.SendAsync(command, CancellationToken.None);
					}
				}
				catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
				{
				}
			}

			if (console is not null)
				await console.DisposeAsync();
			if (folder is not null)
				await DeleteLaterAsync(folder);
			Interlocked.CompareExchange(ref _current, null, cts);
			cts.Dispose();
		}
	}

	/// <summary>Starts HLAE, which starts CS2 with its hook; null once CS2 runs, else why not.</summary>
	private static async Task<string?> StartWithHlaeAsync(RecordingToolPaths paths, string cs2Exe, CancellationToken ct)
	{
		// With -steam, a CS2 started while Steam is closed restarts itself through Steam, without the hook.
		if (Process.GetProcessesByName("steam") is { Length: 0 })
			return "Start Steam first, then record again.";

		using var hlae = Process.Start(new ProcessStartInfo(paths.HlaeExe, ClipCommands.HlaeArguments(paths.HlaeFolder, cs2Exe))
		{
			UseShellExecute = false,
			WorkingDirectory = paths.HlaeFolder,
		});
		if (hlae is null)
			return "Couldn't start HLAE.";

		const string blocked = "HLAE couldn't start CS2. Another game's anti-cheat (Akros, for one) can stop CS2 from starting outside Steam: close it and try again.";
		var deadline = DateTime.UtcNow + HlaeStartTimeout;
		while (DateTime.UtcNow < deadline)
		{
			if (IsRunning())
				return null;

			hlae.Refresh();
			// HLAE reports a failed start in a window titled "HLAE Error" and waits there.
			if (!hlae.HasExited && hlae.MainWindowTitle.Contains("Error", StringComparison.OrdinalIgnoreCase))
			{
				hlae.Kill();
				return blocked;
			}

			if (hlae.HasExited && hlae.ExitCode != 0)
				return blocked;

			await Task.Delay(TimeSpan.FromSeconds(1), ct);
		}

		return "HLAE didn't start CS2 in time.";
	}

	/// <summary>Quits CS2 through its console, and ends the process if it doesn't go.</summary>
	private static async Task QuitAsync(VConsoleClient console, CancellationToken ct)
	{
		try
		{
			await console.SendAsync("quit", ct);
		}
		catch (Exception ex) when (ex is SocketException or IOException)
		{
		}

		await console.DisposeAsync();
		var deadline = DateTime.UtcNow + QuitTimeout;
		while (IsRunning() && DateTime.UtcNow < deadline)
			await Task.Delay(TimeSpan.FromMilliseconds(500), ct);

		foreach (var p in Process.GetProcessesByName("cs2"))
		{
			using (p)
			{
				if (!p.HasExited)
					p.Kill();
			}
		}

		// The old process lets go of its files a moment after it ends.
		await Task.Delay(TimeSpan.FromSeconds(2), ct);
	}

	/// <summary>HLAE's <c>take*\video.mp4</c>, once FFmpeg has let go of it.</summary>
	private static async Task<string?> FinishedVideoAsync(string folder, CancellationToken ct)
	{
		var deadline = DateTime.UtcNow + VideoTimeout;
		while (DateTime.UtcNow < deadline)
		{
			var video = Directory.EnumerateFiles(folder, "video.mp4", SearchOption.AllDirectories)
				.OrderByDescending(File.GetLastWriteTimeUtc)
				.FirstOrDefault();
			if (video is not null)
			{
				try
				{
					using (File.Open(video, FileMode.Open, FileAccess.Read, FileShare.None))
					{
					}

					if (new FileInfo(video).Length > 0)
						return video;
				}
				catch (IOException)
				{
					// Still being written.
				}
			}

			await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
		}

		return null;
	}

	/// <summary><c>name.mp4</c> in the folder, or <c>name (2).mp4</c> and so on when it is taken.</summary>
	private static string FreePath(string folder, string name)
	{
		Directory.CreateDirectory(folder);
		var path = Path.Combine(folder, name + ".mp4");
		for (var n = 2; File.Exists(path); n++)
			path = Path.Combine(folder, $"{name} ({n}).mp4");
		return path;
	}

	/// <summary>Deletes the recording's temp folder; FFmpeg can hold it a little after an aborted recording.</summary>
	private static async Task DeleteLaterAsync(string folder)
	{
		for (var attempt = 0; attempt < 10 && Directory.Exists(folder); attempt++)
		{
			try
			{
				Directory.Delete(folder, recursive: true);
				return;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				await Task.Delay(TimeSpan.FromSeconds(1));
			}
		}
	}

	private static async Task<bool> IsPlayingAsync(VConsoleClient console, string demoFile, CancellationToken ct) =>
		(await console.QueryAsync("demo_info", ct)).Select(DemoWatch.PlayingDemo).OfType<string>()
			.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(demoFile), StringComparison.OrdinalIgnoreCase));

	private static async Task<int?> DemoUiModeAsync(VConsoleClient console, CancellationToken ct) =>
		ClipCommands.DemoUiMode(await console.QueryAsync(ClipCommands.DemoUiModeQuery, TimeSpan.FromSeconds(1),
			l => ClipCommands.DemoUiMode([l]) is not null, ct));

	/// <summary>Plays the demo and waits until CS2 has made its own first skip, after which a jump holds.</summary>
	private static async Task<bool> LoadDemoAsync(VConsoleClient console, string demoFile, IProgress<string> progress, CancellationToken ct)
	{
		progress.Report("Loading the demo in CS2…");
		console.Drain();
		await console.SendAsync(DemoWatch.PlayDemo(demoFile), ct);
		if (await console.WaitForAsync(l => DemoWatch.IsDemoStarted(l, demoFile), LoadTimeout, ct) is null)
			return false;

		await console.WaitForAsync(l => DemoWatch.SkipFinishedTick(l) is not null, AutoSkipTimeout, ct);
		return true;
	}

	private static async Task<IReadOnlySet<int>> PawnsAsync(VConsoleClient console, CancellationToken ct) =>
		ScenarioCommands.Pawns(await console.QueryAsync(ScenarioCommands.FindPawns, TimeSpan.FromSeconds(2), ScenarioCommands.IsFindEnd, ct));

	/// <summary>
	/// Writes the behavior tree that makes bots hold and shoot into the data folder, with the difficulty's config, and
	/// returns the tree's path. CS2 reads it from there by absolute path; nothing goes into the game's folder.
	/// </summary>
	private static string WriteBotFiles(BotDifficulty difficulty)
	{
		var folder = Path.Combine(DatabaseLocation.DataDirectory, "bots");
		Directory.CreateDirectory(folder);
		foreach (var (name, content) in BotBehaviorFiles.For(folder, difficulty))
			File.WriteAllText(Path.Combine(folder, name), content);
		return Path.Combine(folder, BotBehaviorFiles.TreeFile);
	}

	/// <summary>Starts CS2 if it isn't running, connects to its console and waits for the menu.</summary>
	/// <returns>The console, or null with what went wrong; and whether CS2 was started here.</returns>
	private static async Task<(VConsoleClient? Console, bool Launched, string Failure)> OpenAsync(IProgress<string> progress, CancellationToken ct)
	{
		var launched = false;
		if (!IsRunning())
		{
			progress.Report("Starting CS2…");
			Process.Start(new ProcessStartInfo("steam://rungameid/730") { UseShellExecute = true });
			launched = true;
		}

		var console = await ConnectAsync(ct);
		if (console is null)
			return (null, launched, "Couldn't reach CS2's console. Is it starting?");

		if (launched || !console.SawUiReady)
		{
			progress.Report("Waiting for CS2's menu…");
			if (!await WaitUntilReadyAsync(console, launched, ct))
			{
				await console.DisposeAsync();
				return (null, launched, "CS2 didn't reach its menu in time.");
			}
		}

		return (console, launched, "");
	}

	private static bool IsRunning()
	{
		var processes = Process.GetProcessesByName("cs2");
		foreach (var p in processes)
			p.Dispose();
		return processes.Length > 0;
	}

	/// <summary>Connects to the console, retrying while CS2 starts.</summary>
	private static async Task<VConsoleClient?> ConnectAsync(CancellationToken ct)
	{
		var deadline = DateTime.UtcNow + StartTimeout;
		while (DateTime.UtcNow < deadline)
		{
			if (await VConsoleClient.TryConnectAsync(ct) is { } client)
				return client;

			await Task.Delay(TimeSpan.FromSeconds(2), ct);
		}

		return null;
	}

	/// <summary>
	/// The menu is up once the game prints a UI state change, live or in the history it replays (which can come many
	/// seconds after connecting while the game starts). A CS2 that was already running may have dropped that line from
	/// its history, so for it an answer to <c>status</c> is enough.
	/// </summary>
	private static async Task<bool> WaitUntilReadyAsync(VConsoleClient console, bool launched, CancellationToken ct)
	{
		if (!launched && DemoWatch.StateOf(await console.QueryAsync("status", ct)) != Cs2State.Unknown)
			return true;

		if (!await Within(console.UiReady, StartTimeout, ct))
			return false;

		// The menu's background map connects over loopback a moment later; until then, status could look like a game.
		await Within(console.MenuMapConnected, TimeSpan.FromSeconds(10), ct);
		return true;
	}

	private static async Task<bool> Within(Task task, TimeSpan timeout, CancellationToken ct)
	{
		await Task.WhenAny(task, Task.Delay(timeout, ct));
		ct.ThrowIfCancellationRequested();
		return task.IsCompleted;
	}

	private static void BringToFront()
	{
#if WINDOWS
		foreach (var p in Process.GetProcessesByName("cs2"))
		{
			using (p)
			{
				if (p.MainWindowHandle != IntPtr.Zero)
					SetForegroundWindow(p.MainWindowHandle);
			}
		}
#endif
	}

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(IntPtr hwnd);
}
