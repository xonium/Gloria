using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Weapons;

namespace Gloria.Core.Replays;

/// <summary>Cuts a <see cref="RoundReplay"/> out of a parsed demo.</summary>
public static class RoundReplayBuilder
{
    /// <summary>How long a smoke shows when its end wasn't recorded. A CS2 smoke lasts about 22 s on these demos.</summary>
    public const float SmokeSeconds = 22f;

    /// <summary>How long a fire shows when its end wasn't recorded. A molotov burns for 7 s.</summary>
    public const float FireSeconds = 7f;

    /// <summary>How long a decoy shows when its end wasn't recorded.</summary>
    public const float DecoySeconds = 15f;

    public static RoundReplay Build(ParsedDemo demo, RoundInfo round, int sampleInterval = RoundReplay.DefaultSampleInterval)
    {
        var timeline = demo.Timeline;
        var start = round.StartTick;
        var end = round.EndTick + (int)(RoundReplay.TailSeconds * demo.TickRate);
        if (timeline.LastTick >= 0)
        {
            end = Math.Min(end, Math.Max(timeline.LastTick, round.EndTick));
        }

        var count = Math.Max(1, (end - start) / sampleInterval + 1);
        var last = start + (count - 1) * sampleInterval;

        var players = new List<ReplayPlayer>();
        foreach (var steamId in timeline.SteamIds)
        {
            if (BuildPlayer(timeline, steamId, start, count, sampleInterval, round.FreezeEndTick) is { } player)
            {
                players.Add(player);
            }
        }

        players.Sort((a, b) => a.Team != b.Team ? b.Team.CompareTo(a.Team) : a.SteamId.CompareTo(b.SteamId));

        var kills = demo.Events
            .OfType<PlayerDeathEvent>()
            .Where(d => d.Tick >= start && d.Tick <= last)
            .Select(d => new ReplayKill(
                d.Tick,
                d.VictimSteamId,
                d.AttackerSteamId,
                StaticWeaponData.Normalize(d.Weapon),
                d.Headshot,
                timeline.TryGet(d.VictimSteamId, d.Tick, out var victim) ? victim.Position : default))
            .ToList();

        var bomb = demo.Events
            .OfType<BombEvent>()
            .Where(b => b.Tick >= start && b.Tick <= last)
            .Select(b => new ReplayBomb(b.Tick, b.Action, b.PlayerSteamId, b.Position, b.Site, b.HasKit))
            .ToList();

        var economy = demo.Events
            .OfType<PlayerEconomyEvent>()
            .Where(e => e.Tick >= round.FreezeEndTick && e.Tick <= Math.Max(last, round.EndTick))
            .GroupBy(e => e.SteamId)
            .Select(g => g.First())
            .Select(e => new ReplayEconomy(e.SteamId, e.EquipmentValue, e.Money, e.Armor, e.Helmet, e.Kit))
            .ToList();

        return new RoundReplay(
            demo.TickRate,
            start,
            round.FreezeEndTick,
            round.EndTick,
            sampleInterval,
            count,
            players,
            kills,
            Utility(demo, start, last),
            bomb)
        {
            Reason = round.Reason,
            Economy = economy,
        };
    }

    private static ReplayPlayer? BuildPlayer(PlayerTimeline timeline, ulong steamId, int start, int count, int interval, int freezeEnd)
    {
        var x = new float[count];
        var y = new float[count];
        var z = new float[count];
        var yaw = new float[count];
        var health = new byte[count];
        var flags = new ReplayFlags[count];
        var weapons = new List<TraceWeapon>();
        var team = Team.None;
        var present = false;

        // The team at freeze end decides the side; fall back to any sample for a player who joined later.
        if (timeline.TryGet(steamId, freezeEnd, out var atFreezeEnd) && IsPlaying(atFreezeEnd.Team))
        {
            team = atFreezeEnd.Team;
        }

        for (var i = 0; i < count; i++)
        {
            var tick = start + i * interval;
            if (!timeline.TryGet(steamId, tick, out var s) || !IsPlaying(s.Team))
            {
                continue;
            }

            present = true;
            if (team == Team.None)
            {
                team = s.Team;
            }

            x[i] = s.Position.X;
            y[i] = s.Position.Y;
            z[i] = s.Position.Z;
            yaw[i] = s.Yaw;
            health[i] = (byte)Math.Clamp(s.IsAlive ? s.Health : 0, 0, 255);
            var f = ReplayFlags.Present;
            if (s.IsAlive) f |= ReplayFlags.Alive;
            if (s.IsDucking) f |= ReplayFlags.Ducking;
            if (s.HasBomb) f |= ReplayFlags.HasBomb;
            flags[i] = f;

            var weapon = s.IsAlive ? StaticWeaponData.Normalize(s.ActiveWeapon ?? "") : "";
            if (weapons.Count == 0 || weapons[^1].Weapon != weapon)
            {
                weapons.Add(new TraceWeapon(tick, weapon));
            }
        }

        return present ? new ReplayPlayer(steamId, team, x, y, z, yaw, health, flags, weapons) : null;
    }

