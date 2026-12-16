using System.Globalization;
using System.Text.RegularExpressions;

namespace Gloria.Core.Game;

/// <summary>
/// The command line and console commands for recording a clip of a demo in CS2 with HLAE (advancedfx), the way CS Demo
/// Manager does: HLAE starts CS2 with <c>-insecure</c> and its hook, <c>mirv_streams</c> renders each frame at a fixed
/// frame rate straight into FFmpeg, and the game's sound goes to a WAV beside it. Measured on CS2 build 14201 with HLAE
/// 2.193.2: <c>mirv_cmd addAtTick</c> takes the demo tick, so starting and ending the recording there gives exactly
/// the frames between the two ticks; a recording started while the demo is paused records frozen frames.
/// </summary>
public static partial class ClipCommands
{
    public const int Fps = 60;

    /// <summary>Seconds of a duel's clip before first contact.</summary>
    public const double DuelLeadSeconds = 2;

    /// <summary>Seconds of a duel's clip after its end, to see the kill or the death land.</summary>
    public const double DuelTailSeconds = 1.5;

    /// <summary>Length of a clip from a moment of the round replay.</summary>
    public const double MomentSeconds = 10;

    /// <summary>The name of the FFmpeg setting the recording uses; it stays registered until CS2 quits.</summary>
    public const string Preset = "gloria";

    /// <summary>Asks whether HLAE is loaded: it lists its subcommands, a stock CS2 says "Unknown command".</summary>
    public const string ProbeHlae = "mirv_streams";

    public const string DemoUiModeQuery = "demo_ui_mode";

    /// <summary>
    /// Outlines and names through walls for spectators. It is an archived setting, so a clip turns it off and puts the
    /// user's value back afterwards.
    /// </summary>
    public const string XrayConvar = "spec_show_xray";

    /// <summary>The full playback bar, CS2's default, for watching a demo after a recording hid it.</summary>
    public const string ShowDemoUi = "demo_ui_mode 2";

    public const string Resume = "demo_resume";

    /// <summary>
    /// Sent before <c>playdemo</c>: <c>demo_ui_mode</c> only applies when a demo loads. Hides the playback bar and the
    /// developer overlays (build info, TrueView's status, telemetry); the spectator HUD stays.
    /// </summary>
    public static IReadOnlyList<string> BeforeLoad { get; } =
    [
        "demo_ui_mode 0",
        "r_show_build_info 0",
        "cl_trueview_show_status 0",
        "cl_hud_telemetry_frametime_show 0",
        "cl_hud_telemetry_net_misdelivery_show 0",
        "cl_hud_telemetry_ping_show 0",
        "cl_hud_telemetry_serverrecvmargin_graph_show 0",
    ];

    /// <summary>
    /// The commands for <paramref name="look"/>. Every look hides the spectator key hints and highlights the followed
    /// player's kills and deaths in the kill feed as the game highlights your own (HLAE's <c>mirv_deathmsg
    /// localPlayer</c>). All of them work mid-demo; <c>cl_drawhud</c> needs <c>sv_cheats 1</c>, which
    /// <see cref="Setup"/> sends first.
    /// </summary>
    public static IReadOnlyList<string> Look(ClipLook look, ulong? steamId) =>
    [
        $"{XrayConvar} {(look == ClipLook.SpectatorHudXray ? 1 : 0)}",
        $"cl_drawhud {(look == ClipLook.Clean ? 0 : 1)}",
        $"cl_draw_only_deathnotices {(look == ClipLook.Minimal ? 1 : 0)}",
        "cl_spec_show_bindings 0",
        "mirv_deathmsg clear",
        steamId is { } id ? $"mirv_deathmsg localPlayer x{id.ToString(CultureInfo.InvariantCulture)}" : "mirv_deathmsg localPlayer default",
    ];

    /// <summary>
    /// Puts back what <see cref="Look"/> changed, so watching a demo afterwards has its HUD; the x-ray setting is the
    /// user's archived value.
    /// </summary>
    public static IReadOnlyList<string> AfterClip(int? xray) =>
    [
        "cl_drawhud 1",
        "cl_draw_only_deathnotices 0",
        "cl_spec_show_bindings 1",
        "mirv_deathmsg localPlayer default",
        .. xray is { } value ? [$"{XrayConvar} {value.ToString(CultureInfo.InvariantCulture)}"] : Array.Empty<string>(),
    ];

