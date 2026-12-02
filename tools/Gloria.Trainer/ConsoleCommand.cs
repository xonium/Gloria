using System.Globalization;
using Gloria.Core.Game;

namespace Gloria.Trainer;

/// <summary>
/// Sends console commands to a running CS2 over its VConsole socket and prints what the console answers, for
/// finding out what a command does before the app relies on it. An argument that is a number is a pause in seconds.
/// </summary>
public static class ConsoleCommand
{
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(1.5);

    public static async Task RunAsync(IReadOnlyList<string> commands)
    {
        using var cts = new CancellationTokenSource();
        await using var console = await VConsoleClient.TryConnectAsync(cts.Token)
            ?? throw new TrainerException("CS2 isn't running (nothing listens on 127.0.0.1:29000).");

        foreach (var command in commands)
        {
            if (double.TryParse(command, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                Console.WriteLine($"… {seconds} s");
                var lines = new List<string>();
                await console.WaitForAsync(line => { lines.Add(line); return false; }, TimeSpan.FromSeconds(seconds), cts.Token);
                Print(lines);
                continue;
            }

            Console.WriteLine($"> {command}");
            Print(await console.QueryAsync(command, Answer, line => line.StartsWith("#end", StringComparison.Ordinal), cts.Token));
        }
    }

    private static void Print(IEnumerable<string> lines)
    {
        foreach (var line in lines)
            Console.WriteLine($"  {line}");
    }
}
