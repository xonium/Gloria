using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Tests.Fixtures;

namespace Gloria.Core.Tests.Replays;

public class RoundReplayBuilderTests
{
    private const ulong Ct = 1, T = 2, Other = 3;
    private const int Rate = SyntheticDemoBuilder.TickRate;

    private static SyntheticDemoBuilder TwoPlayers() => new SyntheticDemoBuilder()
        .Player(Ct, Team.CounterTerrorist, new Vector3(0, 0, 0))
        .Player(T, Team.Terrorist, new Vector3(1000, 0, 0))
        .Round(100, 200, 1000);

    [Fact]
    public void Samples_RunFromTheRoundStart_PastItsEnd()
    {
        var demo = TwoPlayers().Build(2000);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.Equal(100, replay.StartTick);
        Assert.Equal(RoundReplay.DefaultSampleInterval, replay.SampleInterval);
        Assert.Equal(1000 + (int)(RoundReplay.TailSeconds * Rate), replay.LastTick);
        Assert.Equal(replay.SampleCount, replay.Players[0].X.Length);
    }

    [Fact]
    public void Samples_StopAtTheEndOfTheDemo()
    {
        var demo = TwoPlayers().Build(1050);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.True(replay.LastTick <= 1050);
        Assert.True(replay.LastTick > 1040);
    }

    [Fact]
    public void Players_AreSortedCtFirst_WithPositionsAndYaw()
    {
        var demo = TwoPlayers()
            .Animate(T, 0, 2000, t => new SyntheticDemoBuilder.Pose(Position: new Vector3(1000 + t, 50, 8), Yaw: 90))
            .Build(1500);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.Equal([Ct, T], replay.Players.Select(p => p.SteamId));
        var t = replay.Players[1];
        Assert.Equal(Team.Terrorist, t.Team);
        var sample = 10;
        Assert.Equal(1000 + replay.TickAt(sample), t.X[sample]);
        Assert.Equal(50, t.Y[sample]);
        Assert.Equal(8, t.Z[sample]);
        Assert.Equal(90, t.Yaw[sample]);
        Assert.True(t.Has(sample, ReplayFlags.Present | ReplayFlags.Alive));
        Assert.Equal("ak47", t.Weapons[0].Weapon);
    }

    [Fact]
    public void Kills_KeepWhereTheVictimDied_AndTheVictimIsDeadAfterwards()
    {
        var demo = TwoPlayers()
            .Death(500, T, Ct, "m4a1_silencer", headshot: true)
            .Death(50, Ct, T)
            .Build(1500);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        var kill = Assert.Single(replay.Kills);
        Assert.Equal(new ReplayKill(500, T, Ct, "m4a1_silencer", true, new Vector3(1000, 0, 0)), kill);

        var t = replay.Players[1];
        var after = (int)replay.SampleOf(520);
        Assert.False(t.Has(after, ReplayFlags.Alive));
        Assert.Equal(0, t.Health[after]);
        Assert.Equal("", t.Weapons[^1].Weapon);
    }

    [Fact]
    public void Utility_PairsStartsWithEnds_AndFillsInMissingEnds()
    {
        var at = new Vector3(10, 20, 30);
        var demo = TwoPlayers()
            .Event(new GrenadeEvent(300, T, GrenadeKind.Smoke, GrenadePhase.Start, 7, at))
            .Event(new GrenadeEvent(400, T, GrenadeKind.Smoke, GrenadePhase.Start, 8, at))
            .Event(new GrenadeEvent(900, null, GrenadeKind.Smoke, GrenadePhase.End, 7, at))
            .Event(new GrenadeEvent(450, Ct, GrenadeKind.Flash, GrenadePhase.Start, 9, at))
            .Event(new GrenadeEvent(460, Ct, GrenadeKind.Fire, GrenadePhase.Start, 10, at))
            .Event(new GrenadeEvent(30, Ct, GrenadeKind.HE, GrenadePhase.Start, 11, at))
            .Build(3000);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.Equal(4, replay.Utility.Count);
        Assert.Contains(new ReplayUtility(GrenadeKind.Smoke, T, at, 300, 900), replay.Utility);
        Assert.Contains(new ReplayUtility(GrenadeKind.Flash, Ct, at, 450, 450), replay.Utility);

        // A missing end gets the usual duration, cut at the last sample; the HE before the round is left out.
        Assert.Contains(new ReplayUtility(GrenadeKind.Smoke, T, at, 400, replay.LastTick), replay.Utility);
        var fire = replay.Utility.Single(u => u.Kind == GrenadeKind.Fire);
        Assert.Equal(460 + (int)(RoundReplayBuilder.FireSeconds * Rate), fire.EndTick);
    }

    [Fact]
    public void Bomb_FollowsItsCarrier_AndKeepsThePlant()
    {
        var site = new Vector3(500, 500, 0);
        var demo = TwoPlayers()
            .Animate(T, 0, 700, _ => new SyntheticDemoBuilder.Pose(HasBomb: true))
            .Event(new BombEvent(700, T, BombAction.Planted, site, 'A'))
            .Build(1500);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        var t = replay.Players[1];
        Assert.True(t.Has((int)replay.SampleOf(600), ReplayFlags.HasBomb));
        Assert.False(t.Has((int)replay.SampleOf(720), ReplayFlags.HasBomb));
        Assert.Equal(new ReplayBomb(700, BombAction.Planted, T, site, 'A', false), Assert.Single(replay.Bomb));
    }

    [Fact]
    public void BombState_FollowsDropsPlantsAndDefuses()
    {
        var dropped = new Vector3(100, 0, 0);
        var site = new Vector3(500, 500, 0);
        var demo = TwoPlayers()
            .Event(new BombEvent(300, T, BombAction.Dropped, dropped))
            .Event(new BombEvent(350, T, BombAction.PickedUp, null))
            .Event(new BombEvent(400, T, BombAction.Planted, site, 'B'))
            .Event(new BombEvent(600, Ct, BombAction.BeginDefuse, site, 'B', HasKit: true))
            .Event(new BombEvent(920, Ct, BombAction.Defused, site, 'B'))
            .Build(1500);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.Equal(BombStateKind.Carried, BombState.At(replay, 250).Kind);
        Assert.Equal((BombStateKind.Dropped, dropped), (BombState.At(replay, 320).Kind, BombState.At(replay, 320).Position));
        Assert.Equal(BombStateKind.Carried, BombState.At(replay, 360).Kind);

        var planted = BombState.At(replay, 400 + 5 * Rate);
        Assert.Equal((BombStateKind.Planted, site, 'B'), (planted.Kind, planted.Position, planted.Site));
        Assert.Equal(BombState.TimerSeconds - 5, planted.SecondsLeft);
        Assert.Equal((Ct, true), (BombState.At(replay, 700).Defuser, BombState.At(replay, 700).DefuserHasKit));
        Assert.Equal(BombStateKind.Defused, BombState.At(replay, 1000).Kind);
    }

    [Fact]
    public void Spectators_AreLeftOut()
    {
        var demo = TwoPlayers().Player(Other, Team.Spectator, Vector3.Zero).Build(1500);
        var replay = RoundReplayBuilder.Build(demo, demo.Rounds[0]);

        Assert.Equal(2, replay.Players.Count);
    }
}
