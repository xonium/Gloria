using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Encounters;
using Gloria.Core.Highlights;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Data.Entities;
using Gloria.Data.Import;
using Gloria.Data.Queries;

namespace Gloria.Data.Tests;

public sealed class HighlightTests : IDisposable
{
    private const ulong Me = 76561198000000001;
    private const ulong A = 76561198000000011, B = 76561198000000012;
    private const int Rate = 64;

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>I (CT) kill A at tick 640 and B at 704.</summary>
    private static RoundReplay DoubleKill()
    {
        ReplayPlayer Player(ulong id, Team team) => new(
            id, team, [0], [0], [0], [0], [100], [ReplayFlags.Present | ReplayFlags.Alive], []);

        return new RoundReplay(Rate, 0, 0, 2000, 4, 1,
            [Player(Me, Team.CounterTerrorist), Player(A, Team.Terrorist), Player(B, Team.Terrorist)],
            [
                new ReplayKill(640, A, Me, "ak47", true, Vector3.Zero),
                new ReplayKill(704, B, Me, "ak47", false, Vector3.Zero),
            ],
            [],
            []);
    }

    /// <summary>A trace from tick 600 where the opponent's health drops by each of <paramref name="hits"/>.</summary>
    private static byte[] Trace(params (int Tick, int Damage)[] hits)
    {
        const int start = 600, count = 120;
        var health = new byte[count];
        var left = 100;
        for (var i = 0; i < count; i++)
        {
            foreach (var hit in hits.Where(h => h.Tick == start + i))
                left = Math.Max(0, left - hit.Damage);
            health[i] = (byte)left;
        }

        var zeros = new float[count];
        var scene = new TraceScene(Team.Terrorist, zeros, zeros, zeros, zeros, new byte[count],
            zeros, zeros, zeros, zeros, health, new bool[count], [], [],
            hits.Select(h => new TraceDamage(h.Tick, true, "ak47", h.Damage, 2)).ToList(), null);
        return TraceCodec.Encode(new EncounterTrace(start, Rate, zeros, zeros, zeros, zeros, zeros, [], null, null, scene));
    }

    private static EncounterRecord Encounter(ulong opponent, int round, int start, int end) => new()
    {
        PlayerSteamId = Me,
        OpponentSteamId = opponent,
        RoundNumber = round,
        StartTick = start,
        EndTick = end,
        FirstShotTick = start + 10,
        ApproachStartTick = start + 10,
        Outcome = EncounterOutcome.Kill,
        FirstShotHit = true,
        FirstShotWeapon = "ak47",
    };

    private static DemoRecord Demo(string hash, int day)
    {
        var demo = new DemoRecord
        {
            ContentHash = hash,
            FileName = $"{hash}.dem",
            FilePath = $@"C:\demos\{hash}.dem",
            MapName = "de_mirage",
            PlayedAt = DateTimeOffset.UnixEpoch.AddDays(day),
            ImportedAt = DateTimeOffset.UnixEpoch,
            TickRate = Rate,
            AnalysisVersionKey = "v",
        };
        demo.Players.Add(new DemoPlayerRecord { SteamId = Me, Name = "me" });
        demo.Players.Add(new DemoPlayerRecord { SteamId = A, Name = "a" });
        demo.Players.Add(new DemoPlayerRecord { SteamId = B, Name = "b" });
        demo.Rounds.Add(new RoundRecord { Number = 1, Replay = new RoundReplayRecord { Data = RoundReplayCodec.Encode(DoubleKill()) } });
        demo.Rounds.Add(new RoundRecord { Number = 2 });
        return demo;
    }

    [Fact]
    public async Task Highlights_RankAMultiFragByItsDamageAndListFlicks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = _db.CreateDbContext())
        {
            var demo = Demo("new", 2);
            // A: 90 damage, then a kill shot for 50 on 10 health left. B: one hit for 100.
            var duelA = Encounter(A, 1, 600, 640);
            duelA.Trace = Trace((610, 90), (640, 50));
            var duelB = Encounter(B, 1, 690, 704);
            duelB.Trace = Trace((704, 100));
            demo.Encounters.Add(duelA);
            demo.Encounters.Add(duelB);

            // A flick in round 2: 30° in 10 ticks, and one that took too long.
            var flick = Encounter(A, 2, 3000, 3040);
            (flick.PreAimErrorDegrees, flick.ApproachStartTick, flick.FirstShotTick, flick.Headshot) = (30f, 3000, 3010, true);
            var slow = Encounter(B, 2, 4000, 4100);
            (slow.PreAimErrorDegrees, slow.ApproachStartTick, slow.FirstShotTick) = (30f, 4000, 4060);
            demo.Encounters.Add(flick);
            demo.Encounters.Add(slow);
            db.Demos.Add(demo);
            db.Demos.Add(Demo("old", 1));
            await db.SaveChangesAsync(ct);
        }

        var readModel = new GloriaReadModel(_db, "v");
        var latest = await readModel.HighlightsAsync(Me, lastDemos: 1, ct);

        Assert.Equal([HighlightKind.MultiFrag, HighlightKind.Flick], latest.Select(h => h.Kind));
        var multi = latest[0];
        Assert.Equal((2, 1, 90 + 10 + 100), (multi.Score.Kills, multi.Score.Headshots, multi.Score.Damage));
        Assert.Equal((704 - 610) / (double)Rate, multi.Score.SpanSeconds, 6);
        Assert.Equal((610 - 2 * Rate, 704 + 96), (multi.ClipStartTick, multi.ClipEndTick));
        Assert.Equal((640, "me", @"C:\demos\new.dem"), (multi.FirstKillTick, multi.PlayerName, multi.DemoFile));

        var f = latest[1];
        Assert.Equal((30f, 10 / (double)Rate, 1), (f.Score.FlickDegrees, f.Score.FlickSeconds, f.Score.Headshots));
        Assert.Equal("a", f.OpponentName);
        Assert.NotNull(f.EncounterId);

        // The older demo has the double kill too, without traces: it spans the kills.
        var all = await readModel.HighlightsAsync(Me, null, ct);
        Assert.Equal(3, all.Count);
        var old = all.Single(h => h.DemoFile == @"C:\demos\old.dem");
        Assert.Equal((0, 1.0), (old.Score.Damage, old.Score.SpanSeconds));
    }
}
