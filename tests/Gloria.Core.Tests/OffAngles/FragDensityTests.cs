using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Maps;
using Gloria.Core.OffAngles;
using Gloria.Core.Replays;

namespace Gloria.Core.Tests.OffAngles;

public class FragDensityTests
{
    private const ulong Me = 1;

    private static Frag At(float x, float y, float z = 0, int demo = 0, ulong killer = 100, Team side = Team.CounterTerrorist) =>
        new(demo, 1, 1000, killer, 999, side, "ak47", false, new Vector3(x, y, z), new Vector3(x + 500, y, z), null, false);

    /// <summary>40 kills in a cluster at the origin, by 40 players over 10 demos.</summary>
    private static IEnumerable<Frag> Crowd(float x = 0, float y = 0) =>
        Enumerable.Range(0, 40).Select(i => At(x + i % 5 * 20, y + i / 5 * 20, demo: 100 + i % 10, killer: (ulong)(200 + i)));

    [Fact]
    public void AKillInTheCrowdScoresLow_AndOneAwayFromItHigh()
    {
        var density = new FragDensity(Crowd().Append(At(3000, 3000, demo: 1, killer: Me)));

        var common = density.Score(At(40, 40, demo: 1, killer: Me));
        var rare = density.Score(At(3000, 3000, demo: 1, killer: Me));

        Assert.True(common.Rarity < 0.5, $"{common.Rarity}");
        Assert.True(rare.Rarity > 0.95, $"{rare.Rarity}");
        Assert.Equal(40, common.Nearby);
        Assert.Equal(0, rare.Nearby);
        Assert.True(common.LowConfidence);
    }

    [Fact]
    public void ThePlayersOwnKillsDontMakeTheirSpotCommon()
    {
        // The player used the same off angle in 30 demos; nobody else did.
        var mine = Enumerable.Range(0, 30).Select(d => At(3000, 3000, demo: d, killer: Me));
        var density = new FragDensity(Crowd().Concat(mine));

        var score = density.Score(At(3000, 3000, demo: 0, killer: Me));

        // As rare as a spot nobody ever killed from.
        Assert.Equal(0, score.Nearby);
        Assert.Equal(density.Score(At(-6000, -6000, demo: 0, killer: Me)).Rarity, score.Rarity);
        Assert.True(score.Rarity > density.Score(At(40, 40, demo: 0, killer: Me)).Rarity);
    }

    [Fact]
    public void KillsInTheScoredDemoDontCount()
    {
        // A crowd from one demo only: the scored kill is from that demo, so it stands alone.
        var oneDemo = Enumerable.Range(0, 20).Select(i => At(i * 10, 0, demo: 7, killer: (ulong)(300 + i)));
        var density = new FragDensity(Crowd(5000, 5000).Concat(oneDemo));

        Assert.Equal(0, density.Score(At(0, 0, demo: 7, killer: Me)).Nearby);
        Assert.Equal(20, density.Score(At(0, 0, demo: 8, killer: Me)).Nearby);
    }

    [Fact]
    public void ABoxAboveTheCrowdIsAnotherSpot()
    {
        var density = new FragDensity(Crowd());

        var floor = density.Score(At(40, 40, z: 0, demo: 1, killer: Me));
        var box = density.Score(At(40, 40, z: 300, demo: 1, killer: Me));

        Assert.True(box.Rarity > floor.Rarity);
        Assert.Equal(0, box.Nearby);
    }

    [Fact]
    public void SidesAreScoredApart()
    {
        var density = new FragDensity(Crowd());

        var t = density.Score(At(40, 40, demo: 1, killer: Me, side: Team.Terrorist));

        Assert.Equal(0, t.Nearby);
        Assert.Equal(1, t.Rarity);
        Assert.Equal(40, density.Count(Team.CounterTerrorist));
        Assert.Equal(0, density.Count(Team.Terrorist));
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(90f, 90f)]
    [InlineData(180f, 180f)]
    [InlineData(-90f, 90f)]
    [InlineData(350f, 10f)]
    public void TurnTo_IsTheAngleBetweenTheViewAndTheTarget(float yaw, float expected)
    {
        // The target lies along +X.
        Assert.Equal(expected, FragExtractor.TurnTo(yaw, Vector2.Zero, new Vector2(100, 0)), 3);
    }

