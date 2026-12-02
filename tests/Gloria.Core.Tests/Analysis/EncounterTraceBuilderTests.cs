using Gloria.Core.Analysis;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Tests.Fixtures;
using static Gloria.Core.Tests.Fixtures.Scenarios;

namespace Gloria.Core.Tests.Analysis;

public class EncounterTraceBuilderTests
{
    [Fact]
    public void ATrace_StartsHalfASecondEarly_AndRecordsTheShotsTheDamageAndTheDeath()
    {
        var demo = Duel()
            .AimPath(A, B, (100, 20), (110, 0))
            .Spotted(B, by: A, 100, 130)
            .Fire(106, A)
            .Fire(112, A).Hurt(112, B, A, damage: 100, healthAfter: 0).Death(112, B, A, headshot: true)
            .Build(300);
        var encounter = new Encounter(1, A, B, 100, 112, EncounterOutcome.Kill);

        var trace = EncounterTraceBuilder.Build(demo, encounter);

        Assert.NotNull(trace);
        Assert.Equal(100 - (int)(EncounterTraceBuilder.LeadSeconds * SyntheticDemoBuilder.TickRate), trace.StartTick);
        Assert.Equal(112 - trace.StartTick + 1, trace.Count);
        Assert.Equal(SyntheticDemoBuilder.TickRate, trace.TickRate);

        // 20 degrees off when the opponent appears, on the chest by the time of the kill.
        Assert.InRange(MathF.Abs(trace.ErrorX[trace.IndexOf(100)]), 19f, 21f);
        Assert.InRange(MathF.Abs(trace.ErrorX[trace.IndexOf(111)]), 0f, 0.5f);
        Assert.InRange(trace.Distance[0], 990f, 1010f);
        Assert.All(trace.Speed, s => Assert.Equal(0f, s));

        Assert.Equal([(106, false), (112, true)], trace.Shots.Select(s => (s.Tick, s.Hit)));
        Assert.Equal(100, trace.Shots[1].Damage);
        Assert.Equal("ak47", trace.Shots[1].Weapon);

        var scene = trace.Scene;
        Assert.NotNull(scene);
        Assert.Equal(Team.CounterTerrorist, scene.OpponentTeam);
        Assert.Equal(new TraceDeath(112, true, "ak47", true), scene.Death);
        Assert.Equal(new TraceDamage(112, true, "ak47", 100, 2), Assert.Single(scene.Damage));
        Assert.Equal("ak47", TraceScene.WeaponAt(scene.PlayerWeapons, 110));
        Assert.Equal(100, scene.PlayerHealth[^1]);
    }

    [Fact]
    public void NoTrace_WhenThePlayerHasNoStateInTheEncounter()
    {
        var demo = Duel().Build(300);

        Assert.Null(EncounterTraceBuilder.Build(demo, new Encounter(1, 99, B, 100, 112, EncounterOutcome.Disengage)));
    }
}
