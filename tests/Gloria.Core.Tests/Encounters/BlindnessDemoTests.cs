using Gloria.Core.Analysis;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Tests.Fixtures;

namespace Gloria.Core.Tests.Encounters;

/// <summary>Checks what the new measures read from a real demo, so a parser update that breaks them fails here.</summary>
[Trait("Category", DemoFiles.Category)]
public class BlindnessDemoTests
{
    [Fact]
    public async Task FlashesBlindPlayers_ForAFewSecondsAtMost()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        var blinds = demo.Events.OfType<PlayerBlindEvent>().ToList();
        var flashes = demo.Events.OfType<GrenadeEvent>().Count(g => g.Kind == GrenadeKind.Flash);

        Assert.NotEmpty(blinds);
        Assert.All(blinds, b => Assert.InRange(b.Seconds, 0.001f, 8f));
        // A flash blinds a few players at most, and many blind nobody.
        Assert.InRange(blinds.Count, 1, flashes * 10);
        Assert.Contains(blinds, b => b.Seconds > 1.5f);
    }

    [Fact]
    public async Task SomeDuelsAreFlashed_ButFew_AndHeadshotsAndHitGroupsAgreeWithTheScoreboard()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        var analysis = new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken);
        var flashed = analysis.Encounters.Count(e => Blindness.IsFlashed(e.Metrics.BlindSeconds));

        Assert.InRange(flashed, 1, analysis.Encounters.Count / 4);

        // The crosshair is usually within a body's height of the head when a flick begins.
        var heights = analysis.Encounters.Select(e => MathF.Abs(e.Metrics.PreAimHeight)).Order().ToList();
        Assert.InRange(heights[heights.Count / 2], 0f, 72f);

        // Gun kills by headshot can't outnumber the scoreboard's headshot kills.
        var stats = PlayerMatchStats.Compute(demo);
        foreach (var player in analysis.Encounters.GroupBy(e => e.Encounter.PlayerSteamId))
        {
            var headshots = player.Count(e => e.Metrics.Headshot == true);
            Assert.InRange(headshots, 0, stats[player.Key].HeadshotKills);
        }

        // More shots than hits for everyone, and somebody hit a head.
        Assert.All(analysis.HitGroups, h => Assert.InRange(h.Hits, 0, h.Shots));
        Assert.Contains(analysis.HitGroups, h => h.Head > 0);
        var shots = analysis.HitGroups.Sum(h => h.Shots);
        var hits = analysis.HitGroups.Sum(h => h.Hits);
        Assert.InRange(hits / (double)shots, 0.05, 0.6);
    }
}
