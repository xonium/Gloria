using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Weapons;

namespace Gloria.Core.OffAngles;

/// <summary>A kill with a gun, seen from above: where the killer stood and where the victim died.</summary>
/// <param name="Demo">The demo it came from; scores leave the scored frag's own demo out.</param>
/// <param name="Side">The killer's side.</param>
/// <param name="Weapon">Normalized weapon name.</param>
/// <param name="VictimTurn">
/// Degrees (0 to 180) between where the victim looked <see cref="FragExtractor.ViewLeadSeconds"/> before the kill and
/// the direction to the killer then: 0 is facing them, 180 is looking the other way. At the kill itself nearly every
/// victim has turned to fight; a second earlier tells whether the killer caught them looking elsewhere. Null when the
/// victim's view at that moment isn't known.
/// </param>
/// <param name="AfterPlant">Whether the bomb was down at the kill.</param>
public readonly record struct Frag(
    int Demo,
    int Round,
    int Tick,
    ulong Killer,
    ulong Victim,
    Team Side,
    string Weapon,
    bool Headshot,
    Vector3 KillerAt,
    Vector3 VictimAt,
    float? VictimTurn,
    bool AfterPlant)
{
    /// <summary>A victim turned this far or more from the killer counts as caught looking away.</summary>
    public const float LookingAwayFrom = 60f;

    /// <summary>Whether the victim looked away from the killer at the kill; null when unknown.</summary>
    public bool? VictimLookingAway => VictimTurn is { } turn ? turn >= LookingAwayFrom : null;

    /// <summary>Horizontal distance from the killer to the victim, in world units.</summary>
    public float Distance => Vector2.Distance(new(KillerAt.X, KillerAt.Y), new(VictimAt.X, VictimAt.Y));
}

/// <summary>Cuts a round replay's kills into <see cref="Frag"/>s.</summary>
public static class FragExtractor
{
    /// <summary>
    /// The round's kills by one side on the other with a gun. Grenades, knives, the world, suicides and team kills
    /// are left out: where they happen says nothing about angles.
    /// </summary>
    public static IEnumerable<Frag> From(RoundReplay replay, int demo, int round)
    {
        var players = new Dictionary<ulong, ReplayPlayer>();
        foreach (var p in replay.Players)
            players.TryAdd(p.SteamId, p);

        var planted = replay.Bomb.Where(b => b.Action == BombAction.Planted).Select(b => b.Tick).DefaultIfEmpty(int.MaxValue).Min();
        foreach (var kill in replay.Kills)
        {
            if (kill.Attacker is not { } attacker || attacker == kill.Victim || !IsGun(kill.Weapon))
                continue;

            if (!players.TryGetValue(attacker, out var killer) || !players.TryGetValue(kill.Victim, out var victim))
                continue;

            if (killer.Team is not (Team.Terrorist or Team.CounterTerrorist) || killer.Team == victim.Team)
                continue;

            var k = AliveSample(replay, killer, kill.Tick);
            if (k < 0)
                continue;

            var killerAt = new Vector3(killer.X[k], killer.Y[k], killer.Z[k]);
            var before = Math.Max(replay.StartTick, kill.Tick - (int)(ViewLeadSeconds * replay.TickRate));
            var v = AliveSample(replay, victim, before);
            var kb = AliveSample(replay, killer, before);
            var killerThen = kb < 0 ? new Vector2(killerAt.X, killerAt.Y) : new Vector2(killer.X[kb], killer.Y[kb]);
            float? turn = v < 0 ? null : TurnTo(victim.Yaw[v], new Vector2(victim.X[v], victim.Y[v]), killerThen);
            yield return new Frag(
                demo,
                round,
                kill.Tick,
                attacker,
                kill.Victim,
                killer.Team,
                StaticWeaponData.Normalize(kill.Weapon),
                kill.Headshot,
                killerAt,
                kill.Position,
                turn,
                kill.Tick >= planted);
        }
    }

    /// <summary>How long before the kill the victim's view is taken, in seconds.</summary>
    public const float ViewLeadSeconds = 1f;

    public static bool IsGun(string weapon) => StaticWeaponData.Instance.Classify(weapon) != WeaponClass.Other;

    /// <summary>
    /// Degrees between a view yaw (the game's, counter-clockwise from +X) and the direction from <paramref name="from"/>
    /// to <paramref name="to"/>, 0 to 180.
    /// </summary>
    public static float TurnTo(float yaw, Vector2 from, Vector2 to)
    {
        var bearing = float.RadiansToDegrees(MathF.Atan2(to.Y - from.Y, to.X - from.X));
        var delta = MathF.Abs((yaw - bearing) % 360f);
        return delta > 180f ? 360f - delta : delta;
    }

    /// <summary>The last sample at or before <paramref name="tick"/> where the player is alive, at most two back; −1 if none.</summary>
    private static int AliveSample(RoundReplay replay, ReplayPlayer player, int tick)
    {
        if (replay.SampleCount == 0)
            return -1;

        var s = Math.Clamp((tick - replay.StartTick) / replay.SampleInterval, 0, replay.SampleCount - 1);
        for (var i = s; i >= 0 && i >= s - 2; i--)
        {
            if (player.Has(i, ReplayFlags.Present | ReplayFlags.Alive))
                return i;
        }

        return -1;
    }
}
