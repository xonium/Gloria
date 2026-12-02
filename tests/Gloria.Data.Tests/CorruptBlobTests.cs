using Gloria.Core.Encounters;
using Gloria.Data.Entities;
using Gloria.Data.Queries;

namespace Gloria.Data.Tests;

/// <summary>A stored trace or replay that can't be decoded is shown as missing; the page still loads.</summary>
public sealed class CorruptBlobTests : IDisposable
{
    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ADamagedTraceOrReplay_ReadsAsNone()
    {
        var ct = TestContext.Current.CancellationToken;
        var demo = new DemoRecord { ContentHash = "aa", FileName = "aa.dem", MapName = "de_mirage", ImportedAt = DateTimeOffset.UnixEpoch, AnalysisVersionKey = "v" };
        demo.Players.Add(new DemoPlayerRecord { SteamId = 1, Name = "one" });
        // The right format byte, then nothing a decoder can use.
        demo.Rounds.Add(new RoundRecord { Number = 1, Replay = new RoundReplayRecord { Data = [1, 0xFF, 0x00, 0xFF, 0x12] } });
        demo.Encounters.Add(new EncounterRecord
        {
            PlayerSteamId = 1,
            OpponentSteamId = 2,
            RoundNumber = 1,
            Outcome = EncounterOutcome.Kill,
            FirstShotWeapon = "ak47",
            OpponentWeapon = "m4a1",
            ClassifierSource = "rules",
            Trace = [3, 0x01, 0x02],
        });
        await using (var db = _db.CreateDbContext())
        {
            db.Demos.Add(demo);
            await db.SaveChangesAsync(ct);
        }

        var readModel = new GloriaReadModel(_db, "v");
        var encounter = await readModel.EncounterDetailAsync(demo.Encounters[0].Id, ct);
        var replay = await readModel.RoundReplayAsync(demo.Id, 1, ct);

        Assert.NotNull(encounter);
        Assert.Null(encounter.Trace);
        Assert.NotNull(replay);
        Assert.Null(replay.Replay);
    }
}
