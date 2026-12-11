using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Core.Strategies;

/// <summary>How much a team spent on a round. Win rates differ more by this than by anything a team does.</summary>
public enum BuyType : byte
{
    Pistol = 1,
    Eco = 2,
    Force = 3,
    Full = 4,
}

public static class BuyTypes
{
    /// <summary>Under this average equipment value per player, a team saved.</summary>
    public const int EcoBelow = 1500;

    /// <summary>From this average equipment value per player, a team bought rifles and armor (an AK, kevlar and a smoke is about $3650).</summary>
    public const int FullFrom = 3500;

    /// <summary>A pistol round's team rarely has more than a pistol, armor and a grenade per player.</summary>
    public const int PistolBelow = 1300;

    /// <summary>The first round of each half in regulation (MR12), when money is reset.</summary>
    public static bool IsPistolRound(int roundNumber) => roundNumber is 1 or 13;

    /// <param name="averageEquipment">The team's average equipment value per player.</param>
    public static BuyType Classify(int roundNumber, double averageEquipment) =>
        IsPistolRound(roundNumber) && averageEquipment < PistolBelow ? BuyType.Pistol
        : averageEquipment < EcoBelow ? BuyType.Eco
        : averageEquipment < FullFrom ? BuyType.Force
        : BuyType.Full;

    /// <summary>A team's buy in a round, or null when the replay has no economy (stored before replay version 2).</summary>
    public static TeamBuy? Of(RoundReplay replay, int roundNumber, Team team)
    {
        var values = replay.Players
            .Where(p => p.Team == team)
            .Select(p => replay.EconomyOf(p.SteamId))
            .Where(e => e is not null)
            .Select(e => e!.Value.EquipmentValue)
            .ToList();
        if (values.Count == 0)
            return null;

        var total = values.Sum();
        return new TeamBuy(total, Classify(roundNumber, total / (double)values.Count));
    }

    public static string Label(BuyType buy) => buy switch
    {
        BuyType.Pistol => "Pistol",
        BuyType.Eco => "Eco",
        BuyType.Force => "Force",
        _ => "Full buy",
    };
}

/// <param name="Equipment">The team's summed equipment value.</param>
public readonly record struct TeamBuy(int Equipment, BuyType Buy);
