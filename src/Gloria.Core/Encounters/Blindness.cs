using Gloria.Core.Ingestion;

namespace Gloria.Core.Encounters;

/// <summary>
/// How long a flashbang kept a player from seeing, from the game's <c>player_blind</c> events. A duel fought blind
/// says nothing about the player's aim, so its reaction time and habits are left out of the statistics.
/// </summary>
public static class Blindness
{
    /// <summary>
    /// A duel counts as flashed from this many blind seconds. The game's duration includes the fade at the end,
    /// when the player already sees enough to aim, so a short remainder doesn't count.
    /// </summary>
    public const float FlashedSeconds = 0.5f;

    public static bool IsFlashed(float blindSeconds) => blindSeconds >= FlashedSeconds;

    /// <summary>
    /// Seconds the player was still blind from <paramref name="fromTick"/> on, by flashes that went off no later
    /// than <paramref name="toTick"/>. For an encounter: from first contact, by flashes up to the first shot.
    /// </summary>
    public static float SecondsFrom(ParsedDemo demo, ulong player, int fromTick, int toTick)
    {
        var until = fromTick;
        foreach (var blind in DemoIndex.For(demo).BlindsOf(player))
        {
            if (blind.Tick > toTick)
                break;

            until = Math.Max(until, blind.Tick + (int)MathF.Ceiling(blind.Seconds * demo.TickRate));
        }

        return (until - fromTick) / (float)demo.TickRate;
    }
}
