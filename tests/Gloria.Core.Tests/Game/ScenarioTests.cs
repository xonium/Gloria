using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Game;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Core.Tests.Game;

public class ScenarioTests
{
    private const ulong Me = 1, Mate = 2, Rifler = 3, Dead = 4, Knifer = 5;

    [Fact]
    public void From_TakesThePlayerAndTheLivingOpponents_AtTheTick()
    {
        var scenario = Scenario.From(Replay(), "de_mirage", tick: 1008, Me)!;

        Assert.Equal("de_mirage", scenario.Map);
        Assert.Equal(new ScenarioPlayer(Team.CounterTerrorist, new Vector3(12, 20, 30), 92, 80, "m4a1_silencer"), scenario.Player);
        // Not the teammate, and not the opponent who is dead by then.
        Assert.Equal(2, scenario.Opponents.Count);
        Assert.Equal(new ScenarioPlayer(Team.Terrorist, new Vector3(302, 20, 30), 92, 100, "ak47"), scenario.Opponents[0]);
    }

    [Fact]
    public void From_GivesAnOpponentWithAKnifeOutTheGunTheyHeldBefore()
    {
        var scenario = Scenario.From(Replay(), "de_mirage", tick: 1008, Me)!;

        Assert.Equal("glock", scenario.Opponents[1].Weapon);
    }

    [Fact]
    public void From_IsNull_WhenThePlayerIsDeadOrNotInTheRound()
    {
        Assert.Null(Scenario.From(Replay(), "de_mirage", tick: 1008, Dead));
        Assert.Null(Scenario.From(Replay(), "de_mirage", tick: 1008, viewedSteamId: 99));
    }

    [Fact]
    public void From_TakesTheSmokesThatAreUpAtTheTick()
    {
        Assert.Equal([new Vector3(1, 2, 3)], Scenario.From(Replay(), "de_mirage", tick: 1008, Me)!.Smokes);
        Assert.Empty(Scenario.From(Replay(), "de_mirage", tick: 1000, Me)!.Smokes);
    }

    [Fact]
    public void HoldSmokeAt_PutsThePlayerOnTheSpotLookingDown()
    {
        Assert.Equal(
            ["setpos_exact 100 -200.5 34", "setang_exact 89 0 0", "give weapon_smokegrenade", "slot4"],
            ScenarioCommands.HoldSmokeAt(new Vector3(100, -200.5f, 32)));
        Assert.True(ScenarioCommands.IsNoclipOn("noclip ON"));
        Assert.True(ScenarioCommands.IsNoclipAnswer("noclip OFF"));
        Assert.False(ScenarioCommands.IsNoclipOn("noclip OFF"));
    }

    [Fact]
    public void IsStockMap_IsFalseForWorkshopMaps()
    {
        var player = new ScenarioPlayer(Team.Terrorist, default, 0, 100, null);
        Assert.True(new Scenario("de_dust2", player, [], []).IsStockMap);
        Assert.False(new Scenario("workshop/3070428976/de_cache", player, [], []).IsStockMap);
        Assert.False(new Scenario("", player, [], []).IsStockMap);
    }

    [Fact]
    public void AddBot_TurnsItsTeamsSpawnsAndSetsTheDefaultGunBeforeAddingIt()
    {
        Assert.Equal(
            [
                "ent_fire info_player_terrorist SetAbsAngles \"0 -120.5 0\"",
                "mp_t_default_primary \"weapon_ak47\"",
                "mp_t_default_secondary \"weapon_glock\"",
                "bot_add_t",
            ],
            ScenarioCommands.AddBot(new ScenarioPlayer(Team.Terrorist, default, -120.5f, 100, "ak47")));
        Assert.Equal(
            ["mp_ct_default_primary \"\"", "mp_ct_default_secondary \"weapon_deagle\"", "bot_add_ct"],
            ScenarioCommands.AddBot(new ScenarioPlayer(Team.CounterTerrorist, default, 0, 100, "deagle")).Skip(1));
        Assert.Equal(
            [
                "ent_fire info_player_counterterrorist SetAbsAngles \"0 0 0\"",
                "mp_ct_default_primary \"\"",
                "mp_ct_default_secondary \"weapon_hkp2000\"",
                "bot_add_ct",
            ],
            ScenarioCommands.AddBot(new ScenarioPlayer(Team.CounterTerrorist, default, 0, 100, null)));
    }

    [Fact]
    public void Place_PutsEveryoneJustAboveTheirFeet_WithInvariantNumbers()
    {
        var player = new ScenarioPlayer(Team.Terrorist, new Vector3(-1656, -1800.5f, -264), 94.25f, 37, "ak47");

        Assert.Equal(
            ["ent_fire 78 SetAbsOrigin \"-1656 -1800.5 -262\"", "ent_fire 78 SetHealth 37"],
            ScenarioCommands.PlaceBot(78, player));
        Assert.Equal(
            ["setpos_exact -1656 -1800.5 -262", "setang_exact 0 94.2 0", "give weapon_ak47", "ent_fire 430 SetHealth 37"],
            ScenarioCommands.PlacePlayer(430, player));
    }

