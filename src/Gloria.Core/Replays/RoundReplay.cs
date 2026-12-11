using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Replays;

[Flags]
public enum ReplayFlags : byte
{
    None = 0,
    /// <summary>The player was in the game at this sample.</summary>
    Present = 1,
    Alive = 2,
    Ducking = 4,
    HasBomb = 8,
}

/// <summary>
/// One player's movement through a round, one entry per sample (see <see cref="RoundReplay.SampleInterval"/>).
/// </summary>
/// <param name="Team">The side the player played the round on.</param>
/// <param name="Yaw">View yaw in degrees, as the game stores it (counter-clockwise from +X).</param>
/// <param name="Weapons">The held weapon over time, normalized; changes only.</param>
public sealed record ReplayPlayer(
    ulong SteamId,
    Team Team,
    float[] X,
    float[] Y,
    float[] Z,
    float[] Yaw,
    byte[] Health,
    ReplayFlags[] Flags,
    IReadOnlyList<TraceWeapon> Weapons)
{
    public bool Has(int sample, ReplayFlags flag) => (Flags[sample] & flag) == flag;
}

/// <param name="Weapon">Normalized weapon name.</param>
/// <param name="Position">Where the victim died.</param>
public readonly record struct ReplayKill(int Tick, ulong Victim, ulong? Attacker, string Weapon, bool Headshot, Vector3 Position);

/// <param name="EndTick">
/// When the smoke faded or the fire went out. Equal to <paramref name="StartTick"/> for flashes and HEs, which go off
/// at once; the viewer shows them briefly.
/// </param>
/// <param name="ThrowOrigin">Where the grenade left the thrower's hand, when the throw was seen (replay version 2).</param>
/// <param name="ThrowTick">When it was thrown.</param>
public readonly record struct ReplayUtility(
    GrenadeKind Kind,
    ulong? Thrower,
    Vector3 Position,
    int StartTick,
    int EndTick,
    Vector3? ThrowOrigin = null,
    int? ThrowTick = null);

/// <summary>A player's buy in a round (see <see cref="PlayerEconomyEvent"/>).</summary>
public readonly record struct ReplayEconomy(ulong SteamId, int EquipmentValue, int Money, int Armor, bool Helmet, bool Kit);

/// <param name="Position">Where it happened; for a drop, where the bomb came to rest.</param>
/// <param name="Site">'A' or 'B' for plants, defuses and explosions.</param>
public readonly record struct ReplayBomb(int Tick, BombAction Action, ulong? Player, Vector3? Position, char? Site, bool HasKit);

/// <summary>
/// A whole round for the map replay: every player's position, yaw, health and weapon sampled every
/// <see cref="SampleInterval"/> ticks from <see cref="StartTick"/>, plus kills, utility and the bomb at exact ticks.
/// The viewer interpolates between samples.
/// </summary>
public sealed record RoundReplay(
    int TickRate,
    int StartTick,
    int FreezeEndTick,
    int EndTick,
    int SampleInterval,
    int SampleCount,
    IReadOnlyList<ReplayPlayer> Players,
    IReadOnlyList<ReplayKill> Kills,
    IReadOnlyList<ReplayUtility> Utility,
    IReadOnlyList<ReplayBomb> Bomb)
{
    /// <summary>Bump when the replay's content changes; it is part of the stored analysis version key.</summary>
    /// <remarks>2: throw origins, the players' buys and the round end reason.</remarks>
    public const int Version = 2;

    /// <summary>The game's round end reason (<see cref="RoundEndReasons"/>); 0 when unknown.</summary>
    public int Reason { get; init; }

    /// <summary>Every player's buy; empty for replays stored before version 2.</summary>
    public IReadOnlyList<ReplayEconomy> Economy { get; init; } = [];

    /// <summary>The buy of one player, if known.</summary>
    public ReplayEconomy? EconomyOf(ulong steamId)
    {
        foreach (var e in Economy)
        {
            if (e.SteamId == steamId)
                return e;
        }

        return null;
    }

    /// <summary>4 ticks at 64 Hz: 16 samples a second, smooth enough with interpolation.</summary>
    public const int DefaultSampleInterval = 4;

    /// <summary>Seconds after <see cref="EndTick"/> that are kept, for kills after the round is decided.</summary>
    public const float TailSeconds = 3f;

    public int TickAt(int sample) => StartTick + sample * SampleInterval;

    /// <summary>Fractional sample of a tick, clamped to the samples.</summary>
    public double SampleOf(double tick) => Math.Clamp((tick - StartTick) / SampleInterval, 0, Math.Max(0, SampleCount - 1));

    public int LastTick => TickAt(Math.Max(0, SampleCount - 1));

    public double Seconds(double ticks) => ticks / TickRate;
}
