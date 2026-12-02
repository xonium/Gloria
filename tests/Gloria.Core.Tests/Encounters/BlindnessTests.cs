using Gloria.Core.Analysis;
using Gloria.Core.Encounters;
using Gloria.Core.Tests.Fixtures;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Encounters;

public class BlindnessTests
{
    [Fact]
    public void SecondsFrom_IsTheBlindnessLeftAtTheStart()
    {
        // Blind for 2 s from tick 100, so until tick 228.
        var demo = Duel().Blind(100, A, B, 2f).Build(400);

        Assert.Equal(1f, Blindness.SecondsFrom(demo, A, 164, 300), 2);
        Assert.Equal(0f, Blindness.SecondsFrom(demo, A, 300, 350), 2);
        Assert.Equal(0f, Blindness.SecondsFrom(demo, B, 164, 300), 2);
    }

    [Fact]
    public void SecondsFrom_IgnoresAFlashAfterTheWindow_AndTakesTheLongestOfSeveral()
    {
        var demo = Duel()
            .Blind(100, A, B, 1f)
            .Blind(120, A, B, 3f)
            .Blind(500, A, B, 5f)
            .Build(900);

        // The second flash lasts until tick 312.
        Assert.Equal((312 - 110) / 64f, Blindness.SecondsFrom(demo, A, 110, 200), 2);
        // Only the flash that went off before the first shot counts.
        Assert.Equal(0f, Blindness.SecondsFrom(demo, A, 400, 450), 2);
    }

    [Fact]
    public void AFlashedDuel_CarriesItsBlindSeconds()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 0))
            .Spotted(B, by: A, 100, 200)
            .Blind(90, A, B, 2.5f)
            .Fire(130, A).Hurt(130, B, A, healthAfter: 0).Death(130, B, A, headshot: true)
            .Build(300);

        var encounter = Assert.Single(new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken).Encounters);

        Assert.True(Blindness.IsFlashed(encounter.Metrics.BlindSeconds));
        Assert.True(encounter.Metrics.Headshot);
    }

    [Fact]
    public void ADuelWithoutAFlash_IsNotFlashed()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 0))
            .Spotted(B, by: A, 100, 200)
            .Fire(130, A).Hurt(130, B, A, healthAfter: 73)
            .Build(300);

        var encounter = Assert.Single(new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken).Encounters);

        Assert.Equal(0f, encounter.Metrics.BlindSeconds);
        Assert.Null(encounter.Metrics.Headshot);
    }
}
