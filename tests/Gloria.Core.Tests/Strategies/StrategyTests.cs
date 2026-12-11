using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Strategies;
using Gloria.Core.Tactics;

namespace Gloria.Core.Tests.Strategies;

public class StrategyTests
{
    private const float Length = 60;

    /// <summary>
    /// A T round: five players walk from the origin toward <paramref name="target"/> at 150 u/s, a little apart, and stop
    /// there. <paramref name="diesAt"/> kills player 0 at that second. <paramref name="smokes"/> are (second, spot) thrown
    /// by player 0.
    /// </summary>
    private static StrategyRound Round(
        int id, Vector3 target, bool won, float? diesAt = null, (float Seconds, Vector3 At)[]? smokes = null, float jitter = 0)
    {
        var samples = (int)(Length / TacticRecording.SampleSeconds) + 1;
        var roles = new List<TacticRole>();
        for (var r = 0; r < 5; r++)
        {
            float[] x = new float[samples], y = new float[samples], z = new float[samples];
            var offset = new Vector3(r * 60 + jitter * (id % 3), r * 40, 0);
            for (var i = 0; i < samples; i++)
            {
                var t = i * TacticRecording.SampleSeconds;
                if (r == 0 && diesAt is { } d && t > d)
                {
                    (x[i], y[i], z[i]) = (float.NaN, float.NaN, float.NaN);
                    continue;
                }

                var travelled = Math.Min(t * 150, target.Length());
                var p = offset + Vector3.Normalize(target) * travelled;
                (x[i], y[i], z[i]) = (p.X, p.Y, p.Z);
            }

            roles.Add(new TacticRole($"p{r}", (ulong)(id * 10 + r), Team.Terrorist, x, y, z));
        }

        var utility = (smokes ?? []).Select(s => new TacticUtility(0, GrenadeKind.Smoke, s.Seconds, s.At, Vector3.Zero, s.Seconds - 2)).ToList();
        var recording = new TacticRecording("de_test", $"{id}", Length, roles, utility);
        return new StrategyRound(new RoundRef(1, id), "de_test", Team.Terrorist, BuyType.Full, won, 0, null, null, null, recording);
    }

    private static readonly Vector3 SiteA = new(4000, 0, 0);
    private static readonly Vector3 SiteB = new(0, 4000, 0);

    [Theory]
    [InlineData(1, 800, BuyType.Pistol)]
    [InlineData(13, 900, BuyType.Pistol)]
    [InlineData(2, 900, BuyType.Eco)]
    [InlineData(5, 2500, BuyType.Force)]
    [InlineData(5, 4800, BuyType.Full)]
    [InlineData(1, 4000, BuyType.Full)]
    public void BuyType_ByRoundAndEquipment(int round, double average, BuyType expected) =>
        Assert.Equal(expected, BuyTypes.Classify(round, average));

    [Fact]
    public void Distance_SameRoundIsZero_OtherSiteIsFar()
    {
        var a = Round(1, SiteA, true);

        Assert.Equal(0, StrategyDistance.Between(a, a), 6);
        Assert.True(StrategyDistance.Between(a, Round(2, SiteB, true)) > 50);
    }

    [Fact]
    public void Distance_IgnoresAnEarlyDeath()
    {
        // Dying says how the round went, not what was planned: the same walk with a death early on stays the same play.
        var alive = Round(1, SiteA, true);
        var died = Round(2, SiteA, false, diesAt: 10);

        Assert.True(StrategyDistance.Between(alive, died) < 5);
    }

    [Fact]
    public void Clusterer_SeparatesTwoExecutes_AndLeavesTheOddOneOut()
    {
        var rounds = Enumerable.Range(0, 6).Select(i => Round(i, SiteA, i % 2 == 0, jitter: 20))
            .Concat(Enumerable.Range(6, 6).Select(i => Round(i, SiteB, i % 3 == 0, jitter: 20)))
            .Append(Round(99, new Vector3(-3000, -3000, 0), true))
            .ToList();

        var clusters = StrategyClusterer.Cluster(StrategyDistance.Matrix(rounds));

        Assert.Equal(2, clusters.Count);
        Assert.Contains(clusters, c => c.Members.Order().SequenceEqual(Enumerable.Range(0, 6)));
        Assert.Contains(clusters, c => c.Members.Order().SequenceEqual(Enumerable.Range(6, 6)));
    }

    [Fact]
    public void Synthesizer_KeepsTheSmokeMostWinnersThrew_AndDropsAOneOff()
    {
        var smoke = new Vector3(3000, 500, 0);
        var stray = new Vector3(-2000, 2000, 0);
        var rounds = new List<StrategyRound>
        {
            Round(1, SiteA, true, smokes: [(10, smoke)]),
            Round(2, SiteA, true, smokes: [(11, smoke + new Vector3(40, 0, 0))]),
            Round(3, SiteA, true, smokes: [(12, smoke), (20, stray)]),
            Round(4, SiteA, false),
        };

        var plan = PlanSynthesizer.Synthesize(rounds, 0, "plan");

        var planned = Assert.Single(plan.Recording.Utility);
        Assert.Equal(GrenadeKind.Smoke, planned.Kind);
        Assert.Equal(11, planned.Seconds, 3);
        Assert.True(Vector3.Distance(planned.Position, smoke) < 50);
        Assert.NotNull(planned.Origin);
    }

