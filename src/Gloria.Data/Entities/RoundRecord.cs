using Gloria.Core.Ingestion;
using Gloria.Core.Strategies;

namespace Gloria.Data.Entities;

/// <summary>One live round of a demo.</summary>
public sealed class RoundRecord
{
    public int DemoId { get; set; }

    public int Number { get; set; }

    public int StartTick { get; set; }

    public int FreezeEndTick { get; set; }

    public int EndTick { get; set; }

    public Team Winner { get; set; }

    /// <summary>The game's round end reason (<see cref="RoundEndReasons"/>); null for rounds stored before it was kept.</summary>
    public int? Reason { get; set; }

    /// <summary>The Terrorists' summed equipment value after buying; null when unknown.</summary>
    public int? TEquipment { get; set; }

    public int? CtEquipment { get; set; }

    public BuyType? TBuy { get; set; }

    public BuyType? CtBuy { get; set; }

    public DemoRecord? Demo { get; set; }

    public RoundReplayRecord? Replay { get; set; }
}