    [Fact]
    public void Rules_JoinTheSideThePlayerWasOn()
    {
        Assert.Contains("jointeam 2 1", ScenarioCommands.Rules(Team.Terrorist));
        Assert.Contains("jointeam 3 1", ScenarioCommands.Rules(Team.CounterTerrorist));
        Assert.Equal("mp_restartgame 1", ScenarioCommands.Rules(Team.Terrorist)[^1]);
    }

    [Fact]
    public void Pawns_ReadsOnlyPawnsFromEntFind()
    {
        string[] answer =
        [
            "Searching for entities with class/target name containing substrings: ",
            "\"player\"",
            "   'prop_physics_multiplayer' : '' (entindex 339) ",
            "   'player' : '' (entindex 134) ",
            "   'cs_player_controller' : '' (entindex 12) ",
            "   'player' : '' (entindex 430) ",
            "   'info_player_terrorist' : '' (entindex 16385) ",
            "Found 123 matches.",
        ];

        Assert.Equal([134, 430], ScenarioCommands.Pawns(answer).Order());
        Assert.True(ScenarioCommands.IsFindEnd(answer[^1]));
        Assert.False(ScenarioCommands.IsFindEnd(answer[3]));
    }

    [Fact]
    public void IsOn_NeedsALocalServerOnThatMap()
    {
        string[] practice =
        [
            "Server:  Running [192.168.0.35:27015]",
            "Client:  Connected [loopback:1] [last packet 0.027 sec ago]",
            "loaded spawngroup(  1)  : SV:  [1: de_mirage | main lump | mapload]",
            "loaded spawngroup(  2)  : SV:  [2: maps/prefabs/de_mirage/3dskybox_mirage_legacy | main lump | mapload | point_prefab]",
        ];

        Assert.True(ScenarioCommands.IsOn(practice, "de_mirage"));
        Assert.False(ScenarioCommands.IsOn(practice, "de_nuke"));
        Assert.False(ScenarioCommands.IsOn(["Client:  Connected [=[A:1:123:4567]:0]", practice[2]], "de_mirage"));
        Assert.True(ScenarioCommands.IsMapLoaded("Host activate: Loading (de_mirage)", "de_mirage"));
    }

    /// <summary>Three samples from tick 1000, 4 ticks apart; everyone moves 1 unit and turns 1° a sample.</summary>
    private static RoundReplay Replay()
    {
        ReplayPlayer Player(ulong id, Team team, float x, bool alive, params TraceWeapon[] weapons) => new(
            id,
            team,
            [x, x + 1, x + 2],
            [20, 20, 20],
            [30, 30, 30],
            [90, 91, 92],
            alive ? [id == Me ? (byte)80 : (byte)100, id == Me ? (byte)80 : (byte)100, id == Me ? (byte)80 : (byte)100] : [100, 0, 0],
            alive
                ? [ReplayFlags.Present | ReplayFlags.Alive, ReplayFlags.Present | ReplayFlags.Alive, ReplayFlags.Present | ReplayFlags.Alive]
                : [ReplayFlags.Present | ReplayFlags.Alive, ReplayFlags.Present, ReplayFlags.Present],
            weapons);

        return new RoundReplay(64, 1000, 1000, 1008, 4, 3,
        [
            Player(Me, Team.CounterTerrorist, 10, true, new TraceWeapon(1000, "m4a1_silencer")),
            Player(Mate, Team.CounterTerrorist, 100, true, new TraceWeapon(1000, "famas")),
            Player(Rifler, Team.Terrorist, 300, true, new TraceWeapon(1000, "glock"), new TraceWeapon(1004, "ak47")),
            Player(Dead, Team.Terrorist, 400, false, new TraceWeapon(1000, "ak47")),
            Player(Knifer, Team.Terrorist, 500, true, new TraceWeapon(1000, "glock"), new TraceWeapon(1004, "knife_karambit")),
        ],
        [],
        [
            // Up from tick 1004; an earlier one that has faded; and a fire, which isn't a smoke.
            new ReplayUtility(GrenadeKind.Smoke, Rifler, new Vector3(1, 2, 3), 1004, 2400),
            new ReplayUtility(GrenadeKind.Smoke, Rifler, new Vector3(9, 9, 9), 900, 1000),
            new ReplayUtility(GrenadeKind.Fire, Rifler, new Vector3(5, 5, 5), 1000, 1400),
        ],
        []);
    }
}
