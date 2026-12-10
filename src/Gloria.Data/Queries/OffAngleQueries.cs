using System.Collections.Concurrent;
using Gloria.Core.OffAngles;
using Gloria.Data.Import;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Data.Queries;

/// <summary>A map in the database, with how many demos of it there are and how many the viewed player is in.</summary>
public sealed record OffAngleMap(string Map, int Demos, int PlayerDemos);

/// <summary>One of the viewed player's demos on the map, with their kills scored.</summary>
/// <param name="HasReplay">False for demos imported before round replays, which have no positions to score.</param>
public sealed record OffAngleMatch(int DemoId, DateTimeOffset? PlayedAt, bool HasReplay, IReadOnlyList<FragScore> Frags)
{
    /// <summary>The mean rarity of the kills, 0 to 100; null without kills.</summary>
    public double? Score => Frags.Count == 0 ? null : Frags.Average(f => f.Rarity) * 100;

    /// <summary>Kills from the rarest spots (<see cref="FragDensity.RareFrom"/>).</summary>
    public int RareFrags => Frags.Count(f => f.Rarity >= FragDensity.RareFrom);

    /// <summary>Kills on a victim who was looking away, and the kills where it is known.</summary>
    public (int LookingAway, int Known) LookingAway =>
        (Frags.Count(f => f.Frag.VictimLookingAway == true), Frags.Count(f => f.Frag.VictimTurn is not null));
}

/// <summary>Every kill on a map, as a density, and the viewed player's demos there.</summary>
/// <param name="Names">Every player in those demos, by SteamID, with the name in their latest one.</param>
public sealed record OffAngleData(
    string Map,
    FragDensity Density,
    IReadOnlyList<OffAngleMatch> Matches,
    int DemosWithReplays,
    int DemosWithoutReplays,
    IReadOnlyDictionary<ulong, string> Names);

public sealed partial class GloriaReadModel
{
    // Every demo's kills, cut out of its round replays once. A demo analyzed again gets a new import time.
    private readonly ConcurrentDictionary<int, (DateTimeOffset Stamp, Frag[] Frags)> _frags = new();

    /// <summary>The maps the player has demos on, most played first.</summary>
    public async Task<IReadOnlyList<OffAngleMap>> OffAngleMapsAsync(ulong steamId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = await db.Demos.AsNoTracking()
            .Select(d => new { d.MapName, Mine = d.Players.Any(p => p.SteamId == steamId) })
            .ToListAsync(ct);
        return demos
            .GroupBy(d => d.MapName)
            .Where(g => g.Key != "" && g.Any(d => d.Mine))
            .Select(g => new OffAngleMap(g.Key, g.Count(), g.Count(d => d.Mine)))
            .OrderByDescending(m => m.PlayerDemos)
            .ThenBy(m => m.Map, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Every kill made on <paramref name="map"/> in any imported demo, whoever made it, and the player's demos there
    /// with their kills scored against the rest. Demos without round replays add nothing.
    /// </summary>
    public async Task<OffAngleData> OffAnglesAsync(ulong steamId, string map, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = await db.Demos.AsNoTracking()
            .Where(d => d.MapName == map)
            .Select(d => new
            {
                d.Id,
                d.ImportedAt,
                d.PlayedAt,
                Mine = d.Players.Any(p => p.SteamId == steamId),
                HasReplay = d.Rounds.Any(r => r.Replay != null),
            })
            .ToListAsync(ct);

        var frags = new List<Frag>();
        foreach (var demo in demos.Where(d => d.HasReplay))
            frags.AddRange(await FragsOfAsync(db, demo.Id, demo.ImportedAt, ct));

        var density = new FragDensity(frags);
        var matches = demos
            .Where(d => d.Mine)
            .OrderByDescending(d => d.PlayedAt)
            .ThenByDescending(d => d.Id)
            .Select(d => new OffAngleMatch(
                d.Id,
                d.PlayedAt,
                d.HasReplay,
                frags
                    .Where(f => f.Demo == d.Id && f.Killer == steamId)
                    .OrderBy(f => f.Round)
                    .ThenBy(f => f.Tick)
                    .Select(density.Score)
                    .ToList()))
            .ToList();

        var players = await db.DemoPlayers.AsNoTracking()
            .Where(p => p.Demo!.MapName == map)
            .Select(p => new { p.SteamId, p.Name, p.Demo!.ImportedAt })
            .ToListAsync(ct);
        var names = players
            .GroupBy(p => p.SteamId)
            .ToDictionary(g => g.Key, g => g.MaxBy(p => p.ImportedAt)!.Name);

        return new OffAngleData(map, density, matches, demos.Count(d => d.HasReplay), demos.Count(d => !d.HasReplay), names);
    }

    private async Task<Frag[]> FragsOfAsync(GloriaDbContext db, int demoId, DateTimeOffset stamp, CancellationToken ct)
    {
        if (_frags.TryGetValue(demoId, out var cached) && cached.Stamp == stamp)
            return cached.Frags;

        var rounds = await db.RoundReplays.AsNoTracking()
            .Where(r => r.DemoId == demoId)
            .Select(r => new { r.Number, r.Data })
            .ToListAsync(ct);
        var frags = rounds
            .SelectMany(r => Decoded(r.Data, RoundReplayCodec.Decode) is { } replay ? FragExtractor.From(replay, demoId, r.Number) : [])
            .ToArray();
        _frags[demoId] = (stamp, frags);
        return frags;
    }
}
