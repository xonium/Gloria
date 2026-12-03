using System.Numerics;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Weapons;

namespace Gloria.Core.Metrics;

public sealed record AimMetricsOptions
{
    /// <summary>The crosshair is on target when its error to the body axis is at most this many body half-widths.</summary>
    public float OnTargetBodyHalfWidths { get; init; } = AimThresholds.OnTargetBodyHalfWidths;

    /// <summary>Below this initial error there is no approach to overshoot or undershoot.</summary>
    public float MinApproachDegrees { get; init; } = 3f;

    /// <summary>
    /// How far back from the first shot to look for the start of the view movement that led to it.
    /// The approach window does not start at first visibility, because the spotted state lags by up to half a second.
    /// </summary>
    public float MaxApproachSeconds { get; init; } = 1f;

    /// <summary>A movement chain ends when the view has been still for this many ticks (about 150 ms); shorter pauses separate corrections.</summary>
    public int ApproachRestTicks { get; init; } = 10;

    /// <summary>An overshoot counts only if the crosshair then comes back by this fraction of the peak.</summary>
    public float OvershootReturnFraction { get; init; } = 0.5f;

    /// <summary>How long after the first shot the crosshair may still come back from an overshoot.</summary>
    public float OvershootReturnSeconds { get; init; } = 0.5f;

    /// <summary>A view movement starts above this angular speed (degrees per second)...</summary>
    public float MovementStartDegreesPerSecond { get; init; } = 20f;

    /// <summary>...and ends below this one.</summary>
    public float MovementEndDegreesPerSecond { get; init; } = 8f;

    /// <summary>
    /// Where between the previous tick (0) and the fire tick (1) a shot is evaluated. CS2 uses sub-tick
    /// input, so a shot recorded at tick t happened somewhere in (t−1, t], and the view angles recorded
    /// at t already include movement after the shot. On the real demos, the error at t−1 predicts hits
    /// best (see the trainer report's sub-tick alignment section).
    /// </summary>
    public float ShotSubTickFraction { get; init; } = 0f;

    /// <summary>How far before the encounter start an opponent's shot at the player still counts for who fired first.</summary>
    public float OpponentShotLookbackSeconds { get; init; } = 1f;

    /// <summary>
    /// The player is tracking while the opponent moves across their view at least this fast (degrees per
    /// second, the player's own strafing included). Below it they are holding an angle on a still target.
    /// </summary>
    public float TrackingMinTargetDegreesPerSecond { get; init; } = 5f;

    /// <summary>An encounter with less tracking than this has no tracking score.</summary>
    public float TrackingMinSeconds { get; init; } = 0.25f;
}

/// <summary>Scores one encounter from the analyzed player's view angles and movement relative to the opponent.</summary>
public sealed class AimMetricsCalculator(IWeaponData? weapons = null, AimMetricsOptions? options = null) : IAimMetricsCalculator
{

    private readonly IWeaponData _weapons = weapons ?? StaticWeaponData.Instance;
    private readonly AimMetricsOptions _options = options ?? new AimMetricsOptions();

    public int Version => 8;

