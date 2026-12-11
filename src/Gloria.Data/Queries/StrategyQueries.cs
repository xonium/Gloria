using System.Collections.Concurrent;
using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Strategies;
using Gloria.Data.Import;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Data.Queries;

/// <summary>A map in the database with how many rounds the Strategies page has to work with.</summary>
/// <param name="RoundsWithEconomy">Rounds whose replay has the players' buys (stored since replay version 2).</param>
public sealed record StrategyMap(string Map, int Demos, int Rounds, int RoundsWithEconomy);

/// <summary>One stored round, cut into what the Strategies page and the win-probability model need.</summary>
public sealed record CorpusRound(
    RoundRef Source,
    string Map,
    StrategyRound? T,
    StrategyRound? Ct,
    RoundStates? States,
    (char Site, Vector3 Position)? Plant);

/// <summary>Every round on the map, whoever played it, for training the win-probability model.</summary>
public sealed record WinCorpus(IReadOnlyList<RoundStates> Rounds, IReadOnlyDictionary<string, SiteCenters> Sites);

/// <param name="PlayedAt">When each demo in the book was played, for the example rounds.</param>
/// <param name="RoundsWithoutEconomy">Rounds of the map stored before buys were kept; they have no buy type.</param>
/// <param name="Hashes">Each demo's content hash, which outlives re-analysis (a demo analyzed again gets a new id).</param>
public sealed record StrategyResult(
    StrategyBook Book,
    IReadOnlyDictionary<int, DateTimeOffset?> PlayedAt,
    bool HasModel,
    int RoundsWithoutEconomy,
    IReadOnlyDictionary<int, string> Hashes)
{
    /// <summary>A round's key for <see cref="StrategyNicknames"/>: its demo's content hash and its number.</summary>
    public string KeyOf(RoundRef round) =>
        Hashes.TryGetValue(round.DemoId, out var hash) ? $"{hash}:{round.Round}" : $"#{round.DemoId}:{round.Round}";
}

public sealed partial class GloriaReadModel
{
    // Every demo's rounds, cut out of its round replays once. A demo analyzed again gets a new import time.
    private readonly ConcurrentDictionary<int, (DateTimeOffset Stamp, CorpusRound[] Rounds)> _corpus = new();

    /// <summary>Maps with round replays, most rounds first.</summary>
    public async Task<IReadOnlyList<StrategyMap>> StrategyMapsAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var rounds = await db.Rounds.AsNoTracking()
            .Where(r => r.Replay != null && r.Demo!.MapName != "")
            .Select(r => new { r.Demo!.MapName, r.DemoId, Economy = r.TBuy != null })
            .ToListAsync(ct);
        return rounds
            .GroupBy(r => r.MapName)
            .Select(g => new StrategyMap(g.Key, g.Select(r => r.DemoId).Distinct().Count(), g.Count(), g.Count(r => r.Economy)))
            .OrderByDescending(m => m.Rounds)
            .ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The strategies one side played on a map with a buy (null: every buy), from every imported demo, best first.
    /// With a win-probability model they are ranked by how much more they won than the buys predicted.
    /// </summary>
    public async Task<StrategyResult> StrategiesAsync(
        string map, Team side, BuyType? buy, IWinProbability? model, CancellationToken ct = default)
    {
        var rounds = await CorpusAsync(map, ct);
        var sites = SitesOf(rounds);
        var played = rounds
            .Select(r => side == Team.Terrorist ? r.T : r.Ct)
            .OfType<StrategyRound>()
            .Where(r => buy is null || r.Buy == buy)
            .ToList();

        if (model is not null)
            played = WithExpectedWins(played, rounds, sites, model);

        var book = await Task.Run(() => StrategyMiner.Mine(map, side, buy, played, sites), ct);

        await using var db = dbFactory.CreateDbContext();
        var ids = book.Rounds.Select(r => r.Source.DemoId).Distinct().ToList();
        var dates = await db.Demos.AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .Select(d => new { d.Id, d.PlayedAt, d.ContentHash })
            .ToListAsync(ct);

        return new StrategyResult(
            book,
            dates.ToDictionary(d => d.Id, d => d.PlayedAt),
            model is not null,
            rounds.Count(r => (side == Team.Terrorist ? r.T : r.Ct) is { Buy: null }),
            dates.ToDictionary(d => d.Id, d => d.ContentHash));
    }

