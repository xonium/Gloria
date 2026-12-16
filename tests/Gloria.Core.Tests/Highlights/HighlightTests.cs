using System.Numerics;
using Gloria.Core.Analysis;
using Gloria.Core.Highlights;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Core.Tests.Highlights;

public class HighlightTests
{
    private const int Rate = 64;
    private const ulong Me = 1, Mate = 2;

    private static ReplayPlayer Player(ulong id, Team team) =>
        new(id, team, [0], [0], [0], [0], [100], [ReplayFlags.Present | ReplayFlags.Alive], []);

    /// <summary>A 5v5 round: the player and four mates on CT, opponents 11 to 15 on T.</summary>
    private static RoundReplay Round(params ReplayKill[] kills) => new(
        Rate, 0, 0, 10000, 4, 1,
        [
            Player(Me, Team.CounterTerrorist), Player(Mate, Team.CounterTerrorist), Player(3, Team.CounterTerrorist),
            Player(4, Team.CounterTerrorist), Player(5, Team.CounterTerrorist),
            .. Enumerable.Range(11, 5).Select(i => Player((ulong)i, Team.Terrorist)),
        ],
        kills,
        [],
        []);

    private static ReplayKill Kill(double seconds, ulong victim, ulong? by = Me, string weapon = "ak47", bool hs = false) =>
        new((int)(seconds * Rate), victim, by, weapon, hs, Vector3.Zero);

    [Fact]
    public void KillsMoreThanTheGapApartAreTwoChains()
    {
        var chains = KillChainFinder.From(Round(
            Kill(10, 11), Kill(12, 12),
            Kill(30, 13), Kill(35.5, 14, hs: true)), demo: 4, round: 9).ToList();

        Assert.Equal(2, chains.Count);
        Assert.All(chains, c => Assert.Equal((4, 9, Me, HighlightKind.MultiFrag), (c.Demo, c.Round, c.Killer, c.Kind)));
        Assert.Equal([2, 2], chains.Select(c => c.Kills.Count));
        Assert.Equal(1, chains[1].Headshots);
    }

    [Fact]
    public void ALoneKillIsNoChain()
    {
        Assert.Empty(KillChainFinder.From(Round(Kill(10, 11), Kill(20, 12)), 1, 1));
    }

    [Fact]
    public void TeamKillsSuicidesAndTheWorldDontCount()
    {
        var chains = KillChainFinder.From(Round(
            Kill(10, 11),
            Kill(10.5, Mate),
            Kill(11, Me),
            Kill(11.5, 12, by: null, weapon: "world"),
            Kill(12, 13, weapon: "hegrenade")), 1, 1).ToList();

        var chain = Assert.Single(chains);
        Assert.Equal([11ul, 13ul], chain.Kills.Select(k => k.Victim));
        Assert.Equal(["ak47", "hegrenade"], chain.Weapons.Order());
    }

    [Fact]
    public void KillingAllFiveIsOneAce_HoweverFarApart()
    {
        var chains = KillChainFinder.From(Round(
            Kill(10, 11), Kill(11, 12), Kill(40, 13), Kill(41, 14), Kill(80, 15)), 1, 1).ToList();

        var ace = Assert.Single(chains);
        Assert.Equal(HighlightKind.Ace, ace.Kind);
        Assert.Equal(5, ace.Kills.Count);
        Assert.Equal(10 * Rate, ace.FirstTick);
        Assert.Equal(80 * Rate, ace.LastTick);
    }

    [Fact]
    public void FourKillsAndAMatesKillIsNoAce()
    {
        var chain = Assert.Single(KillChainFinder.From(Round(
            Kill(10, 11), Kill(11, 12), Kill(12, 13), Kill(13, 14), Kill(14, 15, by: Mate)), 1, 1));
        Assert.Equal(HighlightKind.MultiFrag, chain.Kind);
        Assert.Equal(4, chain.Kills.Count);
    }

    [Fact]
    public void Damage_CountsFromTheFirstHitOnAVictim()
    {
        var chain = Assert.Single(KillChainFinder.From(Round(Kill(10, 11), Kill(12, 12)), 1, 1));
        var damage = ChainDamage.Of(chain,
        [
            new DamageHit(2 * Rate, 11, 50),          // Too early: more than the lead before the first kill.
            new DamageHit(9 * Rate, 13, 30),          // Another opponent, before the span starts.
            new DamageHit(9 * Rate + 32, 11, 30),     // The first hit on a victim starts the span…
            new DamageHit(10 * Rate, 11, 70),
            new DamageHit(10 * Rate, 11, 70),         // …a hit seen by two encounters counts once…
            new DamageHit(11 * Rate, 13, 20),         // …and another opponent inside it counts.
            new DamageHit(12 * Rate, 12, 100),
        ], Rate);

        Assert.Equal(9 * Rate + 32, damage.SpanStartTick);
        Assert.Equal(30 + 70 + 20 + 100, damage.Damage);
        Assert.Equal(2.5, damage.SpanSeconds(chain, Rate));
    }

