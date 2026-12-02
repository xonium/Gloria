using System.Diagnostics;
using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Data.Import;

namespace Gloria.Trainer;

/// <summary>
/// Times what an import does to one demo, stage by stage, so a change to the analysis can be measured.
/// Parsing is the library's work; the rest is ours.
/// </summary>
public static class BenchCommand
{
    public static async Task RunAsync(TrainerOptions options)
    {
        var path = Directory.Exists(options.DemoDirectory)
            ? Directory.GetFiles(options.DemoDirectory, "*.dem").Order(StringComparer.Ordinal).FirstOrDefault()
            : null;
        if (path is null)
            throw new TrainerException($"No .dem files in {options.DemoDirectory}.");

        Console.WriteLine($"bench: {Path.GetFileName(path)}");
        var watch = Stopwatch.StartNew();
        ParsedDemo demo;
        await using (var stream = File.OpenRead(path))
            demo = await new DemoFileDemoParser().ParseAsync(stream);
        Report("parse", watch);


        // Twice: the first run pays for JIT and the demo's index, the second is what a queue of demos sees.
        for (var run = 1; run <= 2; run++)
        {
            Console.WriteLine($"run {run}");
            watch.Restart();
            var analysis = new DemoAnalyzer().Analyze(demo);
            Report($"analyze ({analysis.Encounters.Count} encounters)", watch);

            watch.Restart();
            PlayerMatchStats.Compute(demo);
            Report("scoreboard", watch);

            watch.Restart();
            var replays = demo.Rounds.Select(r => RoundReplayBuilder.Build(demo, r)).ToList();
            Report($"replays ({replays.Count} rounds)", watch);

            watch.Restart();
            var replayBytes = replays.Sum(r => (long)RoundReplayCodec.Encode(r).Length);
            Report($"replay encoding ({replayBytes / 1024} kB)", watch);

            watch.Restart();
            var traces = analysis.Encounters.Select(e => EncounterTraceBuilder.Build(demo, e.Encounter)).ToList();
            Report("traces", watch);

            watch.Restart();
            var traceBytes = traces.Sum(t => t is null ? 0L : TraceCodec.Encode(t).Length);
            Report($"trace encoding ({traceBytes / 1024} kB)", watch);
        }
    }

    private static void Report(string stage, Stopwatch watch) =>
        Console.WriteLine($"  {stage,-36} {watch.Elapsed.TotalMilliseconds,8:F0} ms");
}