    /// <summary>Stops a recording now and drops the scheduled commands, for a clip that was cancelled.</summary>
    public static IReadOnlyList<string> Abort { get; } = ["mirv_cmd clear", "mirv_streams record end"];

    /// <summary>
    /// The HLAE command line that starts CS2 with its hook, windowed at <paramref name="width"/>×<paramref name="height"/>.
    /// <c>-afxDisableSteamStorage</c> keeps the recording's settings out of the user's cloud config.
    /// </summary>
    public static string HlaeArguments(string hlaeFolder, string cs2Exe, int width = 1920, int height = 1080) =>
        "-noGui -autoStart -noConfig -afxDisableSteamStorage -customLoader"
        + $" -hookDllPath \"{Path.Combine(hlaeFolder, "x64", "AfxHookSource2.dll")}\""
        + $" -programPath \"{cs2Exe}\""
        + $" -cmdLine \"-steam -insecure -novid -sw -w {width.ToString(CultureInfo.InvariantCulture)} -h {height.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>
    /// Points the recording at <paramref name="folder"/> (HLAE writes <c>take0000\video.mp4</c> and <c>audio.wav</c>
    /// in it) and encodes with x264. Adding the preset again in the same game only prints an error.
    /// </summary>
    public static IReadOnlyList<string> Setup(string folder, int crf = 18) =>
    [
        "sv_cheats 1",
        $"mirv_streams record name \"{folder.Replace('\\', '/')}\"",
        $"mirv_streams record fps {Fps.ToString(CultureInfo.InvariantCulture)}",
        "mirv_streams record startMovieWav 1",
        $"mirv_streams settings add ffmpeg {Preset} \"-c:v libx264 -pix_fmt yuv420p -crf {crf.ToString(CultureInfo.InvariantCulture)} {{QUOTE}}{{AFX_STREAM_PATH}}\\\\video.mp4{{QUOTE}}\"",
        $"mirv_streams record screen settings {Preset}",
        "mirv_streams record screen enabled 1",
    ];

    /// <summary>Starts the recording at <paramref name="start"/> and ends it at <paramref name="end"/>, then pauses.</summary>
    public static IReadOnlyList<string> Schedule(int start, int end) =>
    [
        "mirv_cmd clear",
        $"mirv_cmd addAtTick {start.ToString(CultureInfo.InvariantCulture)} mirv_streams record start",
        $"mirv_cmd addAtTick {end.ToString(CultureInfo.InvariantCulture)} mirv_streams record end",
        $"mirv_cmd addAtTick {(end + 1).ToString(CultureInfo.InvariantCulture)} demo_pause",
    ];

    /// <summary>A duel's clip: <see cref="DuelLeadSeconds"/> before contact to <see cref="DuelTailSeconds"/> after its end.</summary>
    public static (int Start, int End) DuelRange(int startTick, int endTick, int tickRate)
    {
        var rate = Math.Max(tickRate, 1);
        var start = Math.Max(EarliestStart(rate), (int)Math.Round(startTick - DuelLeadSeconds * rate));
        return (start, Math.Max(start + rate, (int)Math.Round(endTick + DuelTailSeconds * rate)));
    }

    /// <summary>
    /// A clip from a moment of the round replay: from <see cref="DemoWatch.LeadSeconds"/> before it, like Watch in CS2,
    /// for <see cref="MomentSeconds"/>, inside the round.
    /// </summary>
    public static (int Start, int End) MomentRange(double tick, int tickRate, int roundStart, int roundEnd)
    {
        var rate = Math.Max(tickRate, 1);
        var start = Math.Max(EarliestStart(rate), DemoWatch.StartTick(tick, rate, roundStart));
        var end = Math.Min(roundEnd, start + (int)Math.Round(MomentSeconds * rate));
        return (start, Math.Max(end, start + rate));
    }

    /// <summary>The tick to wait paused at before the clip: a second ahead, so following the player settles first.</summary>
    public static int SetupTick(int start, int tickRate) => Math.Max(DemoWatch.MinTick, start - Math.Max(tickRate, 1));

    /// <summary>Whether the answer to <see cref="ProbeHlae"/> came from HLAE.</summary>
    public static bool IsHlaeAnswer(string line) => line.Contains("mirv_streams record", StringComparison.Ordinal);

