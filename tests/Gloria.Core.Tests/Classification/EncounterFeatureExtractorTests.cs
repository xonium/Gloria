using Gloria.Core.Analysis;
using Gloria.Core.Classification;
using Gloria.Core.Encounters;
using Gloria.Core.Tests.Fixtures;
using Gloria.Core.Weapons;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Classification;

public class EncounterFeatureExtractorTests
{
    [Fact]
    public void AKill_MapsTheMetricsAndTheContextOntoTheFeatures()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 20), (110, 0))
            .Spotted(B, by: A, 100, 130)
            .Fire(112, A).Hurt(112, B, A).Death(112, B, A)
            .Build(300);

        var analyzed = Assert.Single(new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken).Encounters);
        var (m, f) = (analyzed.Metrics, analyzed.Features);

        Assert.Equal(12 / 64f, f.TimeToFirstShot, 4);
        Assert.Equal((float?)m.TimeToOnTarget, f.TimeToOnTarget);
        Assert.Equal(m.AngularErrorAtStart, f.AngularErrorAtFirstVisible);
        Assert.Equal(m.AngularErrorAtFirstShot, f.AngularErrorAtFirstShot);
        Assert.Equal(m.PeakOvershootDegrees, f.PeakOvershootDegrees);
        Assert.Equal(m.CorrectionCount, f.CorrectionCount);
        Assert.Equal(m.FlickDistanceDegrees, f.FlickDistanceDegrees);
        Assert.Equal(m.PreAimErrorDegrees, f.PreAimErrorDegrees);
        Assert.InRange(f.PreAimErrorDegrees, 15f, 25f);
        Assert.Equal(0f, f.SpeedRatioAtFirstShot);
        Assert.Equal(0f, f.ShotsWhileMovingRatio);
        Assert.InRange(f.DistanceToEnemy, 990f, 1010f);
        Assert.Equal(WeaponClass.Rifle, f.WeaponClass);
        Assert.Equal(WeaponClass.Rifle, f.OpponentWeaponClass);
        Assert.True(f.IsKill);
        Assert.True(f.FiredFirst);
        Assert.Equal((100, 100), (f.PlayerHealth, f.OpponentHealth));
    }

    [Fact]
    public void ALostDuel_IsNotAKill_AndKnowsWhoFiredFirstAndWithWhat()
    {
        var duel = Duel();
        var (yaw, pitch) = duel.AimAt(B, A);
        var demo = duel
            .AimPath(A, B, (100, 20), (110, 0))
            .Animate(B, 0, int.MaxValue, _ => new SyntheticDemoBuilder.Pose(Yaw: yaw, Pitch: pitch, Weapon: "weapon_awp"))
            .Spotted(B, by: A, 100, 130)
            .Spotted(A, by: B, 100, 130)
            .Fire(105, B, "weapon_awp")
            .Fire(112, A)
            .Fire(120, B, "weapon_awp").Hurt(120, A, B, "awp", 100).Death(120, A, B, "awp")
            .Build(300);

        var analyzed = Assert.Single(new DemoAnalyzer().Analyze(demo, TestContext.Current.CancellationToken).Encounters, e => e.Encounter.PlayerSteamId == A);

        Assert.Equal(EncounterOutcome.Death, analyzed.Encounter.Outcome);
        Assert.False(analyzed.Features.IsKill);
        Assert.False(analyzed.Features.FiredFirst);
        Assert.Equal(WeaponClass.Sniper, analyzed.Features.OpponentWeaponClass);
    }
}
