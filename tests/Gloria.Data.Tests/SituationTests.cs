using Gloria.Core.Classification;
using Gloria.Core.Encounters;
using Gloria.Data.Entities;
using Gloria.Data.Queries;

namespace Gloria.Data.Tests;

public class SituationTests
{
    [Theory]
    [InlineData(200f, "Close range")]
    [InlineData(900f, "Medium range")]
    [InlineData(2200f, "Long range")]
    public void DistanceOf_SortsByRange(float distance, string expected) =>
        Assert.Equal(expected, Situations.DistanceOf(distance));

    [Theory]
    [InlineData(220f, 0f, "Peeking")]
    [InlineData(10f, 240f, "Holding")]
    [InlineData(200f, 200f, "Both moving")]
    [InlineData(0f, 30f, "Both still")]
    public void MovementOf_SortsByWhoMoved(float player, float opponent, string expected) =>
        Assert.Equal(expected, Situations.MovementOf(player, opponent));

    [Fact]
    public void MovementOf_IsUnknownWithoutSpeeds() =>
        Assert.Null(Situations.MovementOf(null, 100f));

    [Fact]
    public void Of_TalliesEachSituation_AndLeavesOutEmptyOnes()
    {
        var encounters = new[]
        {
            Encounter(EncounterOutcome.Kill, distance: 300, player: 220, opponent: 0),
            Encounter(EncounterOutcome.Death, distance: 300, player: 220, opponent: 0),
            Encounter(EncounterOutcome.Kill, distance: 2000, player: 0, opponent: 230),
        };

        var situations = Situations.Of(encounters);

        Assert.Equal(["Close range", "Long range", "Peeking", "Holding"], situations.Select(s => s.Name));
        var close = situations.Single(s => s.Name == "Close range");
        Assert.Equal(Situations.Distance, close.Group);
        Assert.Equal(2, close.Stats.Encounters);
        Assert.Equal(1, close.Stats.Kills);
        Assert.Equal(1, situations.Single(s => s.Name == "Holding").Stats.Kills);
    }

    [Fact]
    public void Tally_LeavesFlashedDuelsOutOfReactionTimesAndHabits()
    {
        var seen = Encounter(EncounterOutcome.Kill, 500, 0, 0);
        seen.TimeToFirstShot = 0.3;
        seen.PreAimHeight = -4;
        seen.Headshot = true;
        (seen.TrackingSeconds, seen.TrackingOnTarget, seen.TrackingLag) = (1f, 0.5f, -1f);
        var flashed = Encounter(EncounterOutcome.Death, 500, 0, 0);
        flashed.TimeToFirstShot = 2.0;
        flashed.BlindSeconds = 1.8f;
        flashed.Flags = 1 << (int)AimCategory.SlowReaction;
        flashed.PreAimHeight = -60;
        (flashed.TrackingSeconds, flashed.TrackingOnTarget, flashed.TrackingLag) = (2f, 1f, 3f);

        var stats = GloriaReadModel.Tally([seen, flashed]);

        Assert.Equal(2, stats.Encounters);
        Assert.Equal(1, stats.Flashed);
        Assert.Equal(1, stats.Judged);
        Assert.Equal(0.3, stats.MedianTimeToFirstShot);
        Assert.Equal(0, stats.HabitCounts[(int)AimCategory.SlowReaction]);
        Assert.Equal(1, stats.Clean);
        Assert.Equal(1, stats.HeadLevel);
        Assert.Equal(1, stats.HeadLevelKnown);
        Assert.Equal(1, stats.HeadshotKills);
        Assert.Equal(1, stats.HeadshotKnown);
        Assert.Equal((1, 0.5, -1), (stats.TrackingSeconds, stats.TrackingOnTargetSeconds, stats.MedianTrackingLag));
        // The duel still counts as lost.
        Assert.Equal(1, stats.Deaths);
    }

    private static EncounterRecord Encounter(EncounterOutcome outcome, float distance, float player, float opponent) => new()
    {
        Outcome = outcome,
        DistanceAtFirstShot = distance,
        PlayerSpeedAtStart = player,
        OpponentSpeedAtStart = opponent,
        FirstShotWeapon = "ak47",
        OpponentWeapon = "m4a1",
        OpponentHealthAtStart = 100,
    };
}
