using System.Globalization;
using System.Text.RegularExpressions;

namespace Gloria.Core.Game;

/// <summary>What CS2 is doing, from its <c>status</c> output.</summary>
public enum Cs2State
{
    Unknown,

    /// <summary>In the main menu, whose background map runs on an empty local server.</summary>
    Menu,

    /// <summary>Playing a demo.</summary>
    Demo,

    /// <summary>On a server or playing a map: loading a demo would leave it.</summary>
    InGame,
}

/// <summary>
/// The console commands and log lines for watching a demo in CS2 from a given tick, following one player.
/// Measured on CS2 build 14201: <c>demo_gototick</c> takes the demo tick (DemoFile.Net's <c>CurrentDemoTick</c>,
/// which Gloria stores), not the game tick; its pause argument doesn't pause, so the demo is paused first.
/// <c>spec_player</c> takes a player's name or entity index.
/// </summary>
public static partial class DemoWatch
{
    /// <summary>Seconds of build-up shown before the moment.</summary>
    public const double LeadSeconds = 2;

    /// <summary>CS2 can drop commands in the first ticks of a demo (CS Demo Manager clamps to 96).</summary>
    public const int MinTick = 96;

    /// <summary>The tick to start at: <see cref="LeadSeconds"/> before <paramref name="tick"/>, but not before <paramref name="floor"/>.</summary>
    public static int StartTick(double tick, int tickRate, int floor = 0) =>
        Math.Max(Math.Max(MinTick, floor), (int)Math.Round(tick - LeadSeconds * Math.Max(tickRate, 1)));

    public static string PlayDemo(string path) => $"playdemo \"{path}\"";

    /// <summary>Pauses, then jumps; a paused demo stays paused through the jump.</summary>
    public static IReadOnlyList<string> Seek(int tick) =>
        ["demo_pause", $"demo_gototick {tick.ToString(CultureInfo.InvariantCulture)}"];

    /// <summary>First-person view of <paramref name="playerName"/>, or nothing without a name.</summary>
    public static IReadOnlyList<string> Follow(string? playerName) =>
        Unquote(playerName) is { Length: > 0 } name ? ["spec_mode 1", $"spec_player \"{name}\""] : [];

    /// <summary>A name the console can take in quotes: quotes and command separators removed.</summary>
    public static string Unquote(string? text) =>
        new string((text ?? "").Where(c => c is not ('"' or ';') && !char.IsControl(c)).ToArray()).Trim();

    /// <summary>The line CS2 prints once a demo has loaded and started playing.</summary>
    public static bool IsDemoStarted(string line, string path) =>
        line.StartsWith("Host activate: Playing Demo", StringComparison.Ordinal)
        && line.Contains(path, StringComparison.OrdinalIgnoreCase);

    /// <summary>The tick a jump ended at, from "Demo Skipping finished at tick 5000".</summary>
    public static int? SkipFinishedTick(string line) =>
        SkipFinished().Match(line) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>Whether a line says the game UI reached the main menu or a game, so it takes commands.</summary>
    public static bool IsUiReady(string line) =>
        line.StartsWith("ChangeGameUIState:", StringComparison.Ordinal)
        && (line.EndsWith("CSGO_GAME_UI_STATE_MAINMENU", StringComparison.Ordinal) || line.EndsWith("CSGO_GAME_UI_STATE_INGAME", StringComparison.Ordinal));

    /// <summary>The menu's background map has connected, about 2 s after the menu appears.</summary>
    public static bool IsMenuMapConnected(string line) =>
        line.StartsWith("CL:  Connected to 'loopback", StringComparison.Ordinal);

    /// <summary>
    /// Reads <c>status</c>. A demo shows "Client:  Connected [DEMO]"; the main menu runs its background map on a
    /// local server whose spawn group is <c>&lt;empty&gt;</c>.
    /// </summary>
    public static Cs2State StateOf(IEnumerable<string> statusLines)
    {
        string? client = null;
        var emptyServer = false;
        foreach (var line in statusLines)
        {
            if (line.StartsWith("Client:", StringComparison.Ordinal))
                client = line;
            else if (line.Contains("loaded spawngroup", StringComparison.Ordinal) && line.Contains("<empty>", StringComparison.Ordinal))
                emptyServer = true;
        }

        return client switch
        {
            null => Cs2State.Unknown,
            _ when client.Contains("[DEMO]", StringComparison.Ordinal) => Cs2State.Demo,
            _ when client.Contains("Disconnected", StringComparison.Ordinal) => Cs2State.Menu,
            _ when client.Contains("loopback", StringComparison.Ordinal) && emptyServer => Cs2State.Menu,
            _ => Cs2State.InGame,
        };
    }

    /// <summary>The demo being played, from <c>demo_info</c>'s "Demo contents for C:\…\x.dem:".</summary>
    public static string? PlayingDemo(string line) =>
        line.StartsWith("Demo contents for ", StringComparison.Ordinal) ? line["Demo contents for ".Length..].TrimEnd(':') : null;

    [GeneratedRegex(@"^Demo Skipping finished at tick (\d+)")]
    private static partial Regex SkipFinished();
}
