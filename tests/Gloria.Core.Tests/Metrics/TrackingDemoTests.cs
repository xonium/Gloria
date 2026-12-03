using Gloria.Core.Analysis;
using Gloria.Core.Tests.Fixtures;

namespace Gloria.Core.Tests.Metrics;

/// <summary>Checks the tracking measure on a real demo, where opponents strafe and guns recoil.</summary>
[Trait("Category", DemoFiles.Category)]
public class TrackingDemoTests
{
    [Fact]
    public async Task ManyDuelsHaveTracking_PartlyOnTarget_AndTrailingMoreOftenThanLeading()
    {
        var demo = await DemoFiles.ParseFirstOrSkipAsync();
        var analysis = new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken);
        var tracked = analysis.Encounters.Select(e => e.Metrics).Where(m => m.TrackingOnTarget is not null).ToList();

        // About half of the duels in the training demos have enough shooting at a moving opponent to score.
        Assert.InRange(tracked.Count, analysis.Encounters.Count / 5, analysis.Encounters.Count * 4 / 5);
        Assert.All(tracked, m => Assert.InRange(m.TrackingOnTarget!.Value, 0f, 1f));
        Assert.All(tracked, m => Assert.True(m.TrackingSeconds >= 0.25f));

        var seconds = tracked.Sum(m => m.TrackingSeconds!.Value);
        var share = tracked.Sum(m => m.TrackingSeconds!.Value * m.TrackingOnTarget!.Value) / seconds;
        Assert.InRange(share, 0.15f, 0.7f);

        var lags = tracked.Select(m => m.TrackingLag!.Value).Order().ToList();
        Assert.InRange(lags[lags.Count / 2], -3f, 0f);
    }
}
