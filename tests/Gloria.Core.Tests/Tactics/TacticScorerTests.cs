using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Tactics;

namespace Gloria.Core.Tests.Tactics;

public class TacticScorerTests
{
    private const float Length = 20;

    /// <summary>Two Ts walking along +X and +Y at 200 u/s; one smokes at 8 s, the other flashes at 12 s.</summary>
    private static TacticRecording Plan(
        float shift = 0, Vector3 smokeOffset = default, float smokeDelay = 0, bool flash = true, bool secondPlayer = true)
    {
        var samples = (int)(Length / TacticRecording.SampleSeconds) + 1;
        TacticRole Walk(string name, ulong id, Vector3 direction)
        {
            float[] x = new float[samples], y = new float[samples], z = new float[samples];
            for (var i = 0; i < samples; i++)
            {
                var t = Math.Max(0, i * TacticRecording.SampleSeconds - shift);
                var p = direction * 200 * Math.Min(t, 10);
                (x[i], y[i], z[i]) = (p.X, p.Y, p.Z);
            }

            return new TacticRole(name, id, Team.Terrorist, x, y, z);
        }

        var roles = new List<TacticRole> { Walk("a", 1, Vector3.UnitX) };
        if (secondPlayer)
            roles.Add(Walk("b", 2, Vector3.UnitY));
        var utility = new List<TacticUtility>
        {
            new(0, GrenadeKind.Smoke, 8 + shift + smokeDelay, new Vector3(2000, 300, 0) + smokeOffset),
        };
        if (flash && secondPlayer)
            utility.Add(new(1, GrenadeKind.Flash, 12 + shift, new Vector3(0, 2200, 100)));
        return new TacticRecording("de_mirage", "test", Length, roles, utility);
    }

    [Fact]
    public void SameRun_Scores100()
    {
        var score = TacticScorer.Score(Plan(), Plan());

        Assert.Equal(100, score.Total, 6);
        Assert.All(score.Items, i => Assert.Equal(1, i.Points));
    }

    [Fact]
    public void SmokeFarOff_LosesItsShare()
    {
        var score = TacticScorer.Score(Plan(), Plan(smokeOffset: new Vector3(300, 0, 0)));

        Assert.Equal(0, score.Items[0].Points);
        Assert.Equal(100 - TacticScorer.UtilityPoints / 2, score.Total, 6);
    }

    [Fact]
    public void SmokeSlightlyLate_LosesPartOfItsShare()
    {
        var score = TacticScorer.Score(Plan(), Plan(smokeDelay: 2.5f));

        Assert.Equal(0.5, score.Items[0].Points, 6);
        Assert.Equal(2.5, score.Items[0].SecondsOff, 6);
    }

    [Fact]
    public void WholeRunLate_ScoresLow()
    {
        var score = TacticScorer.Score(Plan(), Plan(shift: 5));

        Assert.All(score.Items, i => Assert.Equal(0, i.Points));
        Assert.True(score.Total < 50, $"total {score.Total}");
    }

    [Fact]
    public void MissingGrenade_ScoresNothingForIt()
    {
        var score = TacticScorer.Score(Plan(), Plan(flash: false));

        Assert.Null(score.Items[1].Thrown);
        Assert.Equal(100 - TacticScorer.UtilityPoints / 2, score.Total, 6);
    }

    [Fact]
    public void MissingPlayer_ScoresNothingForTheirRole()
    {
        var score = TacticScorer.Score(Plan(), Plan(secondPlayer: false));

        Assert.Null(score.Roles[1].Attempt);
        Assert.Equal(50, score.Total, 6);
    }

    [Fact]
    public void OtherPlayers_TakeTheRolesInOrder()
    {
        var plan = Plan();
        var attempt = plan with { Roles = plan.Roles.Select(r => r with { SteamId = r.SteamId + 10 }).ToList() };

        Assert.Equal([0, 1], TacticScorer.MatchRoles(plan, attempt));
        Assert.Equal(100, TacticScorer.Score(plan, attempt).Total, 6);
    }
}