    [Fact]
    public void Synthesizer_PicksPathsThatLasted()
    {
        // Two of the winners lost their player 0 early; the plan's player 0 must still walk the whole way.
        var rounds = new List<StrategyRound>
        {
            Round(1, SiteA, true, diesAt: 5),
            Round(2, SiteA, true, diesAt: 6),
            Round(3, SiteA, true),
        };

        var plan = PlanSynthesizer.Synthesize(rounds, 0, "plan");

        Assert.All(plan.Recording.Roles, r => Assert.True(r.LastAlive >= 50));
    }

    [Fact]
    public void Stats_PullFewRoundsTowardTheBaseline()
    {
        var rounds = Enumerable.Range(0, 3).Select(i => Round(i, SiteA, true) with { ExpectedWin = 0.5 }).ToList();

        var stats = StrategyStats.Of(rounds, baseline: 0.5);

        Assert.Equal(1, stats.WinRate, 6);
        Assert.Equal((3 + 5 * 0.5) / 8, stats.SmoothedWinRate, 6);
        Assert.Equal(0.5, stats.Expected!.Value, 6);
        Assert.Equal(0.5 * 3 / 8, stats.WinProbabilityAdded!.Value, 6);
        Assert.True(stats.LowData);
    }

    [Fact]
    public void Stats_WithoutAModel_RankBySmoothedWinRate()
    {
        var stats = StrategyStats.Of([Round(1, SiteA, true), Round(2, SiteA, false)], baseline: 0.5);

        Assert.Null(stats.WinProbabilityAdded);
        Assert.Equal(stats.SmoothedWinRate - 0.5, stats.Rank, 6);
    }

    [Fact]
    public void PlanReplay_PlaysThePlan()
    {
        var round = Round(1, SiteA, true, diesAt: 30, smokes: [(10, new Vector3(3000, 500, 0))]);
        var plan = new StrategyPlan(round.Recording, 'A', 40, SiteA);

        var replay = PlanReplay.From(plan);

        Assert.Equal(5, replay.Players.Count);
        var at20 = (int)replay.SampleOf(20 * PlanReplay.TickRate);
        var walker = replay.Players[1];
        Assert.True(walker.Has(at20, ReplayFlags.Alive));
        Assert.Equal(round.Recording.Roles[1].At(20)!.Value.X, walker.X[at20], 1);
        Assert.False(replay.Players[0].Has((int)replay.SampleOf(40 * PlanReplay.TickRate), ReplayFlags.Alive));

        var smoke = Assert.Single(replay.Utility);
        Assert.Equal(10 * PlanReplay.TickRate, smoke.StartTick);
        Assert.Equal(8 * PlanReplay.TickRate, smoke.ThrowTick);
        Assert.Equal(BombAction.Planted, Assert.Single(replay.Bomb).Action);
        Assert.Equal("Player 1", PlanReplay.Names(plan with { Recording = PlanSynthesizer.Synthesize([round], 0, "x").Recording })[1]);
    }

    [Fact]
    public void Miner_NamesAndRanksStrategies()
    {
        var rounds = Enumerable.Range(0, 6).Select(i => Round(i, SiteA, i < 5) with { PlantSite = 'A', PlantSeconds = 30, PlantPosition = SiteA })
            .Concat(Enumerable.Range(6, 6).Select(i => Round(i, SiteB, i < 8) with { PlantSite = 'B', PlantSeconds = 50, PlantPosition = SiteB }))
            .ToList();

        var book = StrategyMiner.Mine("de_test", Team.Terrorist, BuyType.Full, rounds, new SiteCenters(SiteA, SiteB));

        Assert.Equal(2, book.Strategies.Count);
        Assert.Equal("A execute · fast", book.Strategies[0].Name);
        Assert.Equal("B execute · default", book.Strategies[1].Name);
        Assert.Equal(0, book.Unclustered);
    }

    [Fact]
    public void SiteCenters_AreTheMedianPlants()
    {
        var sites = SiteCenters.From([('A', new Vector3(0, 0, 0)), ('A', new Vector3(100, 0, 0)), ('A', new Vector3(1000, 0, 0)), ('B', SiteB)]);

        Assert.Equal(new Vector3(100, 0, 0), sites.A);
        Assert.Equal('B', sites.Near(SiteB + new Vector3(50, 0, 0), 500));
        Assert.Null(sites.Near(new Vector3(-5000, -5000, 0), 500));
    }
}
