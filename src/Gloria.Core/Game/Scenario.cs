using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Weapons;

namespace Gloria.Core.Game;

/// <summary>One player of a <see cref="Scenario"/>.</summary>
/// <param name="Position">The feet, as the demo stores it.</param>
/// <param name="Yaw">View yaw in degrees.</param>
/// <param name="Weapon">The gun in hand, normalized (no <c>weapon_</c> prefix), or null to keep what the game hands out.</param>
public sealed record ScenarioPlayer(Team Team, Vector3 Position, float Yaw, int Health, string? Weapon);

/// <summary>
/// A moment of a round to play again on a practice server: where the viewed player stood, and the living opponents
/// around them, who become bots.
/// </summary>
/// <param name="Smokes">Where the smokes that were up at that moment went off.</param>
public sealed record Scenario(string Map, ScenarioPlayer Player, IReadOnlyList<ScenarioPlayer> Opponents, IReadOnlyList<Vector3> Smokes)
{
    /// <summary>A practice server holds five a side.</summary>
    public const int MaxOpponents = 5;

    /// <summary>Whether <c>map</c> can load it: workshop maps ("workshop/123/de_x") need the workshop's own command.</summary>
    public bool IsStockMap => Map.Length > 0 && Map.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>
    /// The scenario at <paramref name="tick"/>, or null when the viewed player isn't in the round or is dead by then.
    /// </summary>
    public static Scenario? From(RoundReplay replay, string map, double tick, ulong viewedSteamId)
    {
        if (replay.SampleCount == 0)
            return null;

        var sample = (int)Math.Round(replay.SampleOf(tick));
        var at = replay.TickAt(sample);
        var viewed = replay.Players.FirstOrDefault(p => p.SteamId == viewedSteamId);
        if (viewed is null || !IsAlive(viewed, sample))
            return null;

        var opponents = replay.Players
            .Where(p => p.Team != viewed.Team && p.Team is Team.Terrorist or Team.CounterTerrorist && IsAlive(p, sample))
            .Take(MaxOpponents)
            .Select(p => PlayerAt(p, sample, at))
            .ToList();
        var smokes = replay.Utility
            .Where(u => u.Kind == GrenadeKind.Smoke && u.StartTick <= at && at < u.EndTick)
            .Select(u => u.Position)
            .ToList();
        return new Scenario(map, PlayerAt(viewed, sample, at), opponents, smokes);
    }

    private static bool IsAlive(ReplayPlayer player, int sample) =>
        player.Has(sample, ReplayFlags.Present | ReplayFlags.Alive) && player.Health[sample] > 0;

    private static ScenarioPlayer PlayerAt(ReplayPlayer p, int sample, int tick) =>
        new(p.Team, new Vector3(p.X[sample], p.Y[sample], p.Z[sample]), p.Yaw[sample], p.Health[sample], GunAt(p.Weapons, tick));

    /// <summary>The gun held at the tick; with a knife or a grenade out, the gun held last before it.</summary>
    private static string? GunAt(IReadOnlyList<TraceWeapon> weapons, int tick)
    {
        string? gun = null;
        foreach (var change in weapons)
        {
            if (change.Tick > tick)
                break;
            if (StaticWeaponData.Instance.Classify(change.Weapon) != WeaponClass.Other)
                gun = change.Weapon;
        }

        return gun;
    }
}
