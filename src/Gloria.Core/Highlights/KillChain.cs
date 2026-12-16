using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Weapons;

namespace Gloria.Core.Highlights;

/// <summary>What kind of moment a highlight is. The order is the Highlights page's: aces first.</summary>
public enum HighlightKind
{
    /// <summary>One player killed all five opponents in a round.</summary>
    Ace,

    /// <summary>Kills in quick succession (<see cref="HighlightThresholds.ChainGapSeconds"/> or less apart).</summary>
    MultiFrag,

    /// <summary>A kill whose first shot hit right after a fast, wide turn onto the opponent.</summary>
    Flick,
}

/// <param name="Weapon">Normalized weapon name.</param>
public readonly record struct ChainKill(int Tick, ulong Victim, string Weapon, bool Headshot);

/// <summary>Kills by one player on the other side within a round: an ace, or a multi-frag.</summary>
/// <param name="Kills">In tick order.</param>
public sealed record KillChain(int Demo, int Round, ulong Killer, HighlightKind Kind, IReadOnlyList<ChainKill> Kills)
{
    public int FirstTick => Kills[0].Tick;

    public int LastTick => Kills[^1].Tick;

    public int Headshots => Kills.Count(k => k.Headshot);

    /// <summary>The weapons the kills were made with, most used first.</summary>
    public IReadOnlyList<string> Weapons => Kills
        .GroupBy(k => k.Weapon)
        .OrderByDescending(g => g.Count())
        .Select(g => g.Key)
        .ToList();
}

/// <summary>Cuts a round replay's kills into <see cref="KillChain"/>s.</summary>
public static class KillChainFinder
{
    /// <summary>Players on a full side; an ace needs this many opponents, all killed by one player.</summary>
    public const int FullSide = 5;

    /// <summary>
    /// Every player's aces and multi-frags in the round. Only kills on the other side count, with any weapon (a
    /// grenade too); suicides, team kills and the world don't. An ace is one chain covering all its kills however far
    /// apart; other kills are split wherever more than <see cref="HighlightThresholds.ChainGapSeconds"/> pass between
    /// two, and runs of two or more are multi-frags.
    /// </summary>
    public static IEnumerable<KillChain> From(RoundReplay replay, int demo, int round)
    {
        var teams = new Dictionary<ulong, Team>();
        foreach (var p in replay.Players)
            teams.TryAdd(p.SteamId, p.Team);

        var byKiller = new Dictionary<ulong, List<ChainKill>>();
        foreach (var kill in replay.Kills.OrderBy(k => k.Tick))
        {
            if (kill.Attacker is not { } attacker || attacker == kill.Victim)
                continue;
            if (!teams.TryGetValue(attacker, out var side) || !teams.TryGetValue(kill.Victim, out var victimSide))
                continue;
            if (side is not (Team.Terrorist or Team.CounterTerrorist) || side == victimSide)
                continue;

            if (!byKiller.TryGetValue(attacker, out var kills))
                byKiller[attacker] = kills = [];

            // A victim dies once; a repeated event would count them twice.
            if (kills.Any(k => k.Victim == kill.Victim))
                continue;
            kills.Add(new ChainKill(kill.Tick, kill.Victim, StaticWeaponData.Normalize(kill.Weapon), kill.Headshot));
        }

        var gap = (int)Math.Round(HighlightThresholds.ChainGapSeconds * Math.Max(replay.TickRate, 1));
        foreach (var (killer, kills) in byKiller)
        {
            var opponents = replay.Players
                .Where(p => p.Team != teams[killer] && p.Team is Team.Terrorist or Team.CounterTerrorist)
                .Select(p => p.SteamId)
                .ToHashSet();
            if (opponents.Count >= FullSide && opponents.All(o => kills.Any(k => k.Victim == o)))
            {
                yield return new KillChain(demo, round, killer, HighlightKind.Ace, kills);
                continue;
            }

            var run = new List<ChainKill>();
            foreach (var kill in kills)
            {
                if (run.Count > 0 && kill.Tick - run[^1].Tick > gap)
                {
                    if (run.Count >= 2)
                        yield return new KillChain(demo, round, killer, HighlightKind.MultiFrag, run);
                    run = [];
                }

                run.Add(kill);
            }

            if (run.Count >= 2)
                yield return new KillChain(demo, round, killer, HighlightKind.MultiFrag, run);
        }
    }
}
