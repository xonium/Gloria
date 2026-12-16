using Gloria.Core.Analysis;
using Gloria.Core.Classification;
using Gloria.Core.Metrics;

namespace Gloria.Core.Highlights;

/// <summary>The cuts that decide what is a highlight.</summary>
public static class HighlightThresholds
{
    /// <summary>Kills at most this many seconds apart belong to the same multi-frag.</summary>
    public const double ChainGapSeconds = 6;

    /// <summary>A flick turns at least this far onto the opponent: a medium flick or wider.</summary>
    public const float MinFlickDegrees = RuleBasedAimLabeler.MediumFlickDegrees;

    /// <summary>From the crosshair last being <see cref="MinFlickDegrees"/> off the body to the first shot, at most.</summary>
    public const double MaxFlickSeconds = 0.30;

    /// <summary>A flick that went past the target by this much or more was corrected, not snapped.</summary>
    public const float MaxOvershootDegrees = AimThresholds.OvershootDegrees;

    /// <summary>
    /// The shortest span damage per second divides by, so two kills on the same tick (a wallbang, a grenade) don't
    /// rank as infinitely fast.
    /// </summary>
    public const double MinSpanSeconds = 0.5;

    /// <summary>Damage on a chain's victims counts from this many seconds before its first kill.</summary>
    public const double DamageLeadSeconds = ChainGapSeconds;

    /// <summary>Whether an encounter is a flick highlight: a kill whose first shot hit after a wide, fast turn without overshooting.</summary>
    /// <param name="flickDegrees">How far the crosshair had to turn to the body (the pre-aim error).</param>
    /// <param name="flickSeconds">The snap's time (<see cref="FlickSeconds"/>).</param>
    public static bool IsFlick(bool kill, bool? firstShotHit, bool flashed, float? flickDegrees, double flickSeconds, float peakOvershootDegrees) =>
        kill
        && firstShotHit == true
        && !flashed
        && flickDegrees >= MinFlickDegrees
        && flickSeconds > 0
        && flickSeconds <= MaxFlickSeconds
        && peakOvershootDegrees < MaxOvershootDegrees;

    /// <summary>
    /// How long the snap onto the opponent took: seconds from the last tick where the crosshair was
    /// <see cref="MinFlickDegrees"/> or more off the body to the first shot (the view on the tick before it, which
    /// matches where the shot went). Null when the trace never had the crosshair that far off before the shot.
    /// </summary>
    /// <remarks>
    /// Not the stored approach (from the turn's start to the shot): that also holds the moment spent settling on the
    /// target and runs up to a second, so nearly no kill looked fast.
    /// </remarks>
    public static double? FlickSeconds(EncounterTrace trace, int firstShotTick)
    {
        if (trace.Count == 0)
            return null;

        var shot = firstShotTick - 1;
        for (var i = trace.IndexOf(shot); i >= 0; i--)
        {
            if (trace.BodyError[i] >= MinFlickDegrees)
                return Math.Max(shot - (trace.StartTick + i), 1) / (double)Math.Max(trace.TickRate, 1);
        }

        return null;
    }
}
