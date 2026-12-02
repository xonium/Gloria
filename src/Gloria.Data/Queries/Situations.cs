using Gloria.Data.Entities;

namespace Gloria.Data.Queries;

/// <summary>One kind of duel, e.g. "Long range" or "Peeking", with the player's numbers in it.</summary>
/// <param name="Group">What the duels are sorted by: "Distance" or "Movement".</param>
public sealed record SituationStats(string Group, string Name, EncounterStats Stats);

/// <summary>
/// Sorts duels by the situation they were fought in, so a player sees where they lose: at long range, when
/// peeking, when being peeked. Distances are at the first shot. Movement is both players' speed at first contact,
/// which the game's spotted state reports up to half a second late, so it is a rough split.
/// </summary>
public static class Situations
{
    /// <summary>Closer than this is close range, in world units: about the width of a bombsite entrance area.</summary>
    public const float CloseUnits = 500;

    /// <summary>Farther than this is long range, in world units: a long corridor or a cross-map angle.</summary>
    public const float LongUnits = 1500;

    /// <summary>Above this speed a player is moving, in units per second: faster than a crouch walk.</summary>
    public const float MovingSpeed = 90;

    public const string Distance = "Distance";

    public const string Movement = "Movement";

    public static string DistanceOf(float distance) =>
        distance < CloseUnits ? "Close range" : distance <= LongUnits ? "Medium range" : "Long range";

    /// <summary>Null when the speeds weren't recorded.</summary>
    public static string? MovementOf(float? playerSpeed, float? opponentSpeed) => (playerSpeed, opponentSpeed) switch
    {
        (null, _) or (_, null) => null,
        ( > MovingSpeed, > MovingSpeed) => "Both moving",
        ( > MovingSpeed, _) => "Peeking",
        (_, > MovingSpeed) => "Holding",
        _ => "Both still",
    };

    /// <summary>Every situation with at least one encounter, in a fixed order.</summary>
    public static IReadOnlyList<SituationStats> Of(IReadOnlyList<EncounterRecord> encounters) =>
        Of(encounters, e => e.DistanceAtFirstShot, e => e.PlayerSpeedAtStart, e => e.OpponentSpeedAtStart, GloriaReadModel.Tally);

    internal static IReadOnlyList<SituationStats> Of<T>(
        IReadOnlyList<T> encounters,
        Func<T, float> distance,
        Func<T, float?> playerSpeed,
        Func<T, float?> opponentSpeed,
        Func<IEnumerable<T>, EncounterStats> tally)
    {
        var result = new List<SituationStats>();
        Add(Distance, ["Close range", "Medium range", "Long range"], e => DistanceOf(distance(e)));
        Add(Movement, ["Peeking", "Holding", "Both moving", "Both still"], e => MovementOf(playerSpeed(e), opponentSpeed(e)));
        return result;

        void Add(string group, string[] names, Func<T, string?> of)
        {
            var byName = encounters.ToLookup(of);
            foreach (var name in names)
            {
                if (byName[name].Any())
                    result.Add(new SituationStats(group, name, tally(byName[name])));
            }
        }
    }
}
