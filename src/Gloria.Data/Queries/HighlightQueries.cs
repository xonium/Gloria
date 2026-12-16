using System.Collections.Concurrent;
using Gloria.Core.Encounters;
using Gloria.Core.Game;
using Gloria.Core.Highlights;
using Gloria.Data.Import;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Data.Queries;

/// <summary>One of a player's highlights: an ace, a multi-frag or a flick, with the stretch of the demo a clip records.</summary>
/// <param name="ClipStartTick">Where a clip of it starts: <see cref="ClipCommands.DuelLeadSeconds"/> before the action.</param>
/// <param name="ClipEndTick">Where it ends: <see cref="ClipCommands.DuelTailSeconds"/> after the last kill.</param>
/// <param name="FirstKillTick">The first kill, for opening the round's replay there.</param>
/// <param name="DemoFile">Where the demo was imported from; recording needs it.</param>
/// <param name="EncounterId">The duel of a flick.</param>
/// <param name="OpponentName">The opponent of a flick.</param>
public sealed record HighlightRow(
    HighlightScore Score,
    int DemoId,
    string MapName,
    DateTimeOffset? PlayedAt,
    int Round,
    ulong PlayerSteamId,
    string PlayerName,
    IReadOnlyList<string> Weapons,
    int ClipStartTick,
    int ClipEndTick,
    int FirstKillTick,
    int TickRate,
    string? DemoFile,
    int? EncounterId = null,
    string? OpponentName = null)
{
    public HighlightKind Kind => Score.Kind;

    /// <summary>Stays the same across refreshes, so a marked highlight stays marked.</summary>
    public string Key => $"{DemoId}:{Round}:{PlayerSteamId}:{Kind}:{FirstKillTick}";

    public double ClipSeconds => (ClipEndTick - ClipStartTick) / (double)Math.Max(TickRate, 1);
}

public sealed partial class GloriaReadModel
{
    // Every demo's aces and multi-frags, for all its players, cut out of its round replays once.
    private readonly ConcurrentDictionary<int, (DateTimeOffset Stamp, KillChain[] Chains)> _chains = new();

    /// <summary>
    /// The player's aces, multi-frags and flicks in their latest demos, best first (<see cref="HighlightScore.BestFirst"/>).
    /// Aces and multi-frags come from the round replays, so demos imported before replays have none; their damage
    /// comes from the player's encounters' traces, so damage outside a duel (a grenade on someone never shot at) is
    /// left out. Flicks come from the encounters alone.
    /// </summary>
    /// <param name="lastDemos">How many of the latest demos to include; null for all.</param>
    public async Task<IReadOnlyList<HighlightRow>> HighlightsAsync(ulong steamId, int? lastDemos = null, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = (await db.DemoPlayers.AsNoTracking()
                .Where(p => p.SteamId == steamId)
                .Select(p => new
                {
                    p.DemoId,
                    p.Name,
                    p.Demo!.MapName,
                    p.Demo.PlayedAt,
                    p.Demo.ImportedAt,
                    p.Demo.TickRate,
                    p.Demo.FilePath,
                    HasReplay = p.Demo.Rounds.Any(r => r.Replay != null),
                })
                .ToListAsync(ct))
            .OrderByDescending(d => d.PlayedAt)
            .ThenByDescending(d => d.DemoId)
            .Take(lastDemos ?? int.MaxValue)
            .ToDictionary(d => d.DemoId);
        if (demos.Count == 0)
            return [];

        var ids = demos.Keys.ToList();
        var names = new Dictionary<(int, ulong), string>();
        foreach (var chunk in ids.Chunk(500))
        {
            foreach (var p in await db.DemoPlayers.AsNoTracking().Where(p => chunk.Contains(p.DemoId)).Select(p => new { p.DemoId, p.SteamId, p.Name }).ToListAsync(ct))
                names[(p.DemoId, p.SteamId)] = p.Name;
        }

        var rows = new List<HighlightRow>();

        // Aces and multi-frags.
        var chains = new List<KillChain>();
        foreach (var demo in demos.Values.Where(d => d.HasReplay))
            chains.AddRange((await ChainsOfAsync(db, demo.DemoId, demo.ImportedAt, ct)).Where(c => c.Killer == steamId));

        var hits = await DamageHitsAsync(db, steamId, chains.Select(c => (c.Demo, c.Round)).ToHashSet(), ct);
        foreach (var chain in chains)
        {
            var demo = demos[chain.Demo];
            var damage = ChainDamage.Of(chain, hits.GetValueOrDefault((chain.Demo, chain.Round)) ?? [], demo.TickRate);
            var score = new HighlightScore(chain.Kind, chain.Kills.Count, chain.Headshots, damage.Damage, damage.SpanSeconds(chain, demo.TickRate));
            var (start, end) = ClipCommands.DuelRange(damage.SpanStartTick, chain.LastTick, demo.TickRate);
            rows.Add(new HighlightRow(score, chain.Demo, demo.MapName, demo.PlayedAt, chain.Round, steamId, demo.Name,
                chain.Weapons, start, end, chain.FirstTick, demo.TickRate, demo.FilePath));
        }

        // Flicks: the columns narrow it down in SQL, the rest (the snap's time, from the trace) is checked here.
        foreach (var chunk in ids.Chunk(500))
        {
            var kills = await db.Encounters.AsNoTracking()
                .Where(e => e.PlayerSteamId == steamId && chunk.Contains(e.DemoId)
                    && e.Outcome == EncounterOutcome.Kill
                    && e.FirstShotHit == true
                    && e.PreAimErrorDegrees >= HighlightThresholds.MinFlickDegrees
                    && e.PeakOvershootDegrees < HighlightThresholds.MaxOvershootDegrees)
                .Select(e => new
                {
                    e.Id,
                    e.DemoId,
                    e.RoundNumber,
                    e.OpponentSteamId,
                    e.StartTick,
                    e.EndTick,
                    e.FirstShotTick,
                    e.ApproachStartTick,
                    e.PreAimErrorDegrees,
                    e.PeakOvershootDegrees,
                    e.FirstShotHit,
                    e.BlindSeconds,
                    e.Headshot,
                    e.FirstShotWeapon,
                    e.Trace,
                })
                .ToListAsync(ct);
            foreach (var e in kills)
            {
                var demo = demos[e.DemoId];
                // The snap from the trace; the stored approach only when there is no trace.
                var seconds = Decoded(e.Trace, TraceCodec.Decode) is { } trace
                    ? HighlightThresholds.FlickSeconds(trace, e.FirstShotTick) ?? 0
                    : (e.FirstShotTick - e.ApproachStartTick) / (double)Math.Max(demo.TickRate, 1);
                if (!HighlightThresholds.IsFlick(true, e.FirstShotHit, Blindness.IsFlashed(e.BlindSeconds), e.PreAimErrorDegrees, seconds, e.PeakOvershootDegrees))
                    continue;

                var score = new HighlightScore(HighlightKind.Flick, 1, e.Headshot == true ? 1 : 0,
                    FlickDegrees: e.PreAimErrorDegrees ?? 0, FlickSeconds: seconds);
                var (start, end) = ClipCommands.DuelRange(e.StartTick, e.EndTick, demo.TickRate);
                rows.Add(new HighlightRow(score, e.DemoId, demo.MapName, demo.PlayedAt, e.RoundNumber, steamId, demo.Name,
                    [e.FirstShotWeapon], start, end, e.EndTick, demo.TickRate, demo.FilePath, e.Id,
                    names.GetValueOrDefault((e.DemoId, e.OpponentSteamId))));
            }
        }

        return rows
            .OrderBy(r => r.Score, HighlightScore.BestFirst)
            .ThenByDescending(r => r.PlayedAt)
            .ThenBy(r => r.FirstKillTick)
            .ToList();
    }

