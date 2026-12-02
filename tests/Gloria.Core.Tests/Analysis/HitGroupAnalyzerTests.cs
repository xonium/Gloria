using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Metrics;
using Gloria.Core.Tests.Fixtures;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Analysis;

public class HitGroupAnalyzerTests
{
    [Fact]
    public void Compute_CountsShotsAndHitsByBodyPart()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 0))
            .Fire(110, A).Hurt(110, B, A, healthAfter: 80, hitGroup: 1)
            .Fire(120, A).Hurt(120, B, A, healthAfter: 60, hitGroup: 2)
            .Fire(130, A).Hurt(130, B, A, healthAfter: 40, hitGroup: 3)
            .Fire(140, A).Hurt(140, B, A, healthAfter: 20, hitGroup: 6)
            .Fire(150, A)
            .Build(300);

        var stats = Assert.Single(HitGroupAnalyzer.Compute(demo), s => s.SteamId == A);

        Assert.Equal("ak47", stats.Weapon);
        Assert.Equal(5, stats.Shots);
        Assert.Equal(1, stats.Head);
        Assert.Equal(2, stats.Body);
        Assert.Equal(1, stats.Limbs);
        Assert.Equal(4, stats.Hits);
    }

    [Fact]
    public void Compute_NamesTheVariantFired_ThoughTheHurtEventNamesTheBaseGun()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 0))
            .Fire(110, A, "weapon_m4a1_silencer").Hurt(110, B, A, "m4a1", healthAfter: 70, hitGroup: 1)
            .Build(300);

        var stats = Assert.Single(HitGroupAnalyzer.Compute(demo), s => s.SteamId == A);

        Assert.Equal("m4a1_silencer", stats.Weapon);
        Assert.Equal(1, stats.Head);
    }

    [Fact]
    public void Compute_LeavesOutShotsOutsideLiveRounds()
    {
        var demo = Duel(roundEnd: 200)
            .AimPath(A, B, (100, 0))
            .Fire(110, A)
            .Fire(2000, A)
            .Build(2100);

        Assert.Equal(1, Assert.Single(HitGroupAnalyzer.Compute(demo), s => s.SteamId == A).Shots);
    }

    [Theory]
    [InlineData(0f, 0f)]
    // Looking 5° down at a head 1000 units away: about 87 units below it.
    [InlineData(5f, -87.49f)]
    [InlineData(-2f, 34.9f)]
    public void CrosshairHeight_IsWhereThePitchPointsAtTheTargetsDistance(float pitch, float expected)
    {
        var observer = new PlayerTickState(0, A, Vector3.Zero, Vector3.Zero, 0, pitch, "ak47", true, Team.Terrorist);
        var target = new PlayerTickState(0, B, new Vector3(1000, 0, 0), Vector3.Zero, 180, 0, "ak47", true, Team.CounterTerrorist);

        Assert.Equal(expected, BodyModel.CrosshairHeight(observer, target), 0);
    }

    [Fact]
    public void CrosshairHeight_IsNegativeAtChestLevel_AgainstACrouchedTargetToo()
    {
        var observer = new PlayerTickState(0, A, Vector3.Zero, Vector3.Zero, 0, 0, "ak47", true, Team.Terrorist);
        var crouched = new PlayerTickState(0, B, new Vector3(500, 0, 0), Vector3.Zero, 180, 0, "ak47", true, Team.CounterTerrorist,
            EyeHeight: PlayerTickState.CrouchingEyeHeight);

        // Level eyes against a crouched opponent: the crosshair is a crouch above their head.
        Assert.Equal(PlayerTickState.StandingEyeHeight - PlayerTickState.CrouchingEyeHeight, BodyModel.CrosshairHeight(observer, crouched), 1);
    }
}
