using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Gloria.Core.Game;

namespace Gloria.Services;

/// <summary>What to watch: a demo file, the tick to start at, and the player to follow.</summary>
public sealed record DemoWatchRequest(string DemoFile, int Tick, string? PlayerName);

/// <summary>
/// Plays a demo in CS2 from a tick, following a player, through the game's VConsole socket (see <see cref="VConsole"/>).
/// Starts CS2 through Steam when it isn't running; launch arguments aren't needed, so nothing in the game's files changes.
/// One watch runs at a time: a new one cancels the one before.
/// </summary>
public sealed class Cs2Launcher
{
	private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(3);
	private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(90);
	private static readonly TimeSpan SeekTimeout = TimeSpan.FromSeconds(15);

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

			var launched = false;
			if (!IsRunning())
			{
				progress.Report("Starting CS2…");
				Process.Start(new ProcessStartInfo("steam://rungameid/730") { UseShellExecute = true });
				launched = true;
			}

			await using var console = await ConnectAsync(ct);
			if (console is null)
				return "Couldn't reach CS2's console. Is it starting?";

			if (launched || !console.SawUiReady)
			{
				progress.Report("Waiting for CS2's menu…");
				if (!await WaitUntilReadyAsync(console, launched, ct))
					return "CS2 didn't reach its menu in time.";
			}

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

/// <summary>A connection to CS2's VConsole: sends commands and reads the console's lines.</summary>
internal sealed class VConsoleClient : IAsyncDisposable
{
	private readonly TcpClient _tcp;
	private readonly NetworkStream _stream;
	private readonly Channel<string> _lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
	private readonly CancellationTokenSource _stop = new();
	private readonly TaskCompletionSource _history = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _uiReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _menuMap = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Task _reader;

	private VConsoleClient(TcpClient tcp)
	{
		_tcp = tcp;
		_stream = tcp.GetStream();
		_reader = Task.Run(ReadAsync);
	}

	/// <summary>Completes once any line, live or replayed history, showed the menu or a game.</summary>
	public Task UiReady => _uiReady.Task;

	/// <summary>Completes once the menu's background map has connected.</summary>
	public Task MenuMapConnected => _menuMap.Task;

	public bool SawUiReady => _uiReady.Task.IsCompleted;

	public static async Task<VConsoleClient?> TryConnectAsync(CancellationToken ct)
	{
		var tcp = new TcpClient();
		try
		{
			await tcp.ConnectAsync("127.0.0.1", VConsole.Port, ct);
		}
		catch (SocketException)
		{
			tcp.Dispose();
			return null;
		}

		var client = new VConsoleClient(tcp);
		// A running game replays its history first; wait for it so SawUiReady is known and old lines aren't taken as
		// answers. A game that is still starting replays it later, or never.
		await Task.WhenAny(client._history.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
		return client;
	}

	public async Task SendAsync(string command, CancellationToken ct)
	{
		await _stream.WriteAsync(VConsole.Command(command), ct);
		// The console runs commands once per frame; spacing them keeps their order and lets a jump settle.
		await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
	}

	/// <summary>Drops the lines read so far, so a wait only sees what follows.</summary>
	public void Drain()
	{
		while (_lines.Reader.TryRead(out _))
		{
		}
	}

	/// <summary>The first line that matches, or null after the timeout.</summary>
	public async Task<string?> WaitForAsync(Func<string, bool> match, TimeSpan timeout, CancellationToken ct)
	{
		using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timer.CancelAfter(timeout);
		try
		{
			await foreach (var line in _lines.Reader.ReadAllAsync(timer.Token))
			{
				if (match(line))
					return line;
			}
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested)
		{
		}

		return null;
	}

	/// <summary>Runs a command and collects what the console prints in the next second.</summary>
	public async Task<IReadOnlyList<string>> QueryAsync(string command, CancellationToken ct)
	{
		Drain();
		await _stream.WriteAsync(VConsole.Command(command), ct);
		var lines = new List<string>();
		await WaitForAsync(line =>
		{
			lines.Add(line);
			return line.StartsWith("#end", StringComparison.Ordinal);
		}, TimeSpan.FromSeconds(1), ct);
		return lines;
	}

	private async Task ReadAsync()
	{
		var header = new byte[VConsole.HeaderSize];
		// A client that connects while CS2 is still starting gets no history and no banners: every line is live.
		var inHistory = false;
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				await _stream.ReadExactlyAsync(header, _stop.Token);
				var (type, length) = VConsole.ReadHeader(header);
				var body = new byte[length];
				await _stream.ReadExactlyAsync(body, _stop.Token);
				if (type != "PRNT")
					continue;

				var line = VConsole.PrintText(body);
				if (DemoWatch.IsUiReady(line))
					_uiReady.TrySetResult();
				else if (DemoWatch.IsMenuMapConnected(line))
					_menuMap.TrySetResult();
				if (line.Contains(VConsole.EndOfBufferedMessages, StringComparison.Ordinal))
				{
					inHistory = false;
					_history.TrySetResult();
					continue;
				}

				if (line.Contains(VConsole.BufferedMessages, StringComparison.Ordinal))
					inHistory = true;

				// Demo playback prints "Ignoring CSVCMsg…" many times a second; nothing waits for them.
				if (!inHistory && !line.StartsWith("Ignoring CSVCMsg", StringComparison.Ordinal))
					_lines.Writer.TryWrite(line);
			}
		}
		catch (Exception)
		{
			// The game quit or sent something unreadable; completing the channel ends every wait.
		}
		finally
		{
			_history.TrySetResult();
			_lines.Writer.TryComplete();
		}
	}

	public async ValueTask DisposeAsync()
	{
		_stop.Cancel();
		_tcp.Dispose();
		await _reader.ConfigureAwait(false);
		_stop.Dispose();
	}
}