    /// <summary>The value from "demo_ui_mode = 0".</summary>
    public static int? DemoUiMode(IEnumerable<string> lines) => IntConvar(lines, DemoUiModeQuery);

    /// <summary>A whole-number convar's value from the console's answer to its name, "spec_show_xray = 1".</summary>
    public static int? IntConvar(IEnumerable<string> lines, string name) => lines
        .Select(l => l.Trim())
        .Where(l => l.StartsWith(name + " = ", StringComparison.Ordinal))
        .Select(l => int.TryParse(l[(name.Length + 3)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (int?)null)
        .FirstOrDefault(v => v is not null);

    /// <summary>The frame count from HLAE's "Finishing movie: … [371 frames @ 60.000000 == 6.183333 seconds]".</summary>
    public static int? FinishedFrames(string line) =>
        FinishingMovie().Match(line) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>FFmpeg arguments that put the WAV beside the video, copying the video as it is.</summary>
    public static IReadOnlyList<string> MuxArguments(string video, string? audio, string output) => audio is null
        ? ["-y", "-v", "error", "-i", video, "-c", "copy", "-movflags", "+faststart", output]
        : ["-y", "-v", "error", "-i", video, "-i", audio, "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-shortest", "-movflags", "+faststart", output];

    /// <summary>
    /// FFmpeg arguments for one part of a stitched movie: like <see cref="MuxArguments"/>, but a take without sound
    /// gets a silent track, so every part has the same streams and the parts join without re-encoding.
    /// </summary>
    public static IReadOnlyList<string> PartArguments(string video, string? audio, string output) => audio is null
        ? ["-y", "-v", "error", "-i", video, "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2", "-shortest", "-movflags", "+faststart", output]
        : ["-y", "-v", "error", "-i", video, "-i", audio, "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-ar", "48000", "-ac", "2", "-shortest", "-movflags", "+faststart", output];

    /// <summary>The list FFmpeg's concat demuxer reads: one <c>file '…'</c> line per part, quotes escaped.</summary>
    public static string ConcatList(IEnumerable<string> parts) =>
        string.Concat(parts.Select(p => $"file '{p.Replace('\\', '/').Replace("'", "'\\''")}'\n"));

    /// <summary>
    /// FFmpeg arguments that join the parts listed in <paramref name="list"/> into <paramref name="output"/> without
    /// re-encoding, printing progress (<c>out_time_us=…</c>) on stdout.
    /// </summary>
    public static IReadOnlyList<string> ConcatArguments(string list, string output) =>
        ["-y", "-v", "error", "-nostats", "-progress", "pipe:1", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", output];

    /// <summary>The seconds written so far, from FFmpeg's <c>-progress</c> line <c>out_time_us=1234567</c>.</summary>
    public static double? ProgressSeconds(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal)
        && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us)
            ? us / 1_000_000.0
            : null;

    /// <summary>A file name without characters Windows refuses, single-spaced, and not too long.</summary>
    public static string FileName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var cleaned = new string(text.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        cleaned = Spaces().Replace(cleaned, " ").Trim().TrimEnd('.');
        if (cleaned.Length > 120)
            cleaned = cleaned[..120].TrimEnd();
        return cleaned.Length > 0 ? cleaned : "clip";
    }

    // The setup tick a second earlier must still be inside the demo.
    private static int EarliestStart(int rate) => DemoWatch.MinTick + rate;

    [GeneratedRegex(@"Finishing movie: .*\[(\d+) frames")]
    private static partial Regex FinishingMovie();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>What is on screen in a clip, besides the game. A demo only has the spectator's HUD, not the player's.</summary>
public enum ClipLook
{
    /// <summary>Only the crosshair and the kill feed (<c>cl_draw_only_deathnotices 1</c>).</summary>
    Minimal,

    /// <summary>Nothing but the game and the gun: no crosshair, no kill feed, no HUD (<c>cl_drawhud 0</c>).</summary>
    Clean,

    /// <summary>The spectator's HUD of a demo, without outlines of players through walls.</summary>
    SpectatorHud,

    /// <summary>The spectator's HUD with outlines and names of every player through walls, as CS2 shows a demo.</summary>
    SpectatorHudXray,
}
