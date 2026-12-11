using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Core.Strategies;

/// <summary>A player at a moment of a round, as the win-probability model sees them.</summary>
/// <param name="Equipment">What the player bought this round (their freeze-end equipment value); 0 when unknown.</param>
public readonly record struct PlayerSnapshot(Team Team, bool Alive, int Health, Vector3 Position, int Equipment, bool Kit);

/// <summary>A moment of a round: who is alive where, the bomb, and the utility used so far.</summary>
/// <param name="Seconds">Since the freeze end.</param>
/// <param name="SincePlant">Seconds since the plant; null before it.</param>
/// <param name="Bomb">Where the bomb is: its carrier, where it lies, or where it was planted; null when unknown.</param>
/// <param name="Utility">Grenades gone off so far, by team (T, then CT) and kind (<see cref="GrenadeKind"/>).</param>
public sealed record RoundSnapshot(
    float Seconds,
    float? SincePlant,
    Vector3? Bomb,
    IReadOnlyList<PlayerSnapshot> Players,
    int[] Utility)
{
    public int Used(Team team, GrenadeKind kind) => Utility[(team == Team.Terrorist ? 0 : 5) + (int)kind];
}

/// <summary>A round as a series of snapshots, for training and using the win-probability model.</summary>
/// <param name="HasEconomy">False for replays stored before buys were kept; equipment then reads 0.</param>
public sealed record RoundStates(RoundRef Source, string Map, Team Winner, bool HasEconomy, IReadOnlyList<RoundSnapshot> Snapshots);

/// <summary>
/// What the win-probability model is given about a moment of a round. Nothing in it names the map: positions only
/// count as near a bombsite or not, so one model learns from every map.
/// </summary>
public static class WinState
{
    /// <summary>Bump when the features change; a model trained on others is refused.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Seconds between snapshots.</summary>
    public const float StepSeconds = 2f;

    /// <summary>Within this many units of a site's center a player counts as at the site.</summary>
    public const float NearSite = 800f;

    public static readonly IReadOnlyList<string> Names =
    [
        "Seconds", "Planted", "SincePlant",
        "TAlive", "CtAlive", "THealth", "CtHealth", "TEquipment", "CtEquipment", "CtKits",
        "TSmokes", "TFires", "TFlashes", "THes", "CtSmokes", "CtFires", "CtFlashes", "CtHes",
        "TNearA", "TNearB", "CtNearA", "CtNearB", "BombToSite",
    ];

    public static int Count => Names.Count;

    /// <summary>A snapshot every <see cref="StepSeconds"/> from the freeze end to the round end.</summary>
    public static RoundStates? States(RoundReplay replay, RoundRef source, string map, Team winner)
    {
        if (winner is not (Team.Terrorist or Team.CounterTerrorist))
            return null;

        var snapshots = new List<RoundSnapshot>();
        var step = StepSeconds * replay.TickRate;
        for (double tick = replay.FreezeEndTick; tick <= replay.EndTick; tick += step)
            snapshots.Add(At(replay, tick));

        return snapshots.Count == 0 ? null : new RoundStates(source, map, winner, replay.Economy.Count > 0, snapshots);
    }

    public static RoundSnapshot At(RoundReplay replay, double tick)
    {
        var sample = (int)Math.Round(replay.SampleOf(tick));
        var players = new List<PlayerSnapshot>(replay.Players.Count);
        Vector3? carrier = null;
        foreach (var p in replay.Players)
        {
            if (!p.Has(sample, ReplayFlags.Present))
                continue;
            var alive = p.Has(sample, ReplayFlags.Alive);
            var position = new Vector3(p.X[sample], p.Y[sample], p.Z[sample]);
            if (alive && p.Has(sample, ReplayFlags.HasBomb))
                carrier = position;
            var economy = replay.EconomyOf(p.SteamId);
            players.Add(new PlayerSnapshot(p.Team, alive, alive ? p.Health[sample] : 0, position, economy?.EquipmentValue ?? 0, economy?.Kit ?? false));
        }

        var bomb = BombState.At(replay, tick);
        float? sincePlant = bomb.Kind == BombStateKind.Planted ? (float)replay.Seconds(tick - bomb.Since) : null;
        var utility = new int[10];
        foreach (var u in replay.Utility)
        {
            if (u.StartTick > tick || u.Thrower is not { } thrower)
                continue;
            var team = replay.Players.FirstOrDefault(p => p.SteamId == thrower)?.Team;
            if (team is Team.Terrorist or Team.CounterTerrorist)
                utility[(team == Team.Terrorist ? 0 : 5) + (int)u.Kind]++;
        }

        return new RoundSnapshot(
            (float)replay.Seconds(tick - replay.FreezeEndTick),
            sincePlant,
            bomb.Position ?? carrier,
            players,
            utility);
    }

    /// <summary>The features of a snapshot, in the order of <see cref="Names"/>. NaN where unknown.</summary>
    public static float[] Features(RoundSnapshot s, SiteCenters sites, bool hasEconomy = true)
    {
        int Alive(Team team) => s.Players.Count(p => p.Team == team && p.Alive);
        int Health(Team team) => s.Players.Where(p => p.Team == team && p.Alive).Sum(p => p.Health);
        float Equipment(Team team) => hasEconomy ? s.Players.Where(p => p.Team == team && p.Alive).Sum(p => p.Equipment) : float.NaN;
        float Near(Team team, char site) =>
            (site == 'A' ? sites.A : sites.B) is null
                ? float.NaN
                : s.Players.Count(p => p.Team == team && p.Alive && sites.Near(p.Position, NearSite) == site);

        return
        [
            s.Seconds,
            s.SincePlant is null ? 0 : 1,
            s.SincePlant ?? 0,
            Alive(Team.Terrorist),
            Alive(Team.CounterTerrorist),
            Health(Team.Terrorist),
            Health(Team.CounterTerrorist),
            Equipment(Team.Terrorist),
            Equipment(Team.CounterTerrorist),
            hasEconomy ? s.Players.Count(p => p.Team == Team.CounterTerrorist && p.Alive && p.Kit) : float.NaN,
            s.Used(Team.Terrorist, GrenadeKind.Smoke),
            s.Used(Team.Terrorist, GrenadeKind.Fire),
            s.Used(Team.Terrorist, GrenadeKind.Flash),
            s.Used(Team.Terrorist, GrenadeKind.HE),
            s.Used(Team.CounterTerrorist, GrenadeKind.Smoke),
            s.Used(Team.CounterTerrorist, GrenadeKind.Fire),
            s.Used(Team.CounterTerrorist, GrenadeKind.Flash),
            s.Used(Team.CounterTerrorist, GrenadeKind.HE),
            Near(Team.Terrorist, 'A'),
            Near(Team.Terrorist, 'B'),
            Near(Team.CounterTerrorist, 'A'),
            Near(Team.CounterTerrorist, 'B'),
            s.SincePlant is not null ? 0 : s.Bomb is { } bomb ? sites.DistanceToNearest(bomb) ?? float.NaN : float.NaN,
        ];
    }
}

/// <summary>Gives the Terrorists' chance of winning from a moment of a round. Implemented in Gloria.Ml.</summary>
public interface IWinProbability
{
    /// <summary>The Terrorists' chance of winning for each row of features (<see cref="WinState.Features"/>).</summary>
    IReadOnlyList<double> TerroristWin(IReadOnlyList<float[]> features);
}
