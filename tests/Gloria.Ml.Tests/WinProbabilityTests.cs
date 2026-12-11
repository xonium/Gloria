using Gloria.Core.Strategies;
using Gloria.Ml.WinProbability;
using Microsoft.ML.Data;

namespace Gloria.Ml.Tests;

public class WinProbabilityTests
{
    /// <summary>
    /// Snapshots of rounds in eight demos where the Terrorists win more often the more of them are alive against the
    /// CTs; every other feature is noise.
    /// </summary>
    private static List<WinStateRow> Rows()
    {
        var random = new Random(7);
        var rows = new List<WinStateRow>();
        for (var demo = 0; demo < 8; demo++)
        {
            for (var round = 0; round < 40; round++)
            {
                var tAlive = random.Next(1, 6);
                var ctAlive = random.Next(1, 6);
                var tWon = random.NextDouble() < 0.5 + 0.2 * (tAlive - ctAlive);
                for (var s = 0; s < 10; s++)
                {
                    var values = new float[WinState.Count];
                    for (var f = 0; f < values.Length; f++)
                        values[f] = (float)random.NextDouble();
                    values[3] = tAlive;
                    values[4] = ctAlive;
                    rows.Add(new WinStateRow { Label = tWon, Weight = 0.1f, Group = demo.ToString(), Values = values });
                }
            }
        }

        return rows;
    }

    [Fact]
    public void TheRowsVector_HasEveryFeature()
    {
        var column = SchemaDefinition.Create(typeof(WinStateRow))[nameof(WinStateRow.Values)];
        var size = ((VectorDataViewType)column.ColumnType).Size;

        Assert.Equal(WinState.Count, size);
    }

    [Fact]
    public void Model_GivesTheSideWithMorePlayersAliveTheBetterChance()
    {
        var model = WinProbabilityTrainer.Train(Rows(), rounds: 320);
        float[] With(int tAlive, int ctAlive)
        {
            var values = Enumerable.Repeat(0.5f, WinState.Count).ToArray();
            values[3] = tAlive;
            values[4] = ctAlive;
            return values;
        }

        var p = model.TerroristWin([With(5, 1), With(1, 5)]);

        Assert.True(p[0] > 0.7, $"5 against 1: {p[0]:0.00}");
        Assert.True(p[1] < 0.3, $"1 against 5: {p[1]:0.00}");
    }

    [Fact]
    public void Evaluation_LeavesEachDemoOut_AndBeatsChance()
    {
        var evaluation = WinProbabilityTrainer.Evaluate(Rows());

        Assert.Equal(8, evaluation.Folds.Folds.Count);
        Assert.True(evaluation.Auc > 0.7, $"AUC {evaluation.Auc:0.00}");
        Assert.True(evaluation.Brier < 0.25, $"Brier {evaluation.Brier:0.00}");
        Assert.Equal(evaluation.Folds.Folds.Sum(f => f.Scores.Rows), evaluation.Calibration.Sum(b => b.Snapshots));
    }

    [Fact]
    public void SavedModel_LoadsAndPredictsTheSame()
    {
        var model = WinProbabilityTrainer.Train(Rows(), rounds: 320);
        var folder = Path.Combine(Path.GetTempPath(), $"gloria-winprob-{Guid.NewGuid():N}");
        try
        {
            model.Save(folder);
            var loaded = WinProbabilityModel.Load(folder);
            var sample = Rows().Take(5).Select(r => r.Values).ToList();

            Assert.NotNull(loaded);
            Assert.Equal(320, loaded.Manifest.Rounds);
            Assert.Equal(model.TerroristWin(sample), loaded.TerroristWin(sample));
            Assert.Null(WinProbabilityModel.Load(Path.Combine(folder, "missing")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
