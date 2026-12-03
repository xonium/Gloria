using System.Numerics;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Tests.Fixtures;

/// <summary>Shared synthetic duel setups: player A (T) at the origin facing B (CT) 1000 units down +X.</summary>
public static class Scenarios
{
    public const ulong A = 1;
    public const ulong B = 2;
    public const ulong C = 3;

    public static SyntheticDemoBuilder Duel(int roundEnd = 3000) => new SyntheticDemoBuilder()
        .Player(A, Team.Terrorist, Vector3.Zero)
        .Player(B, Team.CounterTerrorist, new Vector3(1000, 0, 0))
        .Round(0, 64, roundEnd);

    /// <summary>A's yaw offset from B follows piecewise-linear keyframes (tick, degrees) from the first keyframe on.</summary>
    public static SyntheticDemoBuilder AimPath(this SyntheticDemoBuilder demo, ulong player, ulong target, params (int Tick, float Offset)[] keys)
    {
        demo.Animate(player, 0, int.MaxValue, tick =>
        {
            var offset = Interpolate(keys, tick);
            var (yaw, pitch) = demo.AimAt(player, target, offset);
            return new SyntheticDemoBuilder.Pose(Yaw: yaw, Pitch: pitch);
        });
        return demo;
    }

    /// <summary>
    /// From <paramref name="from"/> on, B strafes along +Y, which is leftwards across A's view, and A's aim follows B's
    /// chest <paramref name="lead"/> degrees ahead of them (negative trails behind).
    /// </summary>
    public static SyntheticDemoBuilder Strafe(this SyntheticDemoBuilder demo, int from, float unitsPerSecond, float lead = 0f)
    {
        Vector3 At(int tick) => new(1000, unitsPerSecond * Math.Max(0, tick - from) / SyntheticDemoBuilder.TickRate, 0);
        demo.Animate(B, 0, int.MaxValue, tick => new SyntheticDemoBuilder.Pose(Position: At(tick), Velocity: new Vector3(0, tick >= from ? unitsPerSecond : 0, 0), Yaw: 180));
        demo.Animate(A, 0, int.MaxValue, tick =>
        {
            var eye = new Vector3(0, 0, PlayerTickState.StandingEyeHeight);
            var chest = At(tick) + new Vector3(0, 0, PlayerTickState.StandingEyeHeight - Gloria.Core.Metrics.BodyModel.ChestBelowEye);
            var (yaw, pitch) = Gloria.Core.Metrics.AimMath.AnglesTo(eye, chest);
            return new SyntheticDemoBuilder.Pose(Yaw: yaw + lead, Pitch: pitch);
        });
        return demo;
    }

    private static float Interpolate((int Tick, float Offset)[] keys, int tick)
    {
        if (tick <= keys[0].Tick)
            return keys[0].Offset;

        for (var i = 1; i < keys.Length; i++)
        {
            if (tick <= keys[i].Tick)
            {
                var (t0, o0) = keys[i - 1];
                var (t1, o1) = keys[i];
                return o0 + (o1 - o0) * (tick - t0) / (float)(t1 - t0);
            }
        }

        return keys[^1].Offset;
    }
}
