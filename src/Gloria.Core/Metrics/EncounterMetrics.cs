using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;

namespace Gloria.Core.Metrics;

public enum AimApproach
{
    Unknown,
    OnTarget,
    Overshoot,
    Undershoot,
}

/// <summary>
/// Per-encounter aim scores. Times are in seconds from the encounter start (first contact), angles in
/// degrees. Overshoot, corrections and flick distance describe the approach window: from the start of
/// the view movement that led to the first shot, up to that shot.
/// </summary>
/// <param name="TimeToOnTarget">Null when the crosshair never reached the target.</param>
/// <param name="SpeedAtShots">Horizontal speed at each attributed shot.</param>
/// <param name="SpeedRatioAtFirstShot">Speed at the first shot over the weapon's accurate-speed threshold.</param>
/// <param name="AngularErrorAtFirstShotTick">Error at the recorded tick of the first shot, without sub-tick interpolation.</param>
/// <param name="AngularErrorAtTickBeforeFirstShot">Error one tick before the first shot.</param>
/// <param name="AngularErrorTwoTicksBeforeFirstShot">Error two ticks before the first shot.</param>
/// <param name="ApproachStartTick">Where the view movement leading to the first shot began.</param>
/// <param name="PreAimErrorDegrees">
/// The crosshair's error to the body at <paramref name="ApproachStartTick"/>: how far the player had to flick, i.e. how
/// good their pre-aim was. About the error at the shot when the crosshair was already resting there.
/// </param>
/// <param name="PlayerHealthAtStart">The player's HP just before the encounter start.</param>
/// <param name="OpponentHealthAtStart">The opponent's HP just before the encounter start.</param>
/// <param name="OpponentWeapon">The opponent's active weapon on the tick before the player's first shot.</param>
/// <param name="OpponentFirstShotTick">The opponent's first shot at the player around this encounter, if any.</param>
/// <param name="BlindSeconds">How long a flashbang kept the player blind from first contact on (<see cref="Blindness"/>).</param>
/// <param name="PreAimHeight">
/// How far above (positive) or below the opponent's head the crosshair pointed at <paramref name="ApproachStartTick"/>,
/// in world units at the opponent's distance. A standing player's eyes are 64 units up, the chest about 12 below them.
/// </param>
/// <param name="PlayerSpeedAtStart">The player's horizontal speed at first contact.</param>
/// <param name="OpponentSpeedAtStart">The opponent's horizontal speed at first contact.</param>
/// <param name="Headshot">On a kill, whether it was a headshot; null otherwise.</param>
/// <param name="TrackingSeconds">
/// How long, between the first and the last shot, the opponent was moving across the player's view. Null, like the
/// other tracking values, when that was too short to score.
/// </param>
/// <param name="TrackingOnTarget">The share of <paramref name="TrackingSeconds"/> the aim point (crosshair plus recoil) was on the opponent's body.</param>
/// <param name="TrackingLag">
/// The mean horizontal offset of the aim point from the opponent's chest while tracking, in degrees along the
/// opponent's motion: negative trails behind them, positive leads.
/// </param>
public sealed record EncounterMetrics(
    Encounter Encounter,
    AimApproach Approach,
    double? TimeToFirstShot,
    double? TimeToOnTarget,
    IReadOnlyList<float> SpeedAtShots,
    int ShotsWhileMoving,
    int FirstShotTick,
    string FirstShotWeapon,
    IReadOnlyList<int> ShotTicks,
    float AngularErrorAtStart,
    float AngularErrorAtFirstShot,
    float PeakOvershootDegrees,
    int CorrectionCount,
    float FlickDistanceDegrees,
    float SpeedRatioAtFirstShot,
    float DistanceAtFirstShot,
    float AngularErrorAtFirstShotTick,
    float AngularErrorAtTickBeforeFirstShot,
    float AngularErrorTwoTicksBeforeFirstShot,
    int ApproachStartTick,
    float PreAimErrorDegrees,
    int PlayerHealthAtStart,
    int OpponentHealthAtStart,
    string OpponentWeapon,
    int? OpponentFirstShotTick,
    float BlindSeconds = 0,
    float PreAimHeight = 0,
    float PlayerSpeedAtStart = 0,
    float OpponentSpeedAtStart = 0,
    bool? Headshot = null,
    float? TrackingSeconds = null,
    float? TrackingOnTarget = null,
    float? TrackingLag = null)
{
    /// <summary>The player shot no later than the opponent did, or the opponent never shot at them.</summary>
    public bool FiredFirst => OpponentFirstShotTick is not { } opponent || FirstShotTick <= opponent;
}

public interface IAimMetricsCalculator
{
    /// <summary>Bumped when metric logic changes, so stored metrics can be recomputed.</summary>
    int Version { get; }

    /// <summary>Null when the encounter has no attributed shot or the player's state is missing.</summary>
    EncounterMetrics? Calculate(ParsedDemo demo, Encounter encounter);
}