    private async Task<KillChain[]> ChainsOfAsync(GloriaDbContext db, int demoId, DateTimeOffset stamp, CancellationToken ct)
    {
        if (_chains.TryGetValue(demoId, out var cached) && cached.Stamp == stamp)
            return cached.Chains;

        var rounds = await db.RoundReplays.AsNoTracking()
            .Where(r => r.DemoId == demoId)
            .Select(r => new { r.Number, r.Data })
            .ToListAsync(ct);
        var chains = rounds
            .SelectMany(r => Decoded(r.Data, RoundReplayCodec.Decode) is { } replay ? KillChainFinder.From(replay, demoId, r.Number) : [])
            .ToArray();
        _chains[demoId] = (stamp, chains);
        return chains;
    }

    /// <summary>
    /// The health the player took from each opponent, per round, from the traces of their encounters in
    /// <paramref name="rounds"/>: each hit capped by the health the opponent had left.
    /// </summary>
    private static async Task<Dictionary<(int Demo, int Round), List<DamageHit>>> DamageHitsAsync(
        GloriaDbContext db, ulong steamId, IReadOnlySet<(int Demo, int Round)> rounds, CancellationToken ct)
    {
        var hits = new Dictionary<(int, int), List<DamageHit>>();
        foreach (var chunk in rounds.Select(r => r.Demo).Distinct().Chunk(500))
        {
            var encounters = await db.Encounters.AsNoTracking()
                .Where(e => e.PlayerSteamId == steamId && chunk.Contains(e.DemoId) && e.Trace != null)
                .Select(e => new { e.DemoId, e.RoundNumber, e.OpponentSteamId, e.Trace })
                .ToListAsync(ct);
            foreach (var e in encounters)
            {
                if (!rounds.Contains((e.DemoId, e.RoundNumber)) || Decoded(e.Trace, TraceCodec.Decode) is not { Scene: { } scene } trace)
                    continue;

                if (!hits.TryGetValue((e.DemoId, e.RoundNumber), out var list))
                    hits[(e.DemoId, e.RoundNumber)] = list = [];
                foreach (var d in scene.Damage)
                {
                    if (!d.ByPlayer)
                        continue;
                    var before = scene.OpponentHealth.Length == 0 ? d.Damage : scene.OpponentHealth[trace.IndexOf(d.Tick - 1)];
                    list.Add(new DamageHit(d.Tick, e.OpponentSteamId, Math.Min(d.Damage, (int)before)));
                }
            }
        }

        return hits;
    }
}
