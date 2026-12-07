using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Tactics;

namespace Gloria.Trainer;

/// <summary>
/// The tactics builder spike (docs/tactics-builder.md): cuts a <see cref="TacticRecording"/> out of a round of a demo
/// (a SourceTV recording of a practice run, or any match), and scores another round against one.
/// </summary>
public static class TacticCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true, // Vector3
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // NaN while dead
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task RunAsync(IReadOnlyList<string> args)
    {
        if (args is [var first, var demoPath, var roundText, ..] && first.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var plan = JsonSerializer.Deserialize<TacticRecording>(await File.ReadAllTextAsync(first), Json)
                ?? throw new TrainerException($"{first} holds no recording.");
            var attempt = await CutAsync(demoPath, Round(roundText), plan.Roles.FirstOrDefault()?.Team, plan.Seconds);
            Print(plan, attempt, TacticScorer.Score(plan, attempt));
            return;
        }

        if (args is not [var path, var round, ..])
            throw new TrainerException("tactic <demo> <round> [t|ct] [seconds] [--out file], or tactic <recording.json> <demo> <round>");

        Team? team = null;
        float? seconds = null;
        string? output = null;
        for (var i = 2; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "t": team = Team.Terrorist; break;
                case "ct": team = Team.CounterTerrorist; break;
                case "--out" when i + 1 < args.Count: output = args[++i]; break;
                case var s when float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v): seconds = v; break;
            }
        }

        var recording = await CutAsync(path, Round(round), team, seconds);
        output ??= Path.ChangeExtension(Path.GetFullPath(path), $".r{round}.tactic.json");
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(recording, Json));
        Console.WriteLine($"{recording.Map}, {recording.Seconds:F1} s, {recording.Roles.Count} roles, {recording.Utility.Count} grenades -> {output}");
        foreach (var u in recording.Utility)
            Console.WriteLine($"  {u.Seconds,5:F1} s  {recording.Roles[u.Role].Name,-16} {u.Kind,-5} at {u.Position.X:F0} {u.Position.Y:F0} {u.Position.Z:F0}");
    }

    private static int Round(string text) =>
        int.TryParse(text, out var n) && n > 0 ? n : throw new TrainerException($"Not a round number: {text}");

    private static async Task<TacticRecording> CutAsync(string path, int round, Team? team, float? seconds)
    {
        if (!File.Exists(path))
            throw new TrainerException($"No demo at {path}.");
        ParsedDemo demo;
        await using (var stream = File.OpenRead(path))
            demo = await new DemoFileDemoParser().ParseAsync(stream);
        var info = demo.Rounds.FirstOrDefault(r => r.Number == round)
            ?? throw new TrainerException($"The demo has rounds {demo.Rounds.First().Number}–{demo.Rounds.Last().Number}, not {round}.");
        var names = demo.Players.ToDictionary(p => p.SteamId, p => p.Name);
        return TacticRecording.FromReplay(
            RoundReplayBuilder.Build(demo, info), demo.MapName, $"{Path.GetFileNameWithoutExtension(path)} round {round}",
            id => names.GetValueOrDefault(id, id.ToString(CultureInfo.InvariantCulture)), team, seconds);
    }

    private static void Print(TacticRecording plan, TacticRecording attempt, TacticScore score)
    {
        Console.WriteLine($"{attempt.Name} against {plan.Name}: {score.Total:F0} / 100");
        Console.WriteLine($"  utility {score.Utility:F1}, movement {score.Movement:F1}, finish {score.Finish:F1}");
        foreach (var r in score.Roles)
        {
            var who = r.Attempt is { } a ? attempt.Roles[a].Name : "nobody";
            Console.WriteLine($"  role {plan.Roles[r.Role].Name,-16} played by {who,-16} path {r.Path:P0}, finish {r.Finish:P0}");
        }

        foreach (var i in score.Items)
        {
            var what = $"{i.Planned.Seconds,5:F1} s {plan.Roles[i.Planned.Role].Name,-16} {i.Planned.Kind,-5}";
            Console.WriteLine(i.Thrown is null
                ? $"  {what} not thrown"
                : $"  {what} {i.Distance,5:F0} u off, {i.SecondsOff,5:+0.0;-0.0} s: {i.Points:P0}");
        }
    }
}
