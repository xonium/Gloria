using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Tests.Fixtures;

namespace Gloria.Core.Tests.Replays;

/// <summary>Checks the grenade and bomb events the round replay is built from, on a real demo.</summary>
[Trait("Category", DemoFiles.Category)]
public class RoundReplayDemoTests
{
    // The game's round end reasons (CS2's RoundEndReason, as in the round_end event).
    private const int TargetBombed = 1;
    private const int BombDefused = 7;

    [Fact]
    public async Task EveryRound_HasTenPlayers_AndFiveASide()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        foreach (var round in demo.Rounds)
        {
            var replay = RoundReplayBuilder.Build(demo, round);
            Assert.Equal(10, replay.Players.Count);
            Assert.Equal(5, replay.Players.Count(p => p.Team == Team.CounterTerrorist));
            Assert.True(replay.SampleCount * replay.SampleInterval >= round.EndTick - round.StartTick);
        }
    }

    [Fact]
    public async Task Smokes_LastAboutTwentySeconds()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        var replays = demo.Rounds.Select(r => RoundReplayBuilder.Build(demo, r)).ToList();
        var smokes = replays.SelectMany(r => r.Utility.Where(u => u.Kind == GrenadeKind.Smoke).Select(u => (r, u))).ToList();
        var fires = replays.SelectMany(r => r.Utility.Where(u => u.Kind == GrenadeKind.Fire)).ToList();

        // A smoke can be cut short by an HE, or by the round's end, so look at the typical one.
        var seconds = smokes.Select(s => (s.u.EndTick - s.u.StartTick) / (double)demo.TickRate).Order().ToList();
        var output = TestContext.Current.TestOutputHelper!;
        output.WriteLine($"{smokes.Count} smokes, median {seconds[seconds.Count / 2]:0.0} s; {fires.Count} fires, {fires.Count(f => f.Thrower is not null)} with a thrower");
        foreach (var kind in Enum.GetValues<GrenadeKind>())
            output.WriteLine($"{kind}: {replays.Sum(r => r.Utility.Count(u => u.Kind == kind))}");

        Assert.True(smokes.Count >= 10, $"Only {smokes.Count} smokes.");
        Assert.InRange(seconds[seconds.Count / 2], 17, 23);
        Assert.All(smokes, s => Assert.NotNull(s.u.Thrower));
        Assert.True(fires.Count == 0 || fires.Count(f => f.Thrower is not null) >= 0.8 * fires.Count);
    }

    [Fact]
    public async Task BombRounds_HaveAPlant_AndTheTsCarryTheBomb()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        var reasons = demo.Events.OfType<RoundEndEvent>().ToDictionary(e => e.Tick, e => e.Reason);
        var output = TestContext.Current.TestOutputHelper!;
        var carried = 0;

        foreach (var round in demo.Rounds)
        {
            var replay = RoundReplayBuilder.Build(demo, round);
            var reason = reasons.GetValueOrDefault(round.EndTick, -1);
            var planted = replay.Bomb.FirstOrDefault(b => b.Action == BombAction.Planted);
            output.WriteLine($"round {round.Number}: reason {reason}, {string.Join(", ", replay.Bomb.Select(b => $"{b.Action}{b.Site}"))}");

            if (reason is TargetBombed or BombDefused)
            {
                Assert.Equal(BombAction.Planted, planted.Action);
                Assert.NotNull(planted.Position);
                Assert.NotNull(planted.Site);
            }

            var freezeEnd = (int)replay.SampleOf(round.FreezeEndTick);
            var carriers = replay.Players.Where(p => p.Has(freezeEnd, ReplayFlags.HasBomb)).ToList();
            Assert.True(carriers.Count <= 1);
            if (carriers is [var carrier])
            {
                Assert.Equal(Team.Terrorist, carrier.Team);
                carried++;
            }
        }

        Assert.True(carried >= demo.Rounds.Count - 2, $"Only {carried} of {demo.Rounds.Count} rounds have a bomb carrier at freeze end.");
    }
}
