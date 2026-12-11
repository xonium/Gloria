using Gloria.Core.Ingestion;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>A player going from one bombsite to the other.</summary>
/// <param name="Role">Index into the recording's roles.</param>
/// <param name="Left">When the player was last at <paramref name="From"/>, in seconds after the freeze end.</param>
/// <param name="Arrived">When they reached <paramref name="To"/>.</param>
public readonly record struct Rotation(int Role, char From, char To, float Left, float Arrived);

/// <summary>
/// How often the other side rotated in a strategy's rounds, and how the strategy did either way.
/// </summary>
/// <param name="Toward">The site the rotations counted go to (the strategy's plant site); null counts any rotation.</param>
/// <param name="Rounds">Rounds with the other side's paths.</param>
/// <param name="Rotated">Rounds where at least one of them rotated.</param>
/// <param name="WonRotated">Of <paramref name="Rotated"/>, the rounds the strategy's side won.</param>
/// <param name="WonNotRotated">Of the other rounds, the ones the strategy's side won.</param>
/// <param name="MedianLeft">When the first player left for the other site, median over the rounds with a rotation.</param>
/// <param name="MeanRotators">How many players rotated, on average, in the rounds with a rotation.</param>
public sealed record RotationStats(
    char? Toward, int Rounds, int Rotated, int WonRotated, int WonNotRotated, float? MedianLeft, double MeanRotators);

/// <summary>
/// What the other side most often did against a strategy, from all of the strategy's rounds, won or lost: its most
/// typical paths and utility (a <see cref="StrategyPlan"/> like the strategy's own), where each player started, who
/// rotated in that typical response, and how often anyone rotated over all the rounds.
/// </summary>
/// <param name="Side">The other side.</param>
/// <param name="Setup">The response's name, as <see cref="StrategyNamer"/> would name it on its own.</param>
/// <param name="Starts">Each role's first site, or null for a player who held neither (mid, or died first).</param>
/// <param name="Rotations">Rotations in the typical response.</param>
public sealed record StrategyResponse(
    Team Side,
    StrategyPlan Plan,
    string Setup,
    IReadOnlyList<char?> Starts,
    IReadOnlyList<Rotation> Rotations,
    RotationStats Stats);

/// <summary>Builds a strategy's <see cref="StrategyResponse"/> from its rounds' <see cref="StrategyRound.Opponents"/>.</summary>
public static class ResponseSynthesizer
{
    public static StrategyResponse? Of(IReadOnlyList<StrategyRound> rounds, StrategyPlan plan, Team side, SiteCenters sites)
    {
        var other = side == Team.Terrorist ? Team.CounterTerrorist : Team.Terrorist;
        var theirs = rounds
            .Where(r => r.Opponents is { Roles.Count: > 0 })
            .Select(r => r with { Side = other, Won = !r.Won, Recording = r.Opponents!, Opponents = null, ExpectedWin = null })
            .ToList();
        if (theirs.Count == 0)
            return null;

        var medoid = Enumerable.Range(0, theirs.Count)
            .MinBy(a => theirs.Sum(b => StrategyDistance.Between(theirs[a], b)));
        var response = PlanSynthesizer.Synthesize(theirs, medoid, "", fromWinners: false);
        var prefix = other == Team.Terrorist ? "T" : "CT";
        var roles = response.Recording.Roles.Select((role, i) => role with { Name = $"{prefix} {i + 1}" }).ToList();
        response = response with { Recording = response.Recording with { Roles = roles } };
        var setup = StrategyNamer.Name(response, other, sites);
        response = response with { Recording = response.Recording with { Name = setup } };

        var toward = side == Team.Terrorist ? plan.PlantSite : null;
        return new StrategyResponse(
            other,
            response,
            setup,
            roles.Select(r => RotationFinder.Visits(r, sites).FirstOrDefault().Site is var s and not '\0' ? s : (char?)null).ToList(),
            RotationFinder.Of(response.Recording, sites),
            Stats(rounds, sites, toward));
    }

    private static RotationStats Stats(IReadOnlyList<StrategyRound> rounds, SiteCenters sites, char? toward)
    {
        int counted = 0, rotated = 0, wonRotated = 0, wonNot = 0;
        var firstLeft = new List<float>();
        var rotators = new List<int>();
        foreach (var round in rounds)
        {
            if (round.Opponents is not { } opponents)
                continue;
            counted++;
            var rotations = RotationFinder.Of(opponents, sites).Where(r => toward is null || r.To == toward).ToList();
            if (rotations.Count == 0)
            {
                if (round.Won)
                    wonNot++;
                continue;
            }

            rotated++;
            if (round.Won)
                wonRotated++;
            firstLeft.Add(rotations.Min(r => r.Left));
            rotators.Add(rotations.Select(r => r.Role).Distinct().Count());
        }

        return new RotationStats(
            toward,
            counted,
            rotated,
            wonRotated,
            wonNot,
            firstLeft.Count > 0 ? SiteCenters.Middle(firstLeft) : null,
            rotators.Count > 0 ? rotators.Average() : 0);
    }
}

/// <summary>
/// Finds when players went from one bombsite to the other. A player is at a site while within
/// <see cref="StrategyNamer.OnSite"/> units of it (the nearer one) for at least <see cref="Dwell"/> seconds; a short
/// stop elsewhere between two stays at the same site doesn't end the stay.
/// </summary>
public static class RotationFinder
{
    /// <summary>A stay at a site shorter than this is passing through.</summary>
    public const float Dwell = 1.5f;

    /// <summary>
    /// A first stay that starts at the freeze end and is shorter than this is the walk out of a spawn near a site, not a
    /// position held there.
    /// </summary>
    public const float SpawnWalk = 8f;

    public static IReadOnlyList<Rotation> Of(TacticRecording recording, SiteCenters sites) =>
        recording.Roles
            .SelectMany((role, i) => Of(role, i, sites))
            .OrderBy(r => r.Left)
            .ToList();

    private static IEnumerable<Rotation> Of(TacticRole role, int index, SiteCenters sites)
    {
        var visits = Visits(role, sites);
        for (var i = 1; i < visits.Count; i++)
            yield return new Rotation(index, visits[i - 1].Site, visits[i].Site, visits[i - 1].Until, visits[i].From);
    }

    /// <summary>The role's stays at a site, in order; two in a row are always at different sites.</summary>
    public static IReadOnlyList<(char Site, float From, float Until)> Visits(TacticRole role, SiteCenters sites)
    {
        var runs = new List<(char Site, float From, float Until)>();
        char? current = null;
        var start = 0;
        for (var i = 0; i <= role.X.Length; i++)
        {
            char? site = i < role.X.Length && !float.IsNaN(role.X[i])
                ? sites.Near(new System.Numerics.Vector3(role.X[i], role.Y[i], role.Z[i]), StrategyNamer.OnSite)
                : null;
            if (site == current)
                continue;
            if (current is { } c && (i - start) * TacticRecording.SampleSeconds >= Dwell)
                runs.Add((c, start * TacticRecording.SampleSeconds, (i - 1) * TacticRecording.SampleSeconds));
            current = site;
            start = i;
        }

        if (runs.Count > 0 && runs[0].From == 0 && runs[0].Until - runs[0].From < SpawnWalk)
            runs.RemoveAt(0);

        var visits = new List<(char Site, float From, float Until)>();
        foreach (var run in runs)
        {
            if (visits.Count > 0 && visits[^1].Site == run.Site)
                visits[^1] = (run.Site, visits[^1].From, run.Until);
            else
                visits.Add(run);
        }

        return visits;
    }
}