    public EncounterMetrics? Calculate(ParsedDemo demo, Encounter encounter)
    {
        var timeline = demo.Timeline;
        var player = encounter.PlayerSteamId;
        var opponent = encounter.OpponentSteamId;
        var shots = DemoIndex.For(demo).ShotsBy(player)
            .Where(s => s.Target == opponent && s.Tick >= encounter.StartTick && s.Tick <= encounter.EndTick)
            .ToList();
        if (shots.Count == 0
            || !timeline.TryGet(player, encounter.StartTick, out var meAtStart)
            || !timeline.TryGet(opponent, encounter.StartTick, out var themAtStart))
        {
            return null;
        }

        var first = shots[0];
        if (!TryGetAtShot(timeline, player, opponent, first.Tick, out var me, out var them))
            return null;

        float ErrorAt(int tick) =>
            timeline.TryGet(player, tick, out var p) && timeline.TryGet(opponent, tick, out var o) ? BodyModel.AngularError(p, o) : float.NaN;

        var speeds = new List<float>(shots.Count);
        var moving = 0;
        foreach (var shot in shots)
        {
            if (!TryGetAtShot(timeline, player, opponent, shot.Tick, out var shooter, out _))
                continue;

            var speed = shooter.HorizontalSpeed;
            speeds.Add(speed);
            if (speed > AccurateSpeed(shot.Weapon, shooter.IsScoped))
                moving++;
        }

        var rate = demo.TickRate;
        var errorAtStart = BodyModel.AngularError(meAtStart, themAtStart);
        var timeToOnTarget = TimeToOnTarget(timeline, encounter, rate);
        var approachStart = ApproachStartTick(timeline, player, first.Tick, rate);
        timeline.TryGet(player, approachStart, out var meAtApproach);
        var errorAtShot = BodyModel.AngularError(me, them);
        PlayerTickState themAtApproach = default;
        var flicked = approachStart < first.Tick && timeline.TryGet(opponent, approachStart, out themAtApproach);
        var preAimError = flicked ? BodyModel.AngularError(meAtApproach, themAtApproach) : errorAtShot;
        var preAimHeight = flicked ? BodyModel.CrosshairHeight(meAtApproach, themAtApproach) : BodyModel.CrosshairHeight(me, them);
        var killed = encounter.Outcome == EncounterOutcome.Kill
            && DemoIndex.For(demo).DeathOf(opponent, encounter.EndTick, encounter.EndTick) is { } death
            && death.AttackerSteamId == player
                ? death.Headshot
                : (bool?)null;
        var (peakOvershoot, corrections) = Approach(timeline, encounter, approachStart, first.Tick, rate);
        var tracking = Tracking(timeline, player, opponent, first.Tick, shots[^1].Tick, rate);
        var approach = peakOvershoot >= AimThresholds.OvershootDegrees ? AimApproach.Overshoot
            : corrections >= AimThresholds.UndershootCorrections ? AimApproach.Undershoot
            : timeToOnTarget is not null ? AimApproach.OnTarget
            : AimApproach.Unknown;

        return new EncounterMetrics(
            encounter,
            approach,
            TimeToFirstShot: (first.Tick - encounter.StartTick) / (double)rate,
            timeToOnTarget,
            speeds,
            moving,
            first.Tick,
            first.Weapon,
            [.. shots.Select(s => s.Tick)],
            errorAtStart,
            errorAtShot,
            peakOvershoot,
            corrections,
            FlickDistanceDegrees: AimMath.AngleBetween(meAtApproach.Yaw, meAtApproach.Pitch, me.Yaw, me.Pitch),
            me.HorizontalSpeed / AccurateSpeed(first.Weapon, me.IsScoped),
            BodyModel.Distance(me, them),
            ErrorAt(first.Tick),
            ErrorAt(first.Tick - 1),
            ErrorAt(first.Tick - 2),
            approachStart,
            preAimError,
            HealthBefore(timeline, player, encounter.StartTick),
            HealthBefore(timeline, opponent, encounter.StartTick),
            timeline.TryGet(opponent, first.Tick - 1, out var themBeforeShot) ? themBeforeShot.ActiveWeapon : them.ActiveWeapon,
            OpponentFirstShotTick(demo, encounter),
            Blindness.SecondsFrom(demo, player, encounter.StartTick, first.Tick),
            preAimHeight,
            meAtStart.HorizontalSpeed,
            themAtStart.HorizontalSpeed,
            killed,
            tracking?.Seconds,
            tracking?.OnTarget,
            tracking?.Lag);
    }

