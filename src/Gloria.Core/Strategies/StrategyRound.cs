using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>A player killed in a strategy's round: when (seconds after the freeze end), which side and where they fell.</summary>
public readonly record struct StrategyDeath(float Seconds, Team Team, Vector3 Position);

/// <summary>Which stored round a <see cref="StrategyRound"/> came from.</summary>
public readonly record struct RoundRef(int DemoId, int Round);

/// <summary>
/// One side's play in one round, as the Strategies page compares them: that side's paths and utility from the freeze
/// end (a <see cref="TacticRecording"/>), where and when the bomb went down, the buy and whether the side won.
/// </summary>
/// <param name="ExpectedWin">
/// The chance the win-probability model gave this side at the freeze end, from both teams' buys; null without a model.
/// </param>
/// <param name="Opponents">
/// The other side in the same round over the same window, for what it did against this side (<see cref="StrategyResponse"/>).
/// </param>
/// <param name="Deaths">Everyone killed in the round over the same window, either side, so the page shows where it fought.</param>
public sealed record StrategyRound(
    RoundRef Source,
    string Map,
    Team Side,
    BuyType? Buy,
    bool Won,
    int Reason,
    char? PlantSite,
    float? PlantSeconds,
    Vector3? PlantPosition,
    TacticRecording Recording,
    double? ExpectedWin = null,
    TacticRecording? Opponents = null,
    IReadOnlyList<StrategyDeath>? Deaths = null)
{
    /// <summary>How long a round is followed from the freeze end, for the plan. Most executes land by then; CT setups show sooner.</summary>
    public static float WindowSeconds(Team side) => side == Team.Terrorist ? 75f : 40f;

    /// <summary>
    /// How much of the round counts when rounds are compared: the opening, where a side shows what it means to do,
    /// before most fights are decided (<see cref="StrategyDistance"/>).
    /// </summary>
    public static float CompareWindow(Team side) => side == Team.Terrorist ? 45f : 30f;

    public float CompareSeconds => Math.Min(Recording.Seconds, CompareWindow(Side));

    /// <param name="won">Whether <paramref name="side"/> won; null when the round has no winner (the demo ended in it).</param>
    public static StrategyRound? From(
        RoundReplay replay, RoundRef source, string map, Team side, BuyType? buy, bool? won, Func<ulong, string> nameOf)
    {
        if (won is not { } w || !replay.Players.Any(p => p.Team == side))
            return null;

        var recording = TacticRecording.FromReplay(replay, map, $"{source.DemoId}/{source.Round}", nameOf, side, WindowSeconds(side));
        if (recording.Roles.Count == 0)
            return null;

        var other = side == Team.Terrorist ? Team.CounterTerrorist : Team.Terrorist;
        var opponents = TacticRecording.FromReplay(replay, map, $"{source.DemoId}/{source.Round}", nameOf, other, WindowSeconds(side));

        var plant = replay.Bomb.FirstOrDefault(b => b.Action == BombAction.Planted);
        var planted = replay.Bomb.Any(b => b.Action == BombAction.Planted);
        return new StrategyRound(
            source,
            map,
            side,
            buy,
            w,
            replay.Reason,
            planted ? plant.Site : null,
            planted ? (plant.Tick - replay.FreezeEndTick) / (float)replay.TickRate : null,
            planted ? plant.Position : null,
            recording,
            Opponents: opponents.Roles.Count > 0 ? opponents : null,
            Deaths: DeathsOf(replay, WindowSeconds(side)));
    }

    private static List<StrategyDeath> DeathsOf(RoundReplay replay, float window)
    {
        var teams = replay.Players.ToDictionary(p => p.SteamId, p => p.Team);
        return replay.Kills
            .Select(k => (Kill: k, Seconds: (k.Tick - replay.FreezeEndTick) / (float)replay.TickRate))
            .Where(k => k.Seconds >= 0 && k.Seconds <= window && teams.ContainsKey(k.Kill.Victim))
            .Select(k => new StrategyDeath(k.Seconds, teams[k.Kill.Victim], k.Kill.Position))
            .ToList();
    }
}
