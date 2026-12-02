namespace Gloria.Core.Ingestion;

/// <summary>Base type for the game events the analysis needs, stamped with the demo tick they occurred on.</summary>
public abstract record DemoEvent(int Tick);

/// <param name="ShotsFired">
/// The shooter's consecutive-shot counter (<c>m_iShotsFired</c>) after this shot: it counts up while fire is held and
/// resets when it is released. Null when the parser couldn't read it.
/// </param>
public sealed record WeaponFireEvent(int Tick, ulong ShooterSteamId, string Weapon, int? ShotsFired = null) : DemoEvent(Tick);

/// <param name="DamageHealth">The damage the game reports. It can be off by one and isn't capped at the health left.</param>
/// <param name="HealthAfter">The victim's health after the hit, when the parser read it.</param>
public sealed record PlayerHurtEvent(
    int Tick,
    ulong VictimSteamId,
    ulong? AttackerSteamId,
    string Weapon,
    int DamageHealth,
    int HitGroup,
    int? HealthAfter = null) : DemoEvent(Tick);

public sealed record PlayerDeathEvent(
    int Tick,
    ulong VictimSteamId,
    ulong? AttackerSteamId,
    string Weapon,
    bool Headshot) : DemoEvent(Tick);

/// <summary>A flashbang blinded a player.</summary>
/// <param name="AttackerSteamId">Who threw it; a teammate or the victim themself too.</param>
/// <param name="Seconds">How long the game says the blindness lasts, with its fade.</param>
public sealed record PlayerBlindEvent(int Tick, ulong VictimSteamId, ulong? AttackerSteamId, float Seconds) : DemoEvent(Tick);

public sealed record RoundStartEvent(int Tick) : DemoEvent(Tick);

public sealed record RoundEndEvent(int Tick, Team Winner, int Reason) : DemoEvent(Tick);

public sealed record RoundFreezeEndEvent(int Tick) : DemoEvent(Tick);

/// <summary>The match went live (after warmup or a restart).</summary>
public sealed record MatchStartEvent(int Tick) : DemoEvent(Tick);

public enum GrenadeKind : byte
{
    Smoke,
    /// <summary>A molotov or incendiary fire.</summary>
    Fire,
    Flash,
    HE,
    Decoy,
}

public enum GrenadePhase : byte
{
    /// <summary>The grenade went off: it detonated, or the fire started burning.</summary>
    Start,
    /// <summary>The smoke faded, the fire went out or was put out, or the decoy exploded. Flashes and HEs have no end.</summary>
    End,
}

/// <param name="ThrowerSteamId">Null when the game doesn't say. A fire's thrower is the owner of its entity.</param>
/// <param name="EntityId">The grenade's entity, which pairs a start with its end.</param>
public sealed record GrenadeEvent(
    int Tick,
    ulong? ThrowerSteamId,
    GrenadeKind Kind,
    GrenadePhase Phase,
    int EntityId,
    System.Numerics.Vector3 Position) : DemoEvent(Tick);

public enum BombAction : byte
{
    BeginPlant,
    AbortPlant,
    Planted,
    BeginDefuse,
    AbortDefuse,
    Defused,
    Exploded,
    Dropped,
    PickedUp,
}

/// <param name="Position">
/// Where it happened: the player's position, or for <see cref="BombAction.Dropped"/> where the bomb came to rest.
/// </param>
/// <param name="Site">'A' or 'B' for plants, defuses and explosions, by the nearer bombsite center; null otherwise.</param>
public sealed record BombEvent(
    int Tick,
    ulong? PlayerSteamId,
    BombAction Action,
    System.Numerics.Vector3? Position,
    char? Site = null,
    bool HasKit = false) : DemoEvent(Tick);