    /// <summary>
    /// How well the player stayed on a moving opponent while shooting at them: over the ticks from the first shot
    /// to the last where the opponent moved across the player's view, the share with the aim point (crosshair plus
    /// recoil, so a controlled spray counts) on the body, and how far the aim point trailed (negative) or led the
    /// opponent along their motion. Only the ticks between shots count, because there the player is certainly
    /// trying to stay on the target; the spotted state is too coarse to say so elsewhere.
    /// </summary>
    private (float Seconds, float OnTarget, float Lag)? Tracking(PlayerTimeline timeline, ulong player, ulong opponent, int firstShotTick, int lastShotTick, int rate)
    {
        var ticks = 0;
        var on = 0;
        var lag = 0f;
        for (var tick = firstShotTick; tick <= lastShotTick; tick++)
        {
            if (!timeline.TryGet(player, tick, out var me) || !timeline.TryGet(opponent, tick, out var them)
                || !timeline.TryGet(player, tick - 1, out var meBefore) || !timeline.TryGet(opponent, tick - 1, out var themBefore)
                || !me.IsAlive || !them.IsAlive || !meBefore.IsAlive || !themBefore.IsAlive)
            {
                continue;
            }

            var (yaw, pitch) = AimMath.AnglesTo(me.EyePosition, BodyModel.Chest(them));
            var (yawBefore, pitchBefore) = AimMath.AnglesTo(meBefore.EyePosition, BodyModel.Chest(themBefore));
            if (AimMath.AngleBetween(yawBefore, pitchBefore, yaw, pitch) * rate < _options.TrackingMinTargetDegreesPerSecond)
                continue;

            var aim = Recoil.BulletView(me);
            ticks++;
            if (BodyModel.AngularError(aim, them) <= OnTargetDegrees(me, them))
                on++;
            // SignedError's X is the aim's yaw minus the target's, so along the target's yaw motion it is positive ahead of them.
            lag += BodyModel.SignedError(aim, them).X * MathF.Sign(AimMath.YawDelta(yawBefore, yaw));
        }

        return ticks > 0 && ticks >= _options.TrackingMinSeconds * rate ? (ticks / (float)rate, on / (float)ticks, lag / ticks) : null;
    }

    /// <summary>
    /// HP one tick before <paramref name="tick"/>. Context is read before the encounter and the first shot:
    /// the state recorded on a fire tick already includes that shot's damage, and a killed opponent holds no weapon.
    /// </summary>
    private static int HealthBefore(PlayerTimeline timeline, ulong steamId, int tick) =>
        timeline.TryGet(steamId, tick - 1, out var before) ? before.Health
        : timeline.TryGet(steamId, tick, out var at) ? at.Health
        : 100;

    /// <summary>
    /// The opponent's first shot at the player from shortly before the encounter (missed shots are not
    /// contact, so the encounter can start after them) until its end.
    /// </summary>
    private int? OpponentFirstShotTick(ParsedDemo demo, Encounter encounter)
    {
        var from = encounter.StartTick - (int)(_options.OpponentShotLookbackSeconds * demo.TickRate);
        foreach (var shot in DemoIndex.For(demo).ShotsBy(encounter.OpponentSteamId))
        {
            if (shot.Target == encounter.PlayerSteamId && shot.Tick >= from && shot.Tick <= encounter.EndTick)
                return shot.Tick;
        }

        return null;
    }

    /// <summary>
    /// Start of the chain of view movements that ends at the first shot: scanning back from the shot,
    /// the first point where the view had been still for <see cref="AimMetricsOptions.ApproachRestTicks"/>.
    /// Equals the shot tick when the crosshair was already resting (pre-aimed).
    /// </summary>
    private int ApproachStartTick(PlayerTimeline timeline, ulong player, int shotTick, int rate)
    {
        var onset = shotTick;
        var rest = 0;
        var earliest = shotTick - (int)(_options.MaxApproachSeconds * rate);
        for (var tick = shotTick; tick > earliest; tick--)
        {
            if (!timeline.TryGet(player, tick, out var now) || !timeline.TryGet(player, tick - 1, out var before))
                break;

            var speed = AimMath.AngleBetween(before.Yaw, before.Pitch, now.Yaw, now.Pitch) * rate;
            if (speed < _options.MovementEndDegreesPerSecond)
            {
                if (++rest >= _options.ApproachRestTicks)
                    break;
            }
            else
            {
                rest = 0;
                onset = tick - 1;
            }
        }

        return onset;
    }

    private float OnTargetDegrees(in PlayerTickState me, in PlayerTickState them) =>
        _options.OnTargetBodyHalfWidths * BodyModel.HalfWidthDegrees(BodyModel.Distance(me, them));

    private float AccurateSpeed(string weapon, bool scoped) => _weapons.AccurateSpeed(weapon, scoped);

    /// <summary>Both players' state at the sub-tick moment of a shot fired at <paramref name="tick"/>.</summary>
    private bool TryGetAtShot(PlayerTimeline timeline, ulong player, ulong opponent, int tick, out PlayerTickState me, out PlayerTickState them)
    {
        if (!timeline.TryGet(player, tick, out me) || !timeline.TryGet(opponent, tick, out them))
        {
            them = default;
            return false;
        }

        if (timeline.TryGet(player, tick - 1, out var mePrev) && timeline.TryGet(opponent, tick - 1, out var themPrev))
        {
            me = BodyModel.Lerp(mePrev, me, _options.ShotSubTickFraction);
            them = BodyModel.Lerp(themPrev, them, _options.ShotSubTickFraction);
        }

        return true;
    }

