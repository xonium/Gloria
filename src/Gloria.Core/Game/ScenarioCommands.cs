using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Gloria.Core.Ingestion;
using Gloria.Core.Weapons;

namespace Gloria.Core.Game;

/// <summary>
/// The console commands and log lines for setting up a <see cref="Scenario"/> on a local practice server.
/// Measured on CS2 build 14201, with cheats on:
/// <list type="bullet">
/// <item>A bot spawns with its team's default weapons, so the default is set before each bot is added, one at a time.</item>
/// <item><c>ent_fire &lt;pawn index&gt; SetAbsOrigin</c> and <c>SetHealth</c> work on any player's pawn, and the
/// position holds while <c>bot_stop 1</c> is on. A bot let go walks off; <c>bot_freeze</c> doesn't hold it.</item>
/// <item>Nothing turns a bot once it stands: <c>SetAbsAngles</c> and <c>ent_setang</c> do nothing to it,
/// <c>bot_place</c> keeps its yaw, and <c>bot_mimic</c> turns every bot alike and only while it is on. But a bot
/// spawns facing the way its spawn point does, and <c>ent_fire info_player_terrorist SetAbsAngles</c> turns every
/// spawn point of a team. So the spawn points are turned before each bot is added.</item>
/// <item>The console can't print another player's position, and only <c>ent_find</c> lists pawns, without saying
/// whose they are. So the pawn of a bot is the one that appeared after adding it.</item>
/// <item><c>setpos_exact</c> takes the feet, as the demo stores them; <c>getpos</c> prints the eyes. A position in
/// the floor turns noclip on, so everyone is put a little above theirs.</item>
/// <item>Only a thrown smoke blooms: a <c>smokegrenade_projectile</c> made with <c>ent_create</c> lies there as a
/// dud, and it has no input that sets it off. So the player is put on the spot, looking down, and throws one:
/// <c>slot4</c>, then <c>+attack</c> and <c>-attack</c> a moment apart (sent at once, nothing is thrown).</item>
/// </list>
/// </summary>
public static partial class ScenarioCommands
{
    /// <summary>Lists every entity with "player" in its class; pawns have the class <c>player</c> itself.</summary>
    public const string FindPawns = "ent_find player";

    public const string KickBots = "bot_kick";

    // Demo positions are whole units, so one can be half a unit inside the floor.
    private const float Lift = 2f;

    public static IReadOnlyList<string> LoadMap(string map) => ["game_alias competitive", $"map {map}"];