    private static bool IsPlaying(Team team) => team is Team.Terrorist or Team.CounterTerrorist;

    /// <summary>Pairs each grenade's start with its end by entity; a missing end gets the usual duration.</summary>
    private static List<ReplayUtility> Utility(ParsedDemo demo, int start, int last)
    {
        var grenades = demo.Events.OfType<GrenadeEvent>().Where(g => g.Tick >= start && g.Tick <= last).ToList();
        var ends = grenades
            .Where(g => g.Phase == GrenadePhase.End)
            .GroupBy(g => (g.Kind, g.EntityId))
            .ToDictionary(g => g.Key, g => g.Select(e => e.Tick).Order().ToList());

        var throws = demo.Events.OfType<GrenadeThrowEvent>().Where(t => t.Tick >= start && t.Tick <= last).ToList();
        var used = new bool[throws.Count];

        var result = new List<ReplayUtility>();
        foreach (var g in grenades.Where(g => g.Phase == GrenadePhase.Start))
        {
            int endTick;
            if (g.Kind is GrenadeKind.Flash or GrenadeKind.HE)
            {
                endTick = g.Tick;
            }
            else if (ends.TryGetValue((g.Kind, g.EntityId), out var candidates) && candidates.FirstOrDefault(t => t >= g.Tick) is var e and > 0)
            {
                endTick = e;
                candidates.Remove(e);
            }
            else
            {
                var seconds = g.Kind switch
                {
                    GrenadeKind.Smoke => SmokeSeconds,
                    GrenadeKind.Fire => FireSeconds,
                    _ => DecoySeconds,
                };
                endTick = Math.Min(last, g.Tick + (int)(seconds * demo.TickRate));
            }

            var thrown = ThrowOf(throws, used, g);
            result.Add(new ReplayUtility(g.Kind, g.ThrowerSteamId, g.Position, g.Tick, endTick, thrown?.Origin, thrown?.Tick));
        }

        return result;
    }

    /// <summary>
    /// The throw a grenade went off from: the latest unused throw of its kind before it, by the same entity (smokes,
    /// flashes, HEs and decoys go off as their projectile), or else by the same thrower (a fire burns as a new entity).
    /// </summary>
    private static GrenadeThrowEvent? ThrowOf(List<GrenadeThrowEvent> throws, bool[] used, GrenadeEvent g)
    {
        var best = -1;
        var bestByEntity = false;
        for (var i = 0; i < throws.Count; i++)
        {
            var t = throws[i];
            if (used[i] || t.Kind != g.Kind || t.Tick > g.Tick)
                continue;

            var byEntity = t.EntityId == g.EntityId && g.Kind != GrenadeKind.Fire;
            var byThrower = t.ThrowerSteamId is not null && t.ThrowerSteamId == g.ThrowerSteamId;
            if (!byEntity && !byThrower)
                continue;

            // Prefer the entity match; among equals, the latest throw.
            if (best < 0 || (byEntity && !bestByEntity) || (byEntity == bestByEntity && t.Tick >= throws[best].Tick))
            {
                best = i;
                bestByEntity = byEntity;
            }
        }

        if (best < 0)
            return null;

        used[best] = true;
        return throws[best];
    }
}
