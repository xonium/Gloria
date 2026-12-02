namespace Gloria.Core.Metrics;

/// <summary>
/// The cuts that both the metrics and the rule labels use, so an encounter's approach and its flags can't disagree.
/// They were checked against outcomes in real demos with the trainer report (docs/ml-classification.md).
/// </summary>
public static class AimThresholds
{
    /// <summary>The crosshair went past the target by at least this much, and came back.</summary>
    public const float OvershootDegrees = 1.5f;

    /// <summary>This many corrections after the first flick, without an overshoot, is an undershoot.</summary>
    public const int UndershootCorrections = 2;

    /// <summary>
    /// The crosshair is on target within this many body half-widths of the body axis. A fixed angle does not work:
    /// the best cut on real demos fell from 3.5° at close range to 0.5° at long range.
    /// </summary>
    public const float OnTargetBodyHalfWidths = 1f;
}
