using System.Numerics;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Metrics;
using Gloria.Core.Tests.Fixtures;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Metrics;

public class AimMetricsCalculatorTests
{
    private readonly EncounterSegmenter _segmenter = new();
    private readonly AimMetricsCalculator _calculator = new();

    private EncounterMetrics MetricsFor(ParsedDemo demo)
    {
        var encounter = Assert.Single(_segmenter.Segment(demo, A));
        return Assert.IsType<EncounterMetrics>(_calculator.Calculate(demo, encounter));
    }

    [Fact]
    public void CleanFlick_HasExactTimingAndNoOvershootOrCorrections()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 20), (110, 0))
            .Spotted(B, by: A, 100, 130)
            .Fire(112, A).Hurt(112, B, A).Death(112, B, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(12 / 64.0, m.TimeToFirstShot!.Value, 6);
        Assert.Equal(AimApproach.OnTarget, m.Approach);
        Assert.Equal(0f, m.PeakOvershootDegrees);
        Assert.Equal(0, m.CorrectionCount);
        Assert.InRange(m.AngularErrorAtStart, 19.5f, 20.5f);
        Assert.InRange(m.FlickDistanceDegrees, 19.5f, 20.5f);
        Assert.InRange(m.PreAimErrorDegrees, 19.5f, 20.5f);
        Assert.True(m.AngularErrorAtFirstShot < 0.1f);
        Assert.InRange(m.DistanceAtFirstShot, 990f, 1010f);
    }

    private static SyntheticDemoBuilder Spray(SyntheticDemoBuilder demo, int from, int shots)
    {
        demo.Spotted(B, by: A, from - 10, from + 100);
        for (var i = 0; i < shots; i++)
            demo.Fire(from + i * 6, A, shotsFired: i + 1);
        return demo;
    }

    [Fact]
    public void SprayThatStaysOnAStrafingOpponent_TracksThemAllTheTime()
    {
        var m = MetricsFor(Spray(Duel().Strafe(100, 250), 110, shots: 7).Build(300));

        // Every tick from the first shot to the last: 250 u/s at 1000 units is about 14° per second.
        Assert.Equal(37 / 64f, m.TrackingSeconds!.Value, 3);
        Assert.Equal(1f, m.TrackingOnTarget!.Value, 3);
        Assert.InRange(m.TrackingLag!.Value, -0.05f, 0.05f);
    }

    [Theory]
    [InlineData(-3f)]
    [InlineData(3f)]
    public void AimThatTrailsOrLeadsAStrafingOpponent_IsOffTargetByThatMuch(float lead)
    {
        var m = MetricsFor(Spray(Duel().Strafe(100, 250, lead), 110, shots: 7).Build(300));

        Assert.Equal(0f, m.TrackingOnTarget!.Value, 3);
        Assert.InRange(m.TrackingLag!.Value, lead - 0.1f, lead + 0.1f);
    }

    [Fact]
    public void SprayAtAStandingOpponent_IsNotTracking()
    {
        var m = MetricsFor(Spray(Duel().AimPath(A, B, (0, 0)), 110, shots: 7).Build(300));

        Assert.Null(m.TrackingSeconds);
        Assert.Null(m.TrackingOnTarget);
        Assert.Null(m.TrackingLag);
    }

    [Fact]
    public void TwoQuickShotsAtAStrafingOpponent_AreTooShortToScore()
    {
        var m = MetricsFor(Spray(Duel().Strafe(100, 250), 110, shots: 2).Build(300));

        Assert.Null(m.TrackingOnTarget);
    }

    [Fact]
    public void CrosshairThatGoesPastTheTargetAndComesBack_IsAnOvershoot()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 10), (110, -3), (113, -3), (116, 0))
            .Spotted(B, by: A, 100, 130)
            .Fire(118, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(AimApproach.Overshoot, m.Approach);
        Assert.InRange(m.PeakOvershootDegrees, 2.8f, 3.1f);
    }

    [Fact]
    public void CrosshairThatStopsShortTwice_IsAnUndershoot()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 10), (104, 6), (107, 6), (110, 3), (113, 3), (116, 0.5f))
            .Spotted(B, by: A, 100, 130)
            .Fire(118, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(0f, m.PeakOvershootDegrees);
        Assert.Equal(2, m.CorrectionCount);
        Assert.Equal(AimApproach.Undershoot, m.Approach);
    }

    [Fact]
    public void ShotWhileRunning_HasASpeedRatioAboveOne()
    {
        var demo = Duel()
            .Animate(A, 0, 300, _ => new SyntheticDemoBuilder.Pose(Velocity: new Vector3(200, 0, 0)))
            .Spotted(B, by: A, 100, 130)
            .Fire(105, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.InRange(m.SpeedRatioAtFirstShot, 2.6f, 2.9f); // 200 / (215 * 0.34)
        Assert.Equal(1, m.ShotsWhileMoving);
    }

    [Fact]
    public void ScopedAwp_UsesTheScopedSpeedThreshold()
    {
        var demo = Duel()
            .Animate(A, 0, 300, _ => new SyntheticDemoBuilder.Pose(Velocity: new Vector3(50, 0, 0), Weapon: "weapon_awp"))
            .Spotted(B, by: A, 100, 130)
            .Fire(105, A, "weapon_awp")
            .Build(300);
        var scoped = demo with { Timeline = Rescope(demo) };

        var unscopedRatio = MetricsFor(demo).SpeedRatioAtFirstShot;
        var scopedRatio = MetricsFor(scoped).SpeedRatioAtFirstShot;

        Assert.True(unscopedRatio < 1f);
        Assert.True(scopedRatio > 1f);
    }

    [Fact]
    public void PreAimedShot_HasNoApproach()
    {
        var demo = Duel()
            .AimPath(A, B, (0, 0.5f))
            .Spotted(B, by: A, 100, 130)
            .Fire(120, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(120, m.ApproachStartTick);
        Assert.Equal(0f, m.FlickDistanceDegrees, 3);
        Assert.Equal(m.AngularErrorAtFirstShot, m.PreAimErrorDegrees);
        Assert.True(m.PreAimErrorDegrees < 1f);
        Assert.Equal(0.0, m.TimeToOnTarget);
    }

    [Fact]
    public void FlickThatStopsShortOfTheBody_StillMeasuresTheWholePreAimError()
    {
        // The crosshair rested 30° off, then flicked to 4° off and fired: the flick was 26°, the pre-aim error 30°.
        var demo = Duel()
            .AimPath(A, B, (0, 30), (100, 30), (110, 4))
            .Spotted(B, by: A, 100, 130)
            .Fire(115, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.InRange(m.PreAimErrorDegrees, 29.5f, 30.5f);
        Assert.InRange(m.FlickDistanceDegrees, 25.5f, 26.5f);
    }

    [Fact]
    public void Context_RecordsHealthTheOpponentsWeaponAndWhoFiredFirst()
    {
        var demo = Duel()
            .Animate(A, 0, 300, _ => new SyntheticDemoBuilder.Pose(Health: 60))
            .Animate(B, 0, 300, _ => new SyntheticDemoBuilder.Pose(Yaw: 180f, Weapon: "weapon_awp", Health: 100))
            .Spotted(B, by: A, 100, 130)
            .Spotted(A, by: B, 100, 130)
            .Fire(105, B, "weapon_awp")
            .Fire(110, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(60, m.PlayerHealthAtStart);
        Assert.Equal(100, m.OpponentHealthAtStart);
        Assert.Equal("weapon_awp", m.OpponentWeapon);
        Assert.Equal(105, m.OpponentFirstShotTick);
        Assert.False(m.FiredFirst);
    }

    [Fact]
    public void Context_IsReadBeforeTheFirstShot_SoAKillingShotCannotLeakIntoIt()
    {
        // The first shot is also the first contact; on that tick the victim already has 0 HP and no weapon.
        var demo = Duel()
            .Animate(B, 0, 300, t => new SyntheticDemoBuilder.Pose(Yaw: 180f, Weapon: t >= 110 ? "" : "weapon_ak47", Health: t >= 110 ? 0 : 100))
            .Spotted(B, by: A, 110, 130)
            .Fire(110, A).Hurt(110, B, A, damage: 100).Death(110, B, A)
            .Build(300);

        var m = MetricsFor(demo);

        Assert.Equal(110, m.Encounter.StartTick);
        Assert.Equal(100, m.OpponentHealthAtStart);
        Assert.Equal("weapon_ak47", m.OpponentWeapon);
    }

    [Fact]
    public void FiredFirst_IsTrue_WhenTheOpponentNeverShot()
    {
        var demo = Duel().Spotted(B, by: A, 100, 130).Fire(110, A).Build(300);

        Assert.True(MetricsFor(demo).FiredFirst);
    }

    private static PlayerTimeline Rescope(ParsedDemo demo)
    {
        var builder = new PlayerTimelineBuilder();
        foreach (var tick in demo.Timeline.RecordedTicks)
        {
            builder.BeginTick(tick);
            foreach (var id in demo.Timeline.SteamIds)
            {
                demo.Timeline.TryGet(id, tick, out var s);
                builder.Set(id == A ? s with { IsScoped = true } : s);
            }
        }

        return builder.Build();
    }
}
