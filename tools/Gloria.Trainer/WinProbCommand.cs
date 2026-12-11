using System.Globalization;
using System.Text;
using Gloria.Core.Classification;
using Gloria.Core.Ingestion;
using Gloria.Core.Strategies;
using Gloria.Data;
using Gloria.Data.Import;
using Gloria.Data.Queries;
using Gloria.Ml.WinProbability;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Trainer;

/// <summary>
/// Evaluates and trains the Strategies page's win-probability model (docs/strategies.md) on the demos in --demos and its
/// subfolders, pro demos included. They are imported into artifacts/training/strategies.db, which later runs reuse;
/// --db uses another database instead (the app's, say), read only. Writes winprob.md with the leave-one-demo-out scores,
/// the calibration and each map's strategies, and saves the model to artifacts/training/winprob/.
/// </summary>
public static class WinProbCommand
{
    public static async Task RunAsync(TrainerOptions options)
    {
        var dbPath = options.Database ?? Path.Combine(options.OutputDirectory, "strategies.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var factory = new FileDbContextFactory(dbPath);
        if (options.Database is null)
        {
            DatabaseInitializer.Migrate(factory);
            await ImportAsync(factory, options.DemoDirectory);
        }

        var read = new GloriaReadModel(factory, "");
        var corpus = await read.WinCorpusAsync();
        var rows = WinProbabilityTrainer.Rows(corpus.Rounds, m => corpus.Sites.GetValueOrDefault(m, SiteCenters.None));
        Console.WriteLine($"winprob: {corpus.Rounds.Count} rounds, {rows.Count} snapshots, {rows.Select(r => r.Group).Distinct().Count()} demos");
        if (corpus.Rounds.Count == 0)
            throw new TrainerException("No rounds with replays.");

        var evaluation = WinProbabilityTrainer.Evaluate(rows);
        var model = WinProbabilityTrainer.Train(rows, corpus.Rounds.Count, evaluation);
        var modelDir = Path.Combine(options.OutputDirectory, "winprob");
        model.Save(modelDir);

        var report = new StringBuilder();
        report.AppendLine("# Win-probability model");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"{corpus.Rounds.Count} rounds, {rows.Count} snapshots (every {WinState.StepSeconds} s), {model.Manifest.Demos} demos, feature schema {WinState.SchemaVersion}.");
        report.AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Leave one demo out, pooled: AUC {evaluation.Auc:F3}, Brier {evaluation.Brier:F3}. Per demo: AUC {evaluation.Folds.MeanAuc:F3} ± {evaluation.Folds.SdAuc:F3}.");
        report.AppendLine();
        report.AppendLine("| Predicted | Snapshots | Mean predicted | Terrorists won |");
        report.AppendLine("| --- | ---: | ---: | ---: |");
        foreach (var bin in evaluation.Calibration.Where(b => b.Snapshots > 0))
            report.AppendLine(CultureInfo.InvariantCulture, $"| {bin.From:P0}–{bin.To:P0} | {bin.Snapshots} | {bin.Predicted:P1} | {bin.Actual:P1} |");

        var freezeEnd = corpus.Rounds
            .Select(r => (Round: r, Features: WinState.Features(r.Snapshots[0], corpus.Sites.GetValueOrDefault(r.Map, SiteCenters.None), r.HasEconomy)))
            .ToList();
        var atStart = model.TerroristWin(freezeEnd.Select(f => f.Features).ToList());
        report.AppendLine();
        report.AppendLine("At the freeze end, by the Terrorists' buy against the CTs' (model on all rounds, so in-sample):");
        report.AppendLine();
        report.AppendLine("| T equipment | Rounds | Mean predicted | Terrorists won |");
        report.AppendLine("| --- | ---: | ---: | ---: |");
        foreach (var g in freezeEnd.Select((f, i) => (f.Round, P: atStart[i], Eq: f.Features[7] - f.Features[8]))
                     .GroupBy(x => x.Eq switch { < -10000 => "≤ −10k", < -3000 => "−10k to −3k", <= 3000 => "−3k to 3k", <= 10000 => "3k to 10k", _ => "≥ 10k" })
                     .OrderBy(g => g.Average(x => x.Eq)))
            report.AppendLine(CultureInfo.InvariantCulture, $"| {g.Key} more than CT | {g.Count()} | {g.Average(x => x.P):P1} | {g.Average(x => x.Round.Winner == Team.Terrorist ? 1.0 : 0.0):P1} |");

        report.AppendLine();
        report.AppendLine("## Strategies (full buys)");
        foreach (var map in await read.StrategyMapsAsync())
        {
            foreach (var side in new[] { Team.Terrorist, Team.CounterTerrorist })
            {
                var result = await read.StrategiesAsync(map.Map, side, BuyType.Full, model);
                report.AppendLine();
                report.AppendLine(CultureInfo.InvariantCulture, $"### {map.Map} {(side == Team.Terrorist ? "T" : "CT")}: {result.Book.Rounds.Count} rounds, baseline {result.Book.Baseline:P0}, {result.Book.Unclustered} unclustered");
                report.AppendLine();
                report.AppendLine("| Strategy | Rounds | Won | Smoothed | Expected | Win prob added |");
                report.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
                foreach (var s in result.Book.Strategies)
                    report.AppendLine(CultureInfo.InvariantCulture, $"| {s.Name} | {s.Stats.Rounds} | {s.Stats.WinRate:P0} | {s.Stats.SmoothedWinRate:P0} | {s.Stats.Expected:P0} | {s.Stats.WinProbabilityAdded:+0.00;-0.00} |");
            }
        }

        var reportPath = Path.Combine(options.OutputDirectory, "winprob.md");
        await File.WriteAllTextAsync(reportPath, report.ToString());
        Console.WriteLine($"winprob: AUC {evaluation.Auc:F3}, Brier {evaluation.Brier:F3}; model in {modelDir}, report in {reportPath}");
    }

    private static async Task ImportAsync(FileDbContextFactory factory, string folder)
    {
        var demos = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.dem", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [];
        var importer = new DemoImporter(factory, new DemoFileDemoParser(), new RuleBasedAimClassifier());
        Console.WriteLine($"winprob: importing {demos.Count} demos into {factory.Path} (version {importer.AnalysisVersionKey})");
        foreach (var path in demos)
        {
            var result = await importer.ImportAsync(path);
            Console.WriteLine($"  {Path.GetRelativePath(folder, path)}: {result.Outcome} {result.Message ?? $"{result.Elapsed.TotalSeconds:F1} s"}");
        }
    }

    private sealed class FileDbContextFactory(string path) : IDbContextFactory<GloriaDbContext>
    {
        public string Path { get; } = path;

        public GloriaDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<GloriaDbContext>().UseSqlite($"Data Source={Path}").Options);
    }
}
