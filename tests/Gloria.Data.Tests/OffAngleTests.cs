using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Data.Entities;
using Gloria.Data.Import;
using Gloria.Data.Queries;

namespace Gloria.Data.Tests;

public sealed class OffAngleTests : IDisposable
{
    private const ulong Me = 76561198000000001;
    private const ulong Victim = 76561198000000009;

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>A round where <paramref name="killer"/> (CT) kills the victim (T) from <paramref name="x"/>, 0.</summary>
    private static RoundReplay Round(ulong killer, float x)
    {
        ReplayPlayer Player(ulong id, Team team, float px) => new(
            id, team, [px, px], [0, 0], [0, 0], [0, 0], [100, 100],
            [ReplayFlags.Present | ReplayFlags.Alive, ReplayFlags.Present | ReplayFlags.Alive], []);

        return new RoundReplay(64, 1000, 1000, 1008, 4, 2,
            [Player(killer, Team.CounterTerrorist, x), Player(Victim, Team.Terrorist, x + 800)],
            [new ReplayKill(1004, Victim, killer, "ak47", false, new Vector3(x + 800, 0, 0))],
            [],
            []);
    }

    private static DemoRecord Demo(string hash, string map, int day, params (ulong Killer, float X)[] rounds)
    {
        var demo = new DemoRecord
        {
            ContentHash = hash,
            FileName = $"{hash}.dem",
            MapName = map,
            PlayedAt = DateTimeOffset.UnixEpoch.AddDays(day),
            ImportedAt = DateTimeOffset.UnixEpoch,
            AnalysisVersionKey = "v",
        };
        foreach (var killer in rounds.Select(r => r.Killer).Append(Victim).Distinct())
            demo.Players.Add(new DemoPlayerRecord { SteamId = killer, Name = killer == Me ? "me" : $"p{killer % 100}" });
        for (var i = 0; i < rounds.Length; i++)
        {
            demo.Rounds.Add(new RoundRecord
            {
                Number = i + 1,
                Replay = new RoundReplayRecord { Data = RoundReplayCodec.Encode(Round(rounds[i].Killer, rounds[i].X)) },
            });
        }

        return demo;
    }

    [Fact]
    public async Task OffAngles_ScoresThePlayersKillsAgainstEveryKillOnTheMap()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = _db.CreateDbContext())
        {
            // Other players kill from x = 0 in two demos; I kill from there once and from 5000 once.
            db.Demos.Add(Demo("a", "de_mirage", 1, (11, 0), (12, 10), (13, 20)));
            db.Demos.Add(Demo("b", "de_mirage", 2, (14, 0), (15, 10)));
            db.Demos.Add(Demo("mine", "de_mirage", 3, (Me, 5), (Me, 5000)));
            // Another map, and a demo without replays.
            db.Demos.Add(Demo("c", "de_inferno", 4, (Me, 0)));
            var old = Demo("old", "de_mirage", 0);
            old.Players.Add(new DemoPlayerRecord { SteamId = Me, Name = "me" });
            old.Rounds.Add(new RoundRecord { Number = 1 });
            db.Demos.Add(old);
            await db.SaveChangesAsync(ct);
        }

        var readModel = new GloriaReadModel(_db, "v");
        var maps = await readModel.OffAngleMapsAsync(Me, ct);
        var data = await readModel.OffAnglesAsync(Me, "de_mirage", ct);

        Assert.Equal([("de_mirage", 4, 2), ("de_inferno", 1, 1)], maps.Select(m => (m.Map, m.Demos, m.PlayerDemos)));
        Assert.Equal((3, 1), (data.DemosWithReplays, data.DemosWithoutReplays));
        Assert.Equal(7, data.Density.Count(Team.CounterTerrorist));
        Assert.Equal("me", data.Names[Me]);

        // Newest first; the old one has nothing to score.
        Assert.Equal([false, true], data.Matches.Select(m => m.HasReplay).Reverse());
        var mine = data.Matches[0];
        Assert.Equal(2, mine.Frags.Count);
        var (common, rare) = (mine.Frags[0], mine.Frags[1]);
        Assert.Equal(5, common.Nearby);
        Assert.Equal(0, rare.Nearby);
        Assert.True(rare.Rarity > common.Rarity);
        Assert.Equal(1, mine.RareFrags);
        Assert.Equal((2, 2), mine.LookingAway);
        Assert.Empty(data.Matches[1].Frags);
        Assert.Null(data.Matches[1].Score);

        // The second call comes from the cache and says the same.
        var again = await readModel.OffAnglesAsync(Me, "de_mirage", ct);
        Assert.Equal(mine.Frags, again.Matches[0].Frags);
    }
}