    [Fact]
    public void Damage_WithoutHitsSpansTheKills()
    {
        var chain = Assert.Single(KillChainFinder.From(Round(Kill(10, 11), Kill(12, 12)), 1, 1));
        var damage = ChainDamage.Of(chain, [], Rate);
        Assert.Equal((0, 10 * Rate), (damage.Damage, damage.SpanStartTick));
    }

    [Fact]
    public void Ranking_KillsBeatSpeed_ThenDamagePerSecond()
    {
        var slow4k = new HighlightScore(HighlightKind.MultiFrag, 4, 0, Damage: 400, SpanSeconds: 20);
        var fast3k = new HighlightScore(HighlightKind.MultiFrag, 3, 0, Damage: 300, SpanSeconds: 1);
        var slow3k = new HighlightScore(HighlightKind.MultiFrag, 3, 0, Damage: 300, SpanSeconds: 6);
        var ace = new HighlightScore(HighlightKind.Ace, 5, 0, Damage: 500, SpanSeconds: 60);
        var flick = new HighlightScore(HighlightKind.Flick, 1, 1, FlickDegrees: 40, FlickSeconds: 0.1);

        Assert.Equal([ace, slow4k, fast3k, slow3k, flick],
            new[] { flick, slow3k, fast3k, slow4k, ace }.Order(HighlightScore.BestFirst));
    }

    [Fact]
    public void Ranking_SameTickKillsArentInfinitelyFast()
    {
        Assert.Equal(400, new HighlightScore(HighlightKind.MultiFrag, 2, 0, Damage: 200, SpanSeconds: 0).DamagePerSecond);
    }

    [Fact]
    public void Ranking_FasterFlicksFirst_ThenHeadshots()
    {
        var wide = new HighlightScore(HighlightKind.Flick, 1, 0, FlickDegrees: 60, FlickSeconds: 0.2);
        var quick = new HighlightScore(HighlightKind.Flick, 1, 0, FlickDegrees: 20, FlickSeconds: 0.1);
        var quickHs = quick with { Headshots = 1 };

        Assert.Equal([wide, quickHs, quick], new[] { quick, wide, quickHs }.Order(HighlightScore.BestFirst));
    }

    [Fact]
    public void FlickSeconds_RunFromTheLastWideErrorToTheShot()
    {
        // 30° off until tick 1009, then 7° closer each tick (23°, 16°, 9°, 2°) onto the body; the shot fires at 1020
        // (view from 1019). The last tick 15° or more off is 1011.
        var error = Enumerable.Range(0, 40).Select(i => i < 10 ? 30f : i < 14 ? 30f - (i - 9) * 7f : 0f).ToArray();
        var zeros = new float[40];
        var trace = new EncounterTrace(1000, Rate, zeros, zeros, error, zeros, zeros, []);

        Assert.Equal((1019 - 1011) / (double)Rate, HighlightThresholds.FlickSeconds(trace, 1020));

        // Never 15° off before the shot: no flick to time.
        Assert.Null(HighlightThresholds.FlickSeconds(trace with { BodyError = zeros }, 1020));
    }

    [Theory]
    [InlineData(true, true, false, 30f, 0.2, 0.5f, true)]
    [InlineData(false, true, false, 30f, 0.2, 0.5f, false)] // Not a kill.
    [InlineData(true, false, false, 30f, 0.2, 0.5f, false)] // First shot missed.
    [InlineData(true, true, true, 30f, 0.2, 0.5f, false)] // Flashed.
    [InlineData(true, true, false, 10f, 0.2, 0.5f, false)] // A small turn.
    [InlineData(true, true, false, 30f, 0.5, 0.5f, false)] // Too slow.
    [InlineData(true, true, false, 30f, 0, 0.5f, false)] // No turn seen: the crosshair rested.
    [InlineData(true, true, false, 30f, 0.2, 2f, false)] // Went past and came back.
    public void Flick_NeedsAFastWideTurnAndAHit(bool kill, bool hit, bool flashed, float degrees, double seconds, float overshoot, bool expected)
    {
        Assert.Equal(expected, HighlightThresholds.IsFlick(kill, hit, flashed, degrees, seconds, overshoot));
    }
}