    private double? TimeToOnTarget(PlayerTimeline timeline, Encounter encounter, int rate)
    {
        for (var tick = encounter.StartTick; tick <= encounter.EndTick; tick++)
        {
            if (timeline.TryGet(encounter.PlayerSteamId, tick, out var me)
                && timeline.TryGet(encounter.OpponentSteamId, tick, out var them)
                && BodyModel.AngularError(me, them) <= OnTargetDegrees(me, them))
            {
                return (tick - encounter.StartTick) / (double)rate;
            }
        }

        return null;
    }

    /// <summary>Peak overshoot and correction count in the approach window [approach start, first shot].</summary>
    private (float PeakOvershoot, int Corrections) Approach(PlayerTimeline timeline, Encounter encounter, int approachStart, int firstShotTick, int rate)
    {
        var player = encounter.PlayerSteamId;
        var opponent = encounter.OpponentSteamId;
        var returnEnd = firstShotTick + (int)(_options.OvershootReturnSeconds * rate);

        var signed = new List<Vector2>();
        var errors = new List<float>();
        var tolerances = new List<float>();
        var speeds = new List<float>();
        PlayerTickState? previous = null;
        var shotIndex = 0;
        for (var tick = approachStart; tick <= returnEnd; tick++)
        {
            if (!timeline.TryGet(player, tick, out var me) || !timeline.TryGet(opponent, tick, out var them))
                continue;
            if (tick > firstShotTick && (!me.IsAlive || !them.IsAlive))
                break;

            signed.Add(BodyModel.SignedError(me, them));
            errors.Add(BodyModel.AngularError(me, them));
            tolerances.Add(OnTargetDegrees(me, them));
            speeds.Add(previous is { } p ? AimMath.AngleBetween(p.Yaw, p.Pitch, me.Yaw, me.Pitch) * rate : 0f);
            previous = me;
            if (tick <= firstShotTick)
                shotIndex = signed.Count - 1;
        }

        if (signed.Count == 0)
            return (0f, 0);

        return (PeakOvershoot(signed, shotIndex), Corrections(errors, tolerances, speeds, shotIndex));
    }

    /// <summary>
    /// How far the crosshair went past the target along the initial approach direction, counted only if
    /// it then came back by <see cref="AimMetricsOptions.OvershootReturnFraction"/> of the peak.
    /// </summary>
    private float PeakOvershoot(List<Vector2> signed, int shotIndex)
    {
        var initial = signed[0];
        if (initial.Length() < _options.MinApproachDegrees)
            return 0f;

        var axis = Vector2.Normalize(initial);
        var minAlong = 0f;
        var minIndex = -1;
        for (var i = 0; i <= shotIndex; i++)
        {
            var along = Vector2.Dot(signed[i], axis);
            if (along < minAlong)
            {
                minAlong = along;
                minIndex = i;
            }
        }

        if (minIndex < 0)
            return 0f;

        var peak = -minAlong;
        for (var i = minIndex + 1; i < signed.Count; i++)
        {
            if (Vector2.Dot(signed[i], axis) >= -peak * (1 - _options.OvershootReturnFraction))
                return peak;
        }

        return 0f;
    }

    /// <summary>
    /// View sub-movements before the first shot that reduced the error while it was still above the
    /// on-target tolerance, minus the initial flick.
    /// </summary>
    private int Corrections(List<float> errors, List<float> tolerances, List<float> speeds, int shotIndex)
    {
        var movements = 0;
        var moving = false;
        var startError = 0f;
        var startTolerance = 0f;
        for (var i = 0; i <= shotIndex; i++)
        {
            if (!moving && speeds[i] > _options.MovementStartDegreesPerSecond)
            {
                moving = true;
                startError = errors[Math.Max(0, i - 1)];
                startTolerance = tolerances[Math.Max(0, i - 1)];
            }
            else if (moving && (speeds[i] < _options.MovementEndDegreesPerSecond || i == shotIndex))
            {
                moving = false;
                if (startError > startTolerance && errors[i] < startError)
                    movements++;
            }
        }

        return Math.Max(0, movements - 1);
    }
}
