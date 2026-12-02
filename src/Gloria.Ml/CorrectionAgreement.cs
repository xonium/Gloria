using Gloria.Core.Classification;

namespace Gloria.Ml;

/// <summary>One user verdict to check a classifier against.</summary>
public sealed record CorrectedLabel(EncounterFeatures Features, AimCategory Category, bool Value);

/// <summary>How many of the user's verdicts a classifier agrees with.</summary>
public readonly record struct Agreement(int Agreed, int Total)
{
    public double Rate => Total == 0 ? 0 : (double)Agreed / Total;

    public override string ToString() => $"{Agreed} of {Total}";

    public static Agreement Of(IAimClassifier classifier, IReadOnlyList<CorrectedLabel> labels)
    {
        if (labels.Count == 0)
            return new Agreement(0, 0);

        var results = classifier.Classify(labels.Select(l => l.Features).ToList());
        var agreed = labels.Where((l, i) => results[i][l.Category].Flagged == l.Value).Count();
        return new Agreement(agreed, labels.Count);
    }
}

/// <summary>
/// How well a model retrained on the user's verdicts agrees with verdicts it has not seen. A model always agrees
/// with what it was trained on, so that says nothing about whether retraining helped.
/// </summary>
public static class HeldOutAgreement
{
    public const int MaxFolds = 5;

    /// <summary>
    /// Splits the corrected encounters into up to <see cref="MaxFolds"/> folds, by demo when the verdicts are spread
    /// over several demos (so both sides of a duel stay together) and by encounter otherwise. For each fold a model
    /// is trained without it and asked about its verdicts. <paramref name="current"/> is asked about the same
    /// verdicts; if it was itself trained on some of them, the comparison favors it, which errs towards keeping it.
    /// </summary>
    public static (Agreement Retrained, Agreement Current) Of(
        IReadOnlyList<TrainingEncounter> encounters,
        IAimClassifier current,
        AimTrainingOptions? options = null)
    {
        var training = (options ?? new AimTrainingOptions()) with { Evaluation = EvaluationMode.None };
        var corrected = encounters.Where(e => e.Corrections is { Count: > 0 }).ToList();
        var demos = corrected.Select(e => e.DemoHash).Distinct().Order(StringComparer.Ordinal).ToList();
        var byDemo = demos.Count >= 2;
        var foldCount = Math.Min(MaxFolds, byDemo ? demos.Count : corrected.Count);

        var retrained = new Agreement(0, 0);
        var all = new List<CorrectedLabel>();
        for (var fold = 0; fold < foldCount; fold++)
        {
            var held = byDemo
                ? corrected.Where(e => demos.IndexOf(e.DemoHash) % foldCount == fold).ToHashSet()
                : corrected.Where((_, i) => i % foldCount == fold).ToHashSet();
            var heldDemos = held.Select(e => e.DemoHash).ToHashSet();
            var rest = encounters.Where(e => byDemo ? !heldDemos.Contains(e.DemoHash) : !held.Contains(e)).ToList();
            var labels = held
                .SelectMany(e => e.Corrections!.Select(c => new CorrectedLabel(e.Features, c.Key, c.Value)))
                .ToList();
            if (labels.Count == 0 || rest.Count == 0)
                continue;

            var score = Agreement.Of(new MlAimClassifier(new AimModelTrainer(training).Train(rest)), labels);
            retrained = new Agreement(retrained.Agreed + score.Agreed, retrained.Total + score.Total);
            all.AddRange(labels);
        }

        return (retrained, Agreement.Of(current, all));
    }
}
