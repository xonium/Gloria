using System.Globalization;
using Gloria.Trainer;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

// Dev-time trainer: parses the demos in _demos/, caches per-encounter features, trains the base
// models and writes a report for tuning the rule thresholds. See docs/ml-classification.md.
var options = TrainerOptions.Parse(args);
if (options is null)
{
    Console.WriteLine("""
        Usage: dotnet run --project tools/Gloria.Trainer -- <command> [options]

        Commands:
          extract   Parse each demo and cache its encounters as CSV (skips demos already cached)
          train     Train the aim (rule-labeled) and outcome models on the cached encounters
          report    Write report.md: label rates per feature bin, threshold scans, model metrics
          publish   Copy the latest trained models to src/Gloria/models/base/
          all       extract, train, report
          reference Analyze one player in the demos of --demos into a reference the app bundles, in
                    src/Gloria/Resources/Raw/references/ (e.g. --demos _demos/donk --player donk666)
          bench     Time each stage of importing the first demo (parse, analysis, replays, traces)
          console   Send the console commands that follow to a running CS2 and print its answers;
                    a number waits that many seconds (e.g. console "map de_mirage" 20 status)
          pawns     Print every player and bot at the end of the demo that follows: position, angles,
                    health, weapons (to check what a console command did, record a demo of it);
                    a number after the demo also prints them every that many ticks, with shots and hits
          tactic    Tactics builder spike (docs/tactics-builder.md). With a demo and a round, cuts a tactic
                    recording (JSON) from that round's freeze end: tactic <demo> <round> [t|ct] [seconds]
                    [--out file]. Given a recording first, scores a round against it:
                    tactic <recording.json> <demo> <round>
          winprob   Strategies page (docs/strategies.md): import every demo under --demos (subfolders too)
                    into artifacts/training/strategies.db, score the win-probability model leaving one
                    demo out, train it into artifacts/training/winprob/ and write winprob.md with each
                    map's strategies

        Options:
          --demos <dir>         Demo folder (default: _demos)
          --out <dir>           Output folder (default: artifacts/training)
          --parallel <n>        Demos parsed at once (default: 2; each needs a few hundred MB)
          --force               Re-extract demos that are already cached
          --player <id|name>    reference: the player's SteamID64, or a name they played under
          --name <name>         reference: the name shown in the app (default: their latest name)
          --description <text>  reference: a line about who they are (default: the demos' maps)
          --db <file>           winprob: read this database instead of importing (e.g. the app's gloria.db)
        """);
    return 1;
}

try
{
    foreach (var command in options.Commands)
    {
        switch (command)
        {
            case "extract":
                await ExtractCommand.RunAsync(options);
                break;
            case "train":
                TrainCommand.Run(options);
                break;
            case "report":
                ReportCommand.Run(options);
                break;
            case "publish":
                PublishCommand.Run(options);
                break;
            case "reference":
                await ReferenceCommand.RunAsync(options);
                break;
            case "bench":
                await BenchCommand.RunAsync(options);
                break;
            case "console":
                await ConsoleCommand.RunAsync(options.ConsoleCommands ?? []);
                break;
            case "winprob":
                await WinProbCommand.RunAsync(options);
                break;
            case "tactic":
                await TacticCommand.RunAsync(options.ConsoleCommands ?? []);
                break;
            case "pawns":
                await PawnsCommand.RunAsync(
                    options.ConsoleCommands is [var demo, ..] ? Path.GetFullPath(demo) : "",
                    options.ConsoleCommands is [_, var every, ..] && int.TryParse(every, out var ticks) && ticks > 0 ? ticks : null);
                break;
        }
    }

    return 0;
}
catch (TrainerException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
