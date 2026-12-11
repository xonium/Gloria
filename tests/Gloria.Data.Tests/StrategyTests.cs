using System.Numerics;
using Gloria.Core.Classification;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Strategies;
using Gloria.Core.Tests.Fixtures;
using Gloria.Data.Entities;
using Gloria.Data.Import;
using Gloria.Data.Queries;
using Microsoft.EntityFrameworkCore;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Data.Tests;

public sealed class StrategyTests : IDisposable
{
    private static readonly Vector3 SiteA = new(4000, 0, 0);
    private static readonly Vector3 SiteB = new(0, 4000, 0);

    private readonly TestDatabase _db = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"gloria-strategy-{Guid.NewGuid():N}.dem");

    public StrategyTests() => File.WriteAllText(_file, "not a real demo; the parser is a stand-in");

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_file);
    }

    [Fact]
    public async Task Import_StoresEachTeamsBuyAndTheRoundEndReason()
    {
        var ct = TestContext.Current.CancellationToken;
        var parsed = new SyntheticDemoBuilder()
            .Player(A, Team.Terrorist, Vector3.Zero)
            .Player(B, Team.CounterTerrorist, new Vector3(1000, 0, 0))
            .Round(0, 64, 3000, Team.Terrorist, RoundEndReasons.CounterTerroristsEliminated)
            .Event(new PlayerEconomyEvent(700, A, Team.Terrorist, 4700, 300, 100, true, false))
            .Event(new PlayerEconomyEvent(700, B, Team.CounterTerrorist, 900, 0, 100, false, true))
            .Build(3000);

        var result = await new DemoImporter(_db, new StubParser(parsed), new RuleBasedAimClassifier()).ImportAsync(_file, cancellationToken: ct);

        Assert.Equal(ImportStage.Done, result.Outcome);
        await using var db = _db.CreateDbContext();
        var round = await db.Rounds.Include(r => r.Replay).SingleAsync(ct);
        Assert.Equal(RoundEndReasons.CounterTerroristsEliminated, round.Reason);
        Assert.Equal((4700, BuyType.Full), (round.TEquipment, round.TBuy));
        Assert.Equal((900, BuyType.Pistol), (round.CtEquipment, round.CtBuy));
        var replay = RoundReplayCodec.Decode(round.Replay!.Data)!;
        Assert.Equal(RoundEndReasons.CounterTerroristsEliminated, replay.Reason);
        Assert.Equal(new ReplayEconomy(B, 900, 0, 100, false, true), replay.EconomyOf(B));
    }

    [Fact]
    public async Task Strategies_GroupTheMapsRounds_AndRateThemAgainstTheModel()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = _db.CreateDbContext())
        {
            // Six A executes (five won) and six B executes (two won), over two demos, plus a round on another map.
            db.Demos.Add(Demo("a", "de_test", Enumerable.Range(0, 6).Select(i => (SiteA, i < 5)).ToArray()));
            db.Demos.Add(Demo("b", "de_test", Enumerable.Range(0, 6).Select(i => (SiteB, i < 2)).ToArray()));
            db.Demos.Add(Demo("c", "de_other", (SiteA, true)));
            await db.SaveChangesAsync(ct);
        }

        var readModel = new GloriaReadModel(_db, "v");
        var maps = await readModel.StrategyMapsAsync(ct);
        var result = await readModel.StrategiesAsync("de_test", Team.Terrorist, BuyType.Full, new Even(), ct);
        var corpus = await readModel.WinCorpusAsync(ct);

        Assert.Equal([("de_test", 2, 12, 12), ("de_other", 1, 1, 1)], maps.Select(m => (m.Map, m.Demos, m.Rounds, m.RoundsWithEconomy)));
        Assert.True(result.HasModel);
        Assert.Equal(12, result.Book.Rounds.Count);
        Assert.Equal(["A execute · default", "B execute · default"], result.Book.Strategies.Select(s => s.Name));
        var best = result.Book.Strategies[0];
        Assert.Equal((6, 5), (best.Stats.Rounds, best.Stats.Wins));
        Assert.Equal(0.5, best.Stats.Expected!.Value, 6);
        Assert.True(best.Stats.WinProbabilityAdded > 0);
        Assert.Equal(2, result.PlayedAt.Count);
        Assert.Equal('A', best.Plan.PlantSite);
        // The CTs stood still: their response is there, with no rotation. Rounds are keyed by content hash.
        Assert.Equal(Team.CounterTerrorist, best.Response!.Side);
        Assert.Empty(best.Response.Rotations);
        Assert.Equal(6, best.Response.Stats.Rounds);
        Assert.StartsWith("a:", result.KeyOf(best.Rounds[0].Source));

        Assert.Equal(13, corpus.Rounds.Count);
        Assert.NotNull(corpus.Sites["de_test"].A);
        Assert.NotNull(corpus.Sites["de_test"].B);
        Assert.All(corpus.Rounds, r => Assert.True(r.HasEconomy));
    }

    /// <summary>A demo whose rounds have five Ts walk to a site and plant there at 40 s, five CTs standing still.</summary>
    private static DemoRecord Demo(string hash, string map, params (Vector3 Site, bool TWon)[] rounds)
    {
        var demo = new DemoRecord
        {
            ContentHash = hash,
            FileName = $"{hash}.dem",
            MapName = map,
            PlayedAt = DateTimeOffset.UnixEpoch,
            ImportedAt = DateTimeOffset.UnixEpoch,
            AnalysisVersionKey = "v",
        };
        for (var i = 0; i < rounds.Length; i++)
        {
            var (site, won) = rounds[i];
            demo.Rounds.Add(new RoundRecord
            {
                Number = i + 2,
                Winner = won ? Team.Terrorist : Team.CounterTerrorist,
                TBuy = BuyType.Full,
                CtBuy = BuyType.Full,
                Replay = new RoundReplayRecord { Data = RoundReplayCodec.Encode(Replay(site, won)) },
            });
        }

        return demo;
    }

    private static RoundReplay Replay(Vector3 site, bool tWon)
    {
        const int rate = 64, interval = 4, seconds = 60;
        const int count = seconds * rate / interval + 1;
        var players = new List<ReplayPlayer>();
        for (var p = 0; p < 10; p++)
        {
            var team = p < 5 ? Team.Terrorist : Team.CounterTerrorist;
            float[] x = new float[count], y = new float[count], z = new float[count];
            for (var s = 0; s < count; s++)
            {
                var t = s * interval / (float)rate;
                var at = team == Team.Terrorist
                    ? new Vector3(p * 50, p * 30, 0) + Vector3.Normalize(site) * Math.Min(t * 150, site.Length())
                    : new Vector3(3000, 3000, 0) + new Vector3(p * 40, 0, 0);
                (x[s], y[s], z[s]) = (at.X, at.Y, at.Z);
            }

            players.Add(new ReplayPlayer((ulong)(p + 1), team, x, y, z, new float[count],
                Enumerable.Repeat((byte)100, count).ToArray(),
                Enumerable.Repeat(ReplayFlags.Present | ReplayFlags.Alive, count).ToArray(), []));
        }

        var siteLetter = site == SiteA ? 'A' : 'B';
        return new RoundReplay(rate, 0, 0, (count - 1) * interval, interval, count, players, [], [],
            [new ReplayBomb(40 * rate, BombAction.Planted, 1, site, siteLetter, false)])
        {
            Reason = tWon ? RoundEndReasons.TargetBombed : RoundEndReasons.BombDefused,
            Economy = players.Select(p => new ReplayEconomy(p.SteamId, 4500, 1000, 100, true, p.Team == Team.CounterTerrorist)).ToList(),
        };
    }

    /// <summary>Gives every moment an even chance.</summary>
    [Fact]
    public void Nicknames_AreKeptPerMapAndSide_AndReplacedOnRename()
    {
        var store = new StrategyNicknameStore(new AppSettings(_db));

        store.Set("de_mirage", Team.Terrorist, null, "Banana rush", ["h1:3", "h1:4", "h1:4"]);
        store.Set("de_mirage", Team.CounterTerrorist, null, "Stack A", ["h1:5"]);
        store.Set("de_mirage", Team.Terrorist, "Banana rush", " Palace split ", ["h1:3"]);

        var t = Assert.Single(store.For("DE_MIRAGE", Team.Terrorist));
        Assert.Equal("Palace split", t.Name);
        Assert.Equal(["h1:3"], t.Rounds);
        Assert.Equal("Stack A", Assert.Single(store.For("de_mirage", Team.CounterTerrorist)).Name);

        store.Set("de_mirage", Team.Terrorist, "Palace split", null, []);
        Assert.Empty(store.For("de_mirage", Team.Terrorist));
    }

    private sealed class Even : IWinProbability
    {
        public IReadOnlyList<double> TerroristWin(IReadOnlyList<float[]> features) => features.Select(_ => 0.5).ToList();
    }

    private sealed class StubParser(ParsedDemo parsed) : IDemoParser
    {
        public int Version => 1;

        public Task<ParsedDemo> ParseAsync(Stream demo, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(parsed);
    }
}
