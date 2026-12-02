using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Gloria.Core.Game;

namespace Gloria.Services;

/// <summary>What to watch: a demo file, the tick to start at, and the player to follow.</summary>
public sealed record DemoWatchRequest(string DemoFile, int Tick, string? PlayerName);

/// <summary>
/// Plays a demo in CS2 from a tick, following a player, or sets up a moment of a round on a practice server, through
/// the game's VConsole socket (see <see cref="VConsole"/>). Starts CS2 through Steam when it isn't running; launch
/// arguments aren't needed, so nothing in the game's files changes. One of these runs at a time: a new one cancels
/// the one before.
/// </summary>
public sealed class Cs2Launcher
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
			var alreadyPlaying = state == Cs2State.Demo
				&& (await console.QueryAsync("demo_info", ct)).Select(DemoWatch.PlayingDemo).OfType<string>()
					.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(request.DemoFile), StringComparison.OrdinalIgnoreCase));

			// Right after a cold start, status can look like a game while the menu's map loads; a CS2 that Gloria just
			// started can't be in one.
			if (state == Cs2State.InGame && !launched && !await MainThread.InvokeOnMainThreadAsync(confirmLeaveGame))
				return "Left CS2 as it was.";

			if (!alreadyPlaying)
			{
				progress.Report("Loading the demo in CS2…");
				console.Drain();
				await console.SendAsync(DemoWatch.PlayDemo(request.DemoFile), ct);
				if (await console.WaitForAsync(l => DemoWatch.IsDemoStarted(l, request.DemoFile), LoadTimeout, ct) is null)
					return "CS2 didn't start the demo. Check its console for errors.";

				await console.WaitForAsync(l => DemoWatch.SkipFinishedTick(l) is not null, AutoSkipTimeout, ct);
			}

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
	/// <param name="confirmLeaveGame">Asked when CS2 is in a game that loading the map would leave.</param>
	public async Task<string> PlayScenarioAsync(Scenario scenario, IProgress<string> progress, Func<Task<bool>> confirmLeaveGame)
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
				foreach (var command in ScenarioCommands.ResetDefaults(scenario.Opponents[0].Team))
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

			BringToFront();
			var opponents = placed == 1 ? "1 opponent" : $"{placed} opponents";
			var smokes = scenario.Smokes.Count switch { 0 => "", 1 => " and 1 smoke", var n => $" and {n} smokes" };
			return placed < scenario.Opponents.Count
				? $"In CS2 on {scenario.Map}, but only {opponents} of {scenario.Opponents.Count} could be placed."
				: $"In CS2 on {scenario.Map} with {opponents}{smokes} in place. The opponents stand still; press again to reset.";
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

	private static async Task<IReadOnlySet<int>> PawnsAsync(VConsoleClient console, CancellationToken ct) =>
		ScenarioCommands.Pawns(await console.QueryAsync(ScenarioCommands.FindPawns, TimeSpan.FromSeconds(2), ScenarioCommands.IsFindEnd, ct));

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
