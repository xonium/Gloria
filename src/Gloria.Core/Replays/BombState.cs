using System.Numerics;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Replays;

public enum BombStateKind
{
    /// <summary>Carried, or nothing known yet.</summary>
    Carried,
    Dropped,
    Planted,
    Defused,
    Exploded,
}

/// <summary>Where the bomb is at a tick of a round replay, from its events.</summary>
/// <param name="Position">Where it lies; null while carried (the carrier's flag shows it).</param>
/// <param name="Since">The tick the bomb entered this state.</param>
/// <param name="Defuser">Who is defusing it right now, if anyone.</param>
public readonly record struct BombState(BombStateKind Kind, Vector3? Position, double Since, char? Site, ulong? Defuser, bool DefuserHasKit, double? SecondsLeft)
{
    /// <summary>CS2's competitive bomb timer (mp_c4timer).</summary>
    public const double TimerSeconds = 40;

    public static BombState At(RoundReplay replay, double tick)
    {
        var state = new BombState(BombStateKind.Carried, null, replay.StartTick, null, null, false, null);
        foreach (var b in replay.Bomb)
        {
            if (b.Tick > tick)
                break;

            state = b.Action switch
            {
                BombAction.Dropped => state with { Kind = BombStateKind.Dropped, Position = b.Position, Since = b.Tick },
                BombAction.PickedUp when state.Kind == BombStateKind.Dropped => state with { Kind = BombStateKind.Carried, Position = null, Since = b.Tick },
                BombAction.Planted => state with { Kind = BombStateKind.Planted, Position = b.Position, Since = b.Tick, Site = b.Site },
                BombAction.BeginDefuse when state.Kind == BombStateKind.Planted => state with { Defuser = b.Player, DefuserHasKit = b.HasKit },
                BombAction.AbortDefuse => state with { Defuser = null, DefuserHasKit = false },
                BombAction.Defused => state with { Kind = BombStateKind.Defused, Since = b.Tick, Defuser = null, Position = state.Position ?? b.Position },
                BombAction.Exploded => state with { Kind = BombStateKind.Exploded, Since = b.Tick, Defuser = null, Position = state.Position ?? b.Position },
                _ => state,
            };
        }

        return state.Kind == BombStateKind.Planted
            ? state with { SecondsLeft = Math.Max(0, TimerSeconds - replay.Seconds(tick - state.Since)) }
            : state;
    }
}
