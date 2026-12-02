using System.Net.Sockets;
using System.Threading.Channels;

namespace Gloria.Core.Game;

/// <summary>A connection to CS2's VConsole: sends commands and reads the console's lines.</summary>
public sealed class VConsoleClient : IAsyncDisposable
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

    /// <summary>Runs a command and collects what the console prints in the next second (<c>status</c> ends sooner, at its <c>#end</c>).</summary>
    public Task<IReadOnlyList<string>> QueryAsync(string command, CancellationToken ct) =>
        QueryAsync(command, TimeSpan.FromSeconds(1), line => line.StartsWith("#end", StringComparison.Ordinal), ct);

    /// <summary>Runs a command and collects what the console prints until <paramref name="wait"/> has passed or a line is the answer's last.</summary>
    public async Task<IReadOnlyList<string>> QueryAsync(string command, TimeSpan wait, Func<string, bool> isLast, CancellationToken ct)
    {
        Drain();
        await _stream.WriteAsync(VConsole.Command(command), ct);
        var lines = new List<string>();
        await WaitForAsync(line =>
        {
            lines.Add(line);
            return isLast(line);
        }, wait, ct);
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