    /// <summary>Every round of every map, with each map's bombsites, for training the win-probability model.</summary>
    public async Task<WinCorpus> WinCorpusAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var maps = await db.Demos.AsNoTracking()
            .Where(d => d.MapName != "")
            .Select(d => d.MapName)
            .Distinct()
            .ToListAsync(ct);

        var states = new List<RoundStates>();
        var sites = new Dictionary<string, SiteCenters>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in maps)
        {
            var rounds = await CorpusAsync(map, ct);
            sites[map] = SitesOf(rounds);
            states.AddRange(rounds.Select(r => r.States).OfType<RoundStates>());
        }

        return new WinCorpus(states, sites);
    }

    /// <summary>Each round's chance at the freeze end, for its side, from the model.</summary>
    private static List<StrategyRound> WithExpectedWins(
        List<StrategyRound> played, IReadOnlyList<CorpusRound> rounds, SiteCenters sites, IWinProbability model)
    {
        var states = rounds.Where(r => r.States is not null).ToDictionary(r => r.Source, r => r.States!);
        var known = played.Where(r => states.ContainsKey(r.Source)).ToList();
        var features = known
            .Select(r => WinState.Features(states[r.Source].Snapshots[0], sites, states[r.Source].HasEconomy))
            .ToList();
        var tWin = model.TerroristWin(features);
        var expected = known
            .Select((r, i) => (r.Source, Chance: r.Side == Team.Terrorist ? tWin[i] : 1 - tWin[i]))
            .ToDictionary(x => x.Source, x => x.Chance);
        return played.Select(r => r with { ExpectedWin = expected.TryGetValue(r.Source, out var e) ? e : null }).ToList();
    }

    private static SiteCenters SitesOf(IEnumerable<CorpusRound> rounds) =>
        SiteCenters.From(rounds.Select(r => r.Plant).OfType<(char, Vector3)>());

    private async Task<List<CorpusRound>> CorpusAsync(string map, CancellationToken ct)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = await db.Demos.AsNoTracking()
            .Where(d => d.MapName == map && d.Rounds.Any(r => r.Replay != null))
            .Select(d => new { d.Id, d.ImportedAt })
            .ToListAsync(ct);

        var result = new List<CorpusRound>();
        foreach (var demo in demos.OrderBy(d => d.Id))
            result.AddRange(await CorpusOfAsync(db, map, demo.Id, demo.ImportedAt, ct));
        return result;
    }

    private async Task<CorpusRound[]> CorpusOfAsync(GloriaDbContext db, string map, int demoId, DateTimeOffset stamp, CancellationToken ct)
    {
        if (_corpus.TryGetValue(demoId, out var cached) && cached.Stamp == stamp)
            return cached.Rounds;

        var rounds = await db.Rounds.AsNoTracking()
            .Where(r => r.DemoId == demoId && r.Replay != null)
            .OrderBy(r => r.Number)
            .Select(r => new { r.Number, r.Winner, r.TBuy, r.CtBuy, r.Replay!.Data })
            .ToListAsync(ct);
        var names = await db.DemoPlayers.AsNoTracking()
            .Where(p => p.DemoId == demoId)
            .Select(p => new { p.SteamId, p.Name })
            .ToListAsync(ct);
        var nameOf = names.GroupBy(n => n.SteamId).ToDictionary(g => g.Key, g => g.First().Name);
        string Name(ulong id) => nameOf.GetValueOrDefault(id, "");

        var corpus = await Task.Run(() => rounds
            .Select(r =>
            {
                if (Decoded(r.Data, RoundReplayCodec.Decode) is not { } replay)
                    return null;
                var source = new RoundRef(demoId, r.Number);
                bool? Won(Team side) => r.Winner is Team.Terrorist or Team.CounterTerrorist ? r.Winner == side : null;
                var plant = replay.Bomb.FirstOrDefault(b => b.Action == BombAction.Planted);
                return new CorpusRound(
                    source,
                    map,
                    StrategyRound.From(replay, source, map, Team.Terrorist, r.TBuy, Won(Team.Terrorist), Name),
                    StrategyRound.From(replay, source, map, Team.CounterTerrorist, r.CtBuy, Won(Team.CounterTerrorist), Name),
                    WinState.States(replay, source, map, r.Winner),
                    plant.Action == BombAction.Planted && plant.Site is { } site && plant.Position is { } at ? (site, at) : null);
            })
            .OfType<CorpusRound>()
            .ToArray(), ct);

        _corpus[demoId] = (stamp, corpus);
        return corpus;
    }
}
