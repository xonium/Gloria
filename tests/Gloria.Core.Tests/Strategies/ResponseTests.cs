using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Strategies;
using Gloria.Core.Tactics;

namespace Gloria.Core.Tests.Strategies;

public class ResponseTests
{
    private const float Length = 60;
    private static readonly Vector3 SiteA = new(4000, 0, 0);
    private static readonly Vector3 SiteB = new(0, 4000, 0);
    private static readonly Vector3 Spawn = new(2000, 2000, 0);
    private static readonly SiteCenters Sites = new(SiteA, SiteB);

    /// <summary>A role walking straight between the waypoints (second, spot), standing still after the last.</summary>
    private static TacticRole Path(string name, Team team, params (float Seconds, Vector3 At)[] waypoints)
    {
        var samples = (int)(Length / TacticRecording.SampleSeconds) + 1;
        float[] x = new float[samples], y = new float[samples], z = new float[samples];
        for (var i = 0; i < samples; i++)
        {
            var t = i * TacticRecording.SampleSeconds;
            var next = Array.FindIndex(waypoints, w => w.Seconds >= t);
            Vector3 p;
            if (next <= 0)
            {
                p = next == 0 ? waypoints[0].At : waypoints[^1].At;
            }
            else
            {
                var (t0, a) = waypoints[next - 1];
                var (t1, b) = waypoints[next];
                p = Vector3.Lerp(a, b, (t - t0) / (t1 - t0));
            }

            (x[i], y[i], z[i]) = (p.X, p.Y, p.Z);
        }

        return new TacticRole(name, 0, team, x, y, z);
    }

    private static TacticRole Rotator() => Path("ct", Team.CounterTerrorist, (0, Spawn), (8, SiteB), (30, SiteB), (45, SiteA));

    private static TacticRecording Cts(bool rotates) => new("de_test", "ct", Length,
    [
        rotates ? Rotator() : Path("ct", Team.CounterTerrorist, (0, Spawn), (8, SiteB)),
        Path("ct", Team.CounterTerrorist, (0, Spawn), (8, SiteA)),
        Path("ct", Team.CounterTerrorist, (0, Spawn), (8, SiteA + new Vector3(0, 200, 0))),
        Path("ct", Team.CounterTerrorist, (0, Spawn)),
        Path("ct", Team.CounterTerrorist, (0, Spawn + new Vector3(100, 0, 0))),
    ], []);

    /// <summary>A T round walking to A, whose CTs rotate from B to A when <paramref name="rotates"/>.</summary>
    private static StrategyRound Round(int id, bool won, bool rotates)
    {
        var start = new Vector3(6000, 6000, 0);
        var roles = Enumerable.Range(0, 5)
            .Select(r => Path("t", Team.Terrorist, (0, start + new Vector3(r * 50, 0, 0)), (40, SiteA + new Vector3(r * 50, 0, 0))))
            .ToList();
        var recording = new TacticRecording("de_test", $"{id}", Length, roles, []);
        return new StrategyRound(new RoundRef(1, id), "de_test", Team.Terrorist, BuyType.Full, won, 1, 'A', 40, SiteA, recording,
            Opponents: Cts(rotates));
    }

    [Fact]
    public void Rotation_IsLeavingOneSiteAndStayingAtTheOther()
    {
        var rotations = RotationFinder.Of(new TacticRecording("de_test", "ct", Length, [Rotator()], []), Sites);

        var rotation = Assert.Single(rotations);
        Assert.Equal(('B', 'A'), (rotation.From, rotation.To));
        // 5,657 units in 15 s: about 2.9 s to get 1,100 units off B, and the same to get within 1,100 of A.
        Assert.InRange(rotation.Left, 32f, 34f);
        Assert.InRange(rotation.Arrived, 41.5f, 43f);
    }

    [Fact]
    public void Rotation_IgnoresTheWalkOutOfASpawnNearASite()
    {
        var role = Path("ct", Team.CounterTerrorist, (0, SiteA), (10, SiteB));

        Assert.Empty(RotationFinder.Of(new TacticRecording("de_test", "ct", Length, [role], []), Sites));
        Assert.Equal('B', Assert.Single(RotationFinder.Visits(role, Sites)).Site);
    }

    [Fact]
    public void Response_IsWhatTheOtherSideMostOftenDid_WithHowOftenTheyRotated()
    {
        StrategyRound[] rounds = [Round(1, true, true), Round(2, false, true), Round(3, true, true), Round(4, true, false)];
        var plan = PlanSynthesizer.Synthesize(rounds, 0, "A execute");

        var response = ResponseSynthesizer.Of(rounds, plan, Team.Terrorist, Sites);

        Assert.NotNull(response);
        Assert.Equal(Team.CounterTerrorist, response.Side);
        Assert.Equal(["CT 1", "CT 2", "CT 3", "CT 4", "CT 5"], response.Plan.Recording.Roles.Select(r => r.Name));
        Assert.StartsWith("2 A · 2 mid · 1 B", response.Setup);
        // The typical CTs rotate one player, as three of the four rounds did.
        var rotation = Assert.Single(response.Rotations);
        Assert.Equal(('B', 'A'), (rotation.From, rotation.To));
        Assert.Equal('B', response.Starts[rotation.Role]);
        Assert.Equal(new RotationStats('A', 4, 3, 2, 1, 32.75f, 1), response.Stats with { MedianLeft = MathF.Round(response.Stats.MedianLeft!.Value * 4) / 4 });
    }

    [Fact]
    public void PlanReplay_ShowsTheResponseBesideThePlan()
    {
        StrategyRound[] rounds = [Round(1, true, true), Round(2, true, true)];
        var plan = PlanSynthesizer.Synthesize(rounds, 0, "A execute");
        var response = ResponseSynthesizer.Of(rounds, plan, Team.Terrorist, Sites)!;

        var replay = PlanReplay.From(plan, response.Plan.Recording);
        var names = PlanReplay.Names(plan, response.Plan.Recording);

        Assert.Equal(10, replay.Players.Count);
        Assert.Equal(5, replay.Players.Count(p => p.Team == Team.CounterTerrorist));
        Assert.All(replay.Players.Where(p => p.Team == Team.CounterTerrorist), p => Assert.True(p.SteamId > PlanReplay.OpponentIds));
        Assert.Equal("CT 1", names[PlanReplay.OpponentIds + 1]);
        Assert.Equal("Player 1", names[1]);
    }

    [Fact]
    public void Nicknames_FollowTheStrategyHoldingMostOfTheirRounds()
    {
        IReadOnlyCollection<string>[] strategies = [["a", "b", "c", "d"], ["e", "f", "g"]];
        StrategyNickname x = new("Banana rush", ["a", "b", "c"]);
        StrategyNickname y = new("Mid split", ["e", "f", "lost1", "lost2"]);
        StrategyNickname z = new("Smaller", ["a", "b"]);
        StrategyNickname gone = new("Gone", ["q", "r"]);

        var names = StrategyNicknames.Match(strategies, [z, gone, y, x]);

        // x and z both have all their rounds in the first strategy; x overlaps it more, so it wins and z waits.
        Assert.Equal([x, y], names);
    }
}