    /// <summary>The line CS2 prints once the map has loaded; the player spawns a moment later.</summary>
    public static bool IsMapLoaded(string line, string map) =>
        line.StartsWith($"Host activate: Loading ({map})", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <c>status</c> shows a local server on <paramref name="map"/>, which a scenario can reuse.</summary>
    public static bool IsOn(IEnumerable<string> statusLines, string map)
    {
        bool local = false, onMap = false;
        foreach (var line in statusLines)
        {
            if (line.StartsWith("Client:", StringComparison.Ordinal))
                local = line.Contains("[loopback", StringComparison.Ordinal);
            else if (line.Contains("loaded spawngroup", StringComparison.Ordinal) && line.Contains($"[1: {map} |", StringComparison.OrdinalIgnoreCase))
                onMap = true;
        }

        return local && onMap;
    }

    /// <summary>
    /// A round that never ends, with no bots, the player on <paramref name="side"/> and everyone respawning. Bots
    /// stand still from the start. Ends with a restart, which <see cref="IsRestarted"/> sees.
    /// </summary>
    public static IReadOnlyList<string> Rules(Team side) =>
    [
        "sv_cheats 1",
        "bot_quota_mode fill",
        KickBots,
        "bot_stop 1",
        "mp_warmup_end",
        "mp_freezetime 0",
        "mp_roundtime 60",
        "mp_roundtime_defuse 60",
        "mp_ignore_round_win_conditions 1",
        "mp_limitteams 0",
        "mp_autoteambalance 0",
        "mp_respawn_on_death_t 1",
        "mp_respawn_on_death_ct 1",
        "mp_free_armor 2",
        $"jointeam {(side == Team.Terrorist ? 2 : 3)} 1",
        "mp_restartgame 1",
    ];

    public static bool IsRestarted(string line) => line.StartsWith("BeginMatch", StringComparison.Ordinal);

    /// <summary>
    /// Sent before the bots are added, which is when a bot takes its behavior and difficulty: Gloria's behavior tree
    /// (<paramref name="treeFile"/>, from <see cref="BotBehaviorFiles"/>) to hold and shoot, CS2's own bots otherwise.
    /// </summary>
    public static IReadOnlyList<string> BeforeBots(ScenarioBots bots, string? treeFile) => bots.Behavior switch
    {
        BotBehavior.HoldAndShoot when treeFile is not null =>
            ["mp_bot_ai_bt_clear_cache", $"mp_bot_ai_bt \"{BotBehaviorFiles.GamePath(treeFile)}\""],
        _ =>
            [
                "mp_bot_ai_bt \"\"",
                "sv_auto_adjust_bot_difficulty 0",
                $"bot_difficulty {N((int)bots.Difficulty)}",
            ],
    };

    /// <summary>
    /// Sent once the bots are added: a bot keeps its tree, so the convar goes back to CS2's own bots and a bot game
    /// started later in the same session isn't affected.
    /// </summary>
    public static IReadOnlyList<string> AfterBots() => ["mp_bot_ai_bt \"\""];

    /// <summary>
    /// Sent last, once everyone is in place: lets the bots fight. An opponent who is killed stays dead, rather than
    /// coming back at their spawn. Standing still sends nothing, so the bots stay under <c>bot_stop 1</c>.
    /// </summary>
    public static IReadOnlyList<string> Release(ScenarioBots bots, Team opponents) => bots.FightBack
        ? [$"mp_respawn_on_death_{TeamLetter(opponents)} 0", "bot_stop 0"]
        : [];

    /// <summary>Adds one bot on the opponent's side, holding its gun and facing its way.</summary>
    public static IReadOnlyList<string> AddBot(ScenarioPlayer bot)
    {
        var team = TeamLetter(bot.Team);
        var gunClass = bot.Weapon is { } weapon ? StaticWeaponData.Instance.Classify(weapon) : WeaponClass.Other;
        var gun = bot.Weapon is { } name ? $"weapon_{name}" : null;
        return
        [
            $"ent_fire {(bot.Team == Team.Terrorist ? "info_player_terrorist" : "info_player_counterterrorist")} SetAbsAngles \"0 {N(bot.Yaw)} 0\"",
            $"mp_{team}_default_primary \"{(gunClass is WeaponClass.Other or WeaponClass.Pistol ? "" : gun)}\"",
            $"mp_{team}_default_secondary \"{(gunClass == WeaponClass.Pistol ? gun : DefaultPistol(bot.Team))}\"",
            $"bot_add_{team}",
        ];
    }

    /// <summary>What the teams spawn with normally, so a respawn isn't handed the last bot's gun.</summary>
    public static IReadOnlyList<string> ResetDefaults(Team team) =>
    [
        $"mp_{TeamLetter(team)}_default_primary \"\"",
        $"mp_{TeamLetter(team)}_default_secondary \"{DefaultPistol(team)}\"",
    ];

    /// <summary>The pawn indexes in the answer to <see cref="FindPawns"/>.</summary>
    public static IReadOnlySet<int> Pawns(IEnumerable<string> lines) =>
        lines.Select(l => Pawn().Match(l))
            .Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToHashSet();

    /// <summary>The last line of an <c>ent_find</c> answer.</summary>
    public static bool IsFindEnd(string line) => FindEnd().IsMatch(line);

    /// <summary>Puts a bot's pawn in its place, with its health.</summary>
    public static IReadOnlyList<string> PlaceBot(int pawn, ScenarioPlayer bot) =>
    [
        $"ent_fire {N(pawn)} SetAbsOrigin \"{N(bot.Position.X)} {N(bot.Position.Y)} {N(bot.Position.Z + Lift)}\"",
        $"ent_fire {N(pawn)} SetHealth {N(Math.Clamp(bot.Health, 1, 100))}",
    ];

    /// <summary>Puts the player in their place, looking where they looked, with their gun and health.</summary>
    public static IReadOnlyList<string> PlacePlayer(int pawn, ScenarioPlayer player)
    {
        var commands = new List<string>
        {
            $"setpos_exact {N(player.Position.X)} {N(player.Position.Y)} {N(player.Position.Z + Lift)}",
            $"setang_exact 0 {N(player.Yaw)} 0",
        };
        if (player.Weapon is { } weapon)
            commands.Add($"give weapon_{weapon}");
        commands.Add($"ent_fire {N(pawn)} SetHealth {N(Math.Clamp(player.Health, 1, 100))}");
        return commands;
    }

    /// <summary>
    /// Puts the player where a smoke went off, looking at their feet with a smoke grenade out. Once it is in hand,
    /// <see cref="ThrowPress"/> and then <see cref="ThrowRelease"/> drop it there.
    /// </summary>
    public static IReadOnlyList<string> HoldSmokeAt(Vector3 position) =>
    [
        $"setpos_exact {N(position.X)} {N(position.Y)} {N(position.Z + Lift)}",
        "setang_exact 89 0 0",
        "give weapon_smokegrenade",
        "slot4",
    ];

    public const string ThrowPress = "+attack";

    public const string ThrowRelease = "-attack";

    /// <summary>Flips noclip, which a position inside the floor turns on; the answer says which way it went.</summary>
    public const string ToggleNoclip = "noclip";

    public static bool IsNoclipAnswer(string line) => line.StartsWith("noclip O", StringComparison.Ordinal);

    public static bool IsNoclipOn(string line) => line.StartsWith("noclip ON", StringComparison.Ordinal);

    private static string TeamLetter(Team team) => team == Team.Terrorist ? "t" : "ct";

    private static string DefaultPistol(Team team) => team == Team.Terrorist ? "weapon_glock" : "weapon_hkp2000";

    private static string N(float value) => MathF.Round(value, 1).ToString(CultureInfo.InvariantCulture);

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\s*'player' : '[^']*' \(entindex (\d+)\)")]
    private static partial Regex Pawn();

    [GeneratedRegex(@"^\s*Found \d+ match")]
    private static partial Regex FindEnd();
}
