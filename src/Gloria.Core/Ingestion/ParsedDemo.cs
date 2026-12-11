namespace Gloria.Core.Ingestion;

/// <summary>
/// Normalized output of parsing one demo. This is what gets cached so analysis can be
/// re-run without re-parsing the .dem file.
/// </summary>
/// <param name="Rounds">Live rounds only: warmup and restarted rounds are dropped.</param>
public sealed record ParsedDemo(
    string MapName,
    int TickRate,
    int TickCount,
    IReadOnlyList<PlayerInfo> Players,
    PlayerTimeline Timeline,
    IReadOnlyList<RoundInfo> Rounds,
    IReadOnlyList<DemoEvent> Events)
{
    public float Seconds(int ticks) => ticks / (float)TickRate;
}

public sealed record PlayerInfo(ulong SteamId, string Name);

/// <summary>One live round. Players can move from <see cref="FreezeEndTick"/>.</summary>
/// <param name="Reason">
/// The game's round end reason (<see cref="RoundEndReasons"/>); 0 when unknown, e.g. a round the demo ends in.
/// </param>
public sealed record RoundInfo(int Number, int StartTick, int FreezeEndTick, int EndTick, Team Winner, int Reason = 0);

/// <summary>The round end reasons seen in CS2 demos.</summary>
public static class RoundEndReasons
{
    public const int TargetBombed = 1;
    public const int BombDefused = 7;
    public const int TerroristsEliminated = 8;
    public const int CounterTerroristsEliminated = 9;
    public const int TargetSaved = 12;
}

public enum Team
{
    None = 0,
    Spectator = 1,
    Terrorist = 2,
    CounterTerrorist = 3,
}