    [Fact]
    public void Extractor_KeepsGunKillsOnTheOtherSide_WithTheKillersSpotAndTheVictimsView()
    {
        const ulong ct = 10, t = 20, t2 = 21;
        ReplayPlayer Player(ulong id, Team team, float x, float yaw, int diesAt) => new(
            id,
            team,
            [x, x, x, x],
            [0, 0, 0, 0],
            [5, 5, 5, 5],
            [yaw, yaw, yaw, yaw],
            [100, 100, 100, 100],
            Enumerable.Range(0, 4).Select(s => s < diesAt ? ReplayFlags.Present | ReplayFlags.Alive : ReplayFlags.Present).ToArray(),
            []);

        var replay = new RoundReplay(64, 1000, 1000, 1016, 4, 4,
        [
            Player(ct, Team.CounterTerrorist, 0, 0, 4),
            // Looks away from the CT (who is at −X from it).
            Player(t, Team.Terrorist, 1000, 0, 2),
            Player(t2, Team.Terrorist, 1200, 180, 3),
        ],
        [
            new ReplayKill(1008, t, ct, "m4a1_silencer", true, new Vector3(1000, 0, 5)),
            new ReplayKill(1012, t2, ct, "hegrenade", false, new Vector3(1200, 0, 5)),
            new ReplayKill(1013, ct, ct, "world", false, new Vector3(0, 0, 5)),
        ],
        [],
        [new ReplayBomb(1004, BombAction.Planted, t, new Vector3(), 'A', false)]);

        var frags = FragExtractor.From(replay, demo: 3, round: 7).ToList();

        var frag = Assert.Single(frags);
        Assert.Equal((3, 7, ct, t, Team.CounterTerrorist, "m4a1_silencer"), (frag.Demo, frag.Round, frag.Killer, frag.Victim, frag.Side, frag.Weapon));
        Assert.Equal(new Vector3(0, 0, 5), frag.KillerAt);
        Assert.Equal(180f, frag.VictimTurn!.Value, 3);
        Assert.True(frag.VictimLookingAway);
        Assert.True(frag.AfterPlant);
        Assert.Equal(1000f, frag.Distance, 3);
    }

    [Fact]
    public void Extractor_TakesTheVictimsViewASecondBeforeTheKill()
    {
        const ulong ct = 10, t = 20;
        // 80 samples of 4 ticks at 64 Hz: 5 s. The T looks away (+X, the CT is at −X) until 0.25 s before the
        // kill, then turns to face the CT.
        const int count = 80, killSample = 70;
        ReplayPlayer Player(ulong id, Team team, float x, Func<int, float> yaw) => new(
            id,
            team,
            Enumerable.Repeat(x, count).ToArray(),
            new float[count],
            new float[count],
            Enumerable.Range(0, count).Select(yaw).ToArray(),
            Enumerable.Repeat((byte)100, count).ToArray(),
            Enumerable.Range(0, count).Select(s => s <= killSample ? ReplayFlags.Present | ReplayFlags.Alive : ReplayFlags.Present).ToArray(),
            []);

        var replay = new RoundReplay(64, 1000, 1000, 1000 + 4 * count, 4, count,
            [Player(ct, Team.CounterTerrorist, 0, _ => 0), Player(t, Team.Terrorist, 1000, s => s >= killSample - 4 ? 180 : 0)],
            [new ReplayKill(1000 + 4 * killSample, t, ct, "ak47", false, new Vector3(1000, 0, 0))],
            [],
            []);

        var frag = Assert.Single(FragExtractor.From(replay, 1, 1));

        Assert.Equal(180f, frag.VictimTurn!.Value, 3);
    }

    [Fact]
    public void HeatGrid_PutsTheHottestCellUnderTheCrowd()
    {
        var map = new MapProjection("de_test", -2048, 2048, 4);
        var grid = HeatGrid.Build(Crowd().Select(f => new Vector2(f.KillerAt.X, f.KillerAt.Y)), map);

        var (px, py) = map.ToImage(Crowd().Average(f => f.KillerAt.X), Crowd().Average(f => f.KillerAt.Y));
        // Scaled to a percentile, so several cells reach 1; their centre is under the crowd's.
        var hot = Enumerable.Range(0, grid.Values.Length).Where(i => grid.Values[i] == 1f).ToList();
        Assert.InRange(hot.Average(i => i % grid.Cells + 0.5) - px / grid.CellSize, -1, 1);
        Assert.InRange(hot.Average(i => i / grid.Cells + 0.5) - py / grid.CellSize, -1, 1);
        Assert.Equal(1f, grid.Values.Max());
        Assert.Equal(0f, grid[0, 0]);
    }

    [Fact]
    public void HeatGrid_DrawsNoHeatOffTheMask_AndStillReachesOneOnIt()
    {
        var map = new MapProjection("de_test", -2048, 2048, 4);
        const int cells = 64;
        // Only the left half of the radar is map.
        var mask = Enumerable.Range(0, cells * cells).Select(i => i % cells < cells / 2 ? 1f : 0f).ToArray();
        // Kills right on the edge, at world x = 0 (the radar's middle).
        var points = Enumerable.Range(0, 30).Select(i => new Vector2(0, i * 10));

        var grid = HeatGrid.Build(points, map, cells, mask: mask);

        Assert.All(Enumerable.Range(0, cells * cells).Where(i => i % cells >= cells / 2), i => Assert.Equal(0f, grid.Values[i]));
        Assert.Equal(1f, grid.Values.Max());
    }
}
