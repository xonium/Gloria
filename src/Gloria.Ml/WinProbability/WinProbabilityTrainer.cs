using Gloria.Core.Strategies;
using Microsoft.ML;

namespace Gloria.Ml.WinProbability;

/// <summary>Predicted against actual win rate for one band of predictions.</summary>
public sealed record CalibrationBin(double From, double To, int Snapshots, double Predicted, double Actual);

/// <summary>How the model did on demos it hadn't seen (leave one demo out).</summary>
public sealed record WinProbabilityEvaluation(CrossValidationSummary Folds, double? Auc, double? Brier, IReadOnlyList<CalibrationBin> Calibration);

/// <summary>
/// Trains the win-probability model: FastTree on every snapshot of every round (<see cref="WinState"/>), labelled with
/// whether the Terrorists won, each round weighing the same.
/// </summary>
public static class WinProbabilityTrainer
{
    /// <summary>Fewer rounds than this make a model that mostly learns the demos it saw.</summary>
    public const int MinRounds = 300;

    private static readonly BinaryModelFitter Fitter = new(numberOfTrees: 60, numberOfLeaves: 6, minimumExampleCountPerLeaf: 400);

    /// <param name="sites">The bombsite centers of each map.</param>
    public static List<WinStateRow> Rows(IEnumerable<RoundStates> rounds, Func<string, SiteCenters> sites)
    {
        var rows = new List<WinStateRow>();
        foreach (var round in rounds)
        {
            var centers = sites(round.Map);
            var weight = 1f / round.Snapshots.Count;
            foreach (var snapshot in round.Snapshots)
            {
                rows.Add(new WinStateRow
                {
                    Label = round.Winner == Core.Ingestion.Team.Terrorist,
                    Weight = weight,
                    Group = round.Source.DemoId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Values = WinState.Features(snapshot, centers, round.HasEconomy),
                });
            }
        }

        return rows;
    }

    public static WinProbabilityModel Train(IReadOnlyList<WinStateRow> rows, int rounds, WinProbabilityEvaluation? evaluation = null)
    {
        var ml = new MLContext(seed: 1);
        var model = Fitter.Fit(ml, ml.Data.LoadFromEnumerable(rows), [nameof(WinStateRow.Values)], 0, 0);
        var manifest = new WinProbabilityManifest(
            WinProbabilityManifest.CurrentFormatVersion,
            WinState.SchemaVersion,
            DateTimeOffset.UtcNow,
            rounds,
            rows.Select(r => r.Group).Distinct().Count(),
            rows.Count,
            evaluation?.Auc,
            evaluation?.Brier);
        return new WinProbabilityModel(model, manifest);
    }

    /// <summary>Leave one demo out: train on the others, score the snapshots of the one left out.</summary>
    public static WinProbabilityEvaluation Evaluate(IReadOnlyList<WinStateRow> rows, int bins = 10)
    {
        var ml = new MLContext(seed: 1);
        var folds = new List<FoldScores>();
        var predictions = new List<(double Predicted, bool Won)>();
        foreach (var (heldOut, train, test) in CrossValidation.LeaveOneGroupOut(rows, r => r.Group))
        {
            if (train.Select(r => r.Label).Distinct().Count() < 2 || test.Count == 0)
                continue;
            var model = Fitter.Fit(ml, ml.Data.LoadFromEnumerable(train), [nameof(WinStateRow.Values)], 0, 0);
            var testView = ml.Data.LoadFromEnumerable(test);
            folds.Add(new FoldScores(heldOut, BinaryModelFitter.Evaluate(ml, model, testView)));
            var scored = ml.Data.CreateEnumerable<Scored>(model.Transform(testView), reuseRowObject: false);
            predictions.AddRange(scored.Select(s => ((double)s.Probability, s.Label)));
        }

        double? auc = null, brier = null;
        if (predictions.Count > 0)
        {
            brier = predictions.Average(p => Math.Pow(p.Predicted - (p.Won ? 1 : 0), 2));
            auc = Auc(predictions);
        }

        var calibration = Enumerable.Range(0, bins)
            .Select(b =>
            {
                double from = b / (double)bins, to = (b + 1) / (double)bins;
                var inBin = predictions.Where(p => p.Predicted >= from && (p.Predicted < to || b == bins - 1)).ToList();
                return new CalibrationBin(from, to, inBin.Count,
                    inBin.Count == 0 ? double.NaN : inBin.Average(p => p.Predicted),
                    inBin.Count == 0 ? double.NaN : inBin.Average(p => p.Won ? 1.0 : 0.0));
            })
            .ToList();
        return new WinProbabilityEvaluation(new CrossValidationSummary(folds), auc, brier, calibration);
    }

    /// <summary>The area under the ROC curve over pooled predictions (rank statistic, ties averaged).</summary>
    private static double? Auc(List<(double Predicted, bool Won)> predictions)
    {
        var positives = predictions.Count(p => p.Won);
        var negatives = predictions.Count - positives;
        if (positives == 0 || negatives == 0)
            return null;

        var ranked = predictions.OrderBy(p => p.Predicted).ToList();
        var rankSum = 0d;
        for (var i = 0; i < ranked.Count;)
        {
            var j = i;
            while (j < ranked.Count && ranked[j].Predicted == ranked[i].Predicted)
                j++;
            var averageRank = (i + 1 + j) / 2.0;
            rankSum += averageRank * ranked.Skip(i).Take(j - i).Count(p => p.Won);
            i = j;
        }

        return (rankSum - positives * (positives + 1) / 2.0) / ((double)positives * negatives);
    }

    private sealed class Scored
    {
        public bool Label { get; set; }
        public float Probability { get; set; }
    }
}
