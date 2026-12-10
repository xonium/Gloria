using Gloria.Core.Classification;
using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Weapons;
using Gloria.Data.Entities;
using Gloria.Data.Import;
using Microsoft.EntityFrameworkCore;

namespace Gloria.Data.Queries;

/// <summary>
/// Read-side queries for the UI. Every query that returns results takes the SteamID of the profile being
/// viewed, so one profile never sees another player's encounters.
/// </summary>
/// <param name="currentAnalysisVersion">Demos analyzed by another version are reported as older and left out of trends.</param>
public sealed partial class GloriaReadModel(IDbContextFactory<GloriaDbContext> dbFactory, string currentAnalysisVersion)
{
    public async Task<int> DemoCountAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.Demos.CountAsync(ct);
    }

    /// <summary>Path and size of every imported file, so a folder rescan can skip them without hashing.</summary>
    public async Task<IReadOnlySet<(string Path, long Size)>> ImportedFilesAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var files = await db.Demos
            .Where(d => d.FilePath != null)
            .Select(d => new { d.FilePath, d.FileSize })
            .ToListAsync(ct);
        return files.Select(f => (f.FilePath!, f.FileSize)).ToHashSet();
    }

    public async Task<IReadOnlyList<ProfileRecord>> ProfilesAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        return await db.Profiles.OrderBy(p => p.Id).ToListAsync(ct);
    }

    /// <summary>Creates the profile, or renames it if the SteamID is already tracked.</summary>
    public async Task<ProfileRecord> AddProfileAsync(ulong steamId, string name, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var profile = await db.Profiles.FirstOrDefaultAsync(p => p.SteamId == steamId, ct);
        if (profile is null)
        {
            profile = new ProfileRecord { SteamId = steamId, CreatedAt = DateTimeOffset.UtcNow };
            db.Profiles.Add(profile);
        }

        profile.Name = name;
        await db.SaveChangesAsync(ct);
        return profile;
    }

    /// <summary>Players in the imported demos, most frequent first. The one in every demo is usually the user.</summary>
    public async Task<IReadOnlyList<PlayerCandidate>> PlayerCandidatesAsync(CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var rows = await db.DemoPlayers
            .Where(p => p.SteamId != 0)
            .Select(p => new { p.SteamId, p.Name, p.DemoId, p.Demo!.ImportedAt })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.SteamId)
            .Select(g =>
            {
                var name = g.MaxBy(r => r.ImportedAt)!.Name;
                var others = g.Select(r => r.Name).Distinct().Where(n => n != name).ToList();
                return new PlayerCandidate(g.Key, name, g.Select(r => r.DemoId).Distinct().Count(), others);
            })
            .OrderByDescending(c => c.DemoCount)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The player's matches, newest first.</summary>
    public async Task<IReadOnlyList<MatchSummary>> MatchesAsync(ulong steamId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var data = await LoadAsync(db, steamId, demoId: null, ct, names: false);
        return data.Demos
            .Select(d => Summarize(d, data))
            .OrderByDescending(m => m.PlayedAt)
            .ThenByDescending(m => m.DemoId)
            .ToList();
    }

    public async Task<MatchDetail?> MatchDetailAsync(int demoId, ulong steamId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var data = await LoadAsync(db, steamId, demoId, ct);
        if (data.Demos.Count == 0)
            return null;

        var demo = data.Demos[0];
        var facts = data.FactsOf(demo.Id);
        var damage = DamageByRound(demo.DamageByRound);
        var rounds = data.RoundsOf(demo.Id)
            .Select((r, i) => new RoundSummary(
                r.Number,
                Side(demo.Teams, i),
                Won(demo.Teams, i, r.Winner),
                facts.Where(f => f.RoundNumber == r.Number).OrderBy(f => f.StartTick).Select(f => f.Outcome).ToList(),
                damage is not null && i < damage.Length ? damage[i] : null))
            .ToList();
        var rows = facts.Select(f => Row(f, demo, data)).OrderBy(r => r.RoundNumber).ThenBy(r => r.SecondsIntoRound).ToList();
        var opponents = facts
            .GroupBy(f => f.Opponent)
            .Select(g => new OpponentSummary(
                data.NameOf(demo.Id, g.Key),
                g.Count(),
                g.Count(f => f.Outcome == EncounterOutcome.Kill),
                g.Count(f => f.Outcome == EncounterOutcome.Death)))
            .OrderByDescending(o => o.Encounters)
            .ToList();

        return new MatchDetail(Summarize(demo, data), demo.TickRate, demo.AnalysisVersionKey, rounds, rows, opponents);
    }

    /// <summary>One round's replay, with every player's name. Only that round's blob is loaded.</summary>
    public async Task<RoundReplayDetail?> RoundReplayAsync(int demoId, int roundNumber, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demo = await db.Demos.AsNoTracking()
            .Where(d => d.Id == demoId)
            .Select(d => new { d.MapName, d.FilePath })
            .FirstOrDefaultAsync(ct);
        var round = await db.Rounds.AsNoTracking()
            .Where(r => r.DemoId == demoId && r.Number == roundNumber)
            .Select(r => new { r.Winner, Data = r.Replay == null ? null : r.Replay.Data })
            .FirstOrDefaultAsync(ct);
        if (demo is null || round is null)
            return null;

        var names = await db.DemoPlayers.AsNoTracking()
            .Where(p => p.DemoId == demoId)
            .Select(p => new { p.SteamId, p.Name })
            .ToListAsync(ct);

        return new RoundReplayDetail(
            demo.MapName,
            roundNumber,
            round.Winner,
            names.DistinctBy(n => n.SteamId).ToDictionary(n => n.SteamId, n => n.Name),
            Decoded(round.Data, RoundReplayCodec.Decode),
            ExistingFile(demo.FilePath));
    }

    /// <summary>A stored blob that can't be read (cut short, damaged) is shown as missing, not as a failure.</summary>
    private static T? Decoded<T>(byte[]? data, Func<byte[]?, T?> decode)
        where T : class
    {
        try
        {
            return decode(data);
        }
        catch (Exception)
        {
            // Decoding only reads the bytes it is given, so whatever went wrong is in them.
            return null;
        }
    }

    public async Task<EncounterDetail?> EncounterDetailAsync(int encounterId, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var record = await db.Encounters.AsNoTracking().FirstOrDefaultAsync(e => e.Id == encounterId, ct);
        if (record is null)
            return null;

        var demo = await db.Demos.AsNoTracking()
            .Where(d => d.Id == record.DemoId)
            .Select(d => new { d.MapName, d.PlayedAt, d.TickRate, d.FilePath })
            .SingleAsync(ct);
        var names = await db.DemoPlayers
            .Where(p => p.DemoId == record.DemoId && (p.SteamId == record.OpponentSteamId || p.SteamId == record.PlayerSteamId))
            .Select(p => new { p.SteamId, p.Name })
            .ToListAsync(ct);
        var opponent = names.FirstOrDefault(n => n.SteamId == record.OpponentSteamId)?.Name;
        var player = names.FirstOrDefault(n => n.SteamId == record.PlayerSteamId)?.Name;
        var freezeEnd = await db.Rounds
            .Where(r => r.DemoId == record.DemoId && r.Number == record.RoundNumber)
            .Select(r => (int?)r.FreezeEndTick)
            .FirstOrDefaultAsync(ct);
        var siblings = await db.Encounters
            .Where(e => e.DemoId == record.DemoId && e.PlayerSteamId == record.PlayerSteamId)
            .OrderBy(e => e.StartTick)
            .Select(e => e.Id)
            .ToListAsync(ct);
        var index = siblings.IndexOf(record.Id);

        return new EncounterDetail(
            record,
            demo.MapName,
            demo.PlayedAt,
            player ?? record.PlayerSteamId.ToString(),
            opponent ?? record.OpponentSteamId.ToString(),
            demo.TickRate,
            (record.StartTick - (freezeEnd ?? record.StartTick)) / (double)Math.Max(demo.TickRate, 1),
            Decoded(record.Trace, TraceCodec.Decode),
            index > 0 ? siblings[index - 1] : null,
            index >= 0 && index < siblings.Count - 1 ? siblings[index + 1] : null,
            ExistingFile(demo.FilePath));
    }

    private static string? ExistingFile(string? path) => path is not null && File.Exists(path) ? path : null;

    /// <summary>Headline numbers for the last <paramref name="window"/> demos, compared with the window before.</summary>
    public async Task<OverviewData> OverviewAsync(ulong steamId, int window = 10, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var data = await LoadAsync(db, steamId, demoId: null, ct);
        var newestFirst = data.Demos.OrderByDescending(d => d.PlayedAt).ThenByDescending(d => d.Id).ToList();
        var current = newestFirst.Where(d => d.AnalysisVersionKey == currentAnalysisVersion).ToList();

        var recent = current.Take(window).Reverse().Select(d => StatsOf(d, data)).ToList();
        var previous = current.Skip(window).Take(window).Reverse().Select(d => StatsOf(d, data)).ToList();
        var worth = current.Take(3)
            .SelectMany(d => data.FactsOf(d.Id).Select(f => Row(f, d, data)))
            .Where(r => r.Flags != 0)
            .OrderByDescending(r => r.HabitScore)
            .ThenBy(r => r.Outcome == EncounterOutcome.Death ? 0 : 1)
            .Take(3)
            .ToList();

        return new OverviewData(
            data.Demos.Count,
            recent,
            previous,
            newestFirst.Take(5).Select(d => Summarize(d, data)).ToList(),
            worth,
            data.Demos.Count - current.Count);
    }

    /// <param name="lastDemos">How many of the latest demos to include; null for all.</param>
    public async Task<ProgressData> ProgressAsync(ulong steamId, int? lastDemos = null, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var data = await LoadAsync(db, steamId, demoId: null, ct, names: false);
        var current = data.Demos
            .Where(d => d.AnalysisVersionKey == currentAnalysisVersion)
            .OrderByDescending(d => d.PlayedAt).ThenByDescending(d => d.Id)
            .Take(lastDemos ?? int.MaxValue)
            .Reverse()
            .ToList();
        var facts = current.SelectMany(d => data.FactsOf(d.Id)).ToList();
        var weapons = facts
            .GroupBy(f => StaticWeaponData.Instance.Classify(f.Weapon))
            .Select(g => new WeaponClassStats(g.Key, Tally(g.ToList())))
            .OrderByDescending(w => w.Stats.Encounters)
            .ToList();

        return new ProgressData(
            current.Select(d => StatsOf(d, data)).ToList(),
            weapons,
            facts.Where(f => f.Outcome == EncounterOutcome.Death).Select(f => f.Id).ToList(),
            data.Demos.Count(d => d.AnalysisVersionKey != currentAnalysisVersion),
            Guns(current, data),
            Situations.Of(facts, f => f.Distance, f => f.PlayerSpeed, f => f.OpponentSpeed, g => Tally(g.ToList())),
            await HitsAsync(db, steamId, current.Select(d => d.Id).ToList(), ct));
    }

    /// <summary>The player's shots and hits per gun over the demos, most shots first.</summary>
    private static async Task<IReadOnlyList<GunHits>> HitsAsync(GloriaDbContext db, ulong steamId, IReadOnlyList<int> demoIds, CancellationToken ct)
    {
        var rows = await db.HitGroups.AsNoTracking()
            .Where(h => h.SteamId == steamId && demoIds.Contains(h.DemoId))
            .ToListAsync(ct);
        return rows
            .GroupBy(h => h.Weapon)
            .Select(g => new GunHits(g.Key, g.Sum(h => h.Shots), g.Sum(h => h.Head), g.Sum(h => h.Body), g.Sum(h => h.Limbs)))
            .OrderByDescending(g => g.Shots)
            .ThenBy(g => g.Weapon, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Time to kill per gun fired first, with each kill's seconds per demo in the order of <paramref name="demos"/>.</summary>
    private static IReadOnlyList<GunTimeToKill> Guns(IReadOnlyList<DemoInfo> demos, PlayerData data) => demos
        .SelectMany((d, i) => data.FactsOf(d.Id).Where(f => f.CountedTimeToKill is not null).Select(f => (Demo: i, Fact: f)))
        .GroupBy(k => StaticWeaponData.Normalize(k.Fact.Weapon))
        .Select(g =>
        {
            var perDemo = demos.Select((_, i) => (IReadOnlyList<double>)g.Where(k => k.Demo == i).Select(k => k.Fact.CountedTimeToKill!.Value).ToList()).ToList();
            var all = g.Select(k => k.Fact.CountedTimeToKill!.Value).Order().ToList();
            return new GunTimeToKill(g.Key, all.Count, all[all.Count / 2], perDemo);
        })
        .OrderByDescending(g => g.Kills)
        .ThenBy(g => g.Weapon, StringComparer.Ordinal)
        .ToList();

    /// <summary>The encounters with what the models need, without their traces. Order is not kept.</summary>
    public async Task<IReadOnlyList<EncounterRecord>> FeatureRecordsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var records = new List<EncounterRecord>(ids.Count);
        // Keeps each IN list well under the SQLite parameter limit.
        foreach (var chunk in ids.Chunk(500))
            records.AddRange(await db.Encounters.AsNoTracking().Where(e => chunk.Contains(e.Id)).ForFeatures().ToListAsync(ct));
        return records;
    }

    /// <summary>
    /// One player's encounters in their latest demos analyzed by the current version, with what the stats and the
    /// models need but no traces, for comparing with another player.
    /// </summary>
    /// <param name="lastDemos">How many of the latest demos to include; null for all.</param>
    public async Task<ComparisonSide> ComparisonSideAsync(ulong steamId, string name, ComparisonKind kind, int? lastDemos = null, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = await db.DemoPlayers
            .Where(p => p.SteamId == steamId && p.Demo!.AnalysisVersionKey == currentAnalysisVersion)
            .Select(p => new { p.DemoId, p.Demo!.PlayedAt })
            .ToListAsync(ct);
        var ids = demos
            .OrderByDescending(d => d.PlayedAt).ThenByDescending(d => d.DemoId)
            .Take(lastDemos ?? int.MaxValue)
            .Select(d => d.DemoId)
            .ToList();
        var encounters = new List<EncounterRecord>();
        foreach (var chunk in ids.Chunk(500))
            encounters.AddRange(await db.Encounters.AsNoTracking().Where(e => e.PlayerSteamId == steamId && chunk.Contains(e.DemoId)).ForFeatures().ToListAsync(ct));
        return ComparisonSide.From(name, kind, ids.Count, encounters);
    }

    /// <summary>One player's sprays per full-auto gun in their latest demos analyzed by the current version.</summary>
    /// <param name="lastDemos">How many of the latest demos to include; null for all.</param>
    public async Task<SprayProfile> SprayAsync(ulong steamId, int? lastDemos = null, CancellationToken ct = default)
    {
        await using var db = dbFactory.CreateDbContext();
        var demos = await db.DemoPlayers
            .Where(p => p.SteamId == steamId)
            .Select(p => new { p.DemoId, p.Demo!.PlayedAt, p.Demo.AnalysisVersionKey })
            .ToListAsync(ct);
        var ids = demos
            .Where(d => d.AnalysisVersionKey == currentAnalysisVersion)
            .OrderByDescending(d => d.PlayedAt).ThenByDescending(d => d.DemoId)
            .Take(lastDemos ?? int.MaxValue)
            .Select(d => d.DemoId)
            .ToList();
        var rows = new List<SprayBulletRecord>();
        foreach (var chunk in ids.Chunk(500))
            rows.AddRange(await db.SprayBullets.AsNoTracking().Where(s => s.SteamId == steamId && chunk.Contains(s.DemoId)).ToListAsync(ct));

        var guns = rows
            .GroupBy(r => r.Weapon)
            .Select(g => SprayWeapons.TryGetClip(g.Key, out var clip)
                ? GunSpray.From(g.Key, clip, g.Select(r => new SprayBullet(r.Bullet, r.Fired, r.Hits, r.Kills)))
                : null)
            .OfType<GunSpray>()
            .Where(g => g.Sprays > 0)
            .OrderByDescending(g => g.Sprays)
            .ThenBy(g => g.Weapon, StringComparer.Ordinal)
            .ToList();
        return new SprayProfile(guns, ids.Count, demos.Count(d => d.AnalysisVersionKey != currentAnalysisVersion));
    }

    /// <summary>The counts over a set of one player's encounters, as the other queries make them.</summary>
    public static EncounterStats Tally(IEnumerable<EncounterRecord> encounters) => Tally(encounters.Select(Facts.From).ToList());

    private static DemoStats StatsOf(DemoInfo d, PlayerData data)
    {
        var s = Tally(data.FactsOf(d.Id));
        return new DemoStats(d.Id, d.MapName, d.PlayedAt, s.Encounters, s.Kills, s.Deaths, s.FirstShotHits, s.FirstShotKnown,
            s.MedianTimeToFirstShot, s.MovingFirstShots, s.HabitCounts, s.Clean, s.MedianPreAimError, s.PreAimed,
            s.MedianTimeToKill, s.TimeToKillKills, s);
    }

    private static EncounterStats Tally(IReadOnlyList<Facts> facts)
    {
        // A duel fought blinded by a flashbang says nothing about the player's reactions or habits.
        var judged = facts.Where(f => !Blindness.IsFlashed(f.BlindSeconds)).ToList();
        var times = judged.Where(f => f.TimeToFirstShot is not null).Select(f => f.TimeToFirstShot!.Value).Order().ToList();
        var preAim = judged.Where(f => f.PreAimError is not null).Select(f => f.PreAimError!.Value).Order().ToList();
        var heights = judged.Where(f => f.PreAimHeight is not null).Select(f => f.PreAimHeight!.Value).Order().ToList();
        var tracked = judged.Where(f => f.TrackingSeconds is not null && f.TrackingOnTarget is not null).ToList();
        var lags = tracked.Where(f => f.TrackingLag is not null).Select(f => (double)f.TrackingLag!.Value).Order().ToList();
        var kills = facts.Where(f => f.CountedTimeToKill is not null).Select(f => f.CountedTimeToKill!.Value).Order().ToList();
        var flicks = RuleBasedAimLabeler.Flicks.Aggregate(0, (mask, c) => mask | 1 << (int)c);
        var habits = new int[Enum.GetValues<AimCategory>().Length];
        foreach (var f in judged)
        {
            foreach (var c in Enum.GetValues<AimCategory>())
            {
                if ((f.Flags & (1 << (int)c)) != 0)
                    habits[(int)c]++;
            }
        }

        return new EncounterStats(
            facts.Count,
            facts.Count(f => f.Outcome == EncounterOutcome.Kill),
            facts.Count(f => f.Outcome == EncounterOutcome.Death),
            facts.Count(f => f.FirstShotHit == true),
            facts.Count(f => f.FirstShotHit is not null),
            times.Count == 0 ? null : times[times.Count / 2],
            facts.Count(f => f.SpeedRatio > 1f),
            habits,
            judged.Count(f => f.Flags == 0),
            preAim.Count == 0 ? null : preAim[preAim.Count / 2],
            judged.Count(f => (f.Flags & flicks) == 0),
            kills.Count == 0 ? null : kills[kills.Count / 2],
            kills.Count,
            facts.Count - judged.Count,
            judged.Count,
            heights.Count(h => Math.Abs(h) <= EncounterStats.HeadLevelUnits),
            heights.Count,
            heights.Count == 0 ? null : heights[heights.Count / 2],
            facts.Count(f => f.Headshot == true),
            facts.Count(f => f.Headshot is not null),
            tracked.Sum(f => (double)f.TrackingSeconds!.Value),
            tracked.Sum(f => (double)f.TrackingSeconds!.Value * f.TrackingOnTarget!.Value),
            lags.Count == 0 ? null : lags[lags.Count / 2]);
    }

    /// <param name="names">False skips every player's name in those demos, for queries that show no opponents.</param>
    private static async Task<PlayerData> LoadAsync(GloriaDbContext db, ulong steamId, int? demoId, CancellationToken ct, bool names = true)
    {
        var demos = await db.DemoPlayers
            .Where(p => p.SteamId == steamId && (demoId == null || p.DemoId == demoId))
            .Select(p => new DemoInfo(
                p.DemoId,
                p.Demo!.MapName,
                p.Demo.FileName,
                p.Demo.PlayedAt,
                p.Demo.PlayedAtSource,
                p.Demo.TickRate,
                p.Demo.AnalysisVersionKey,
                p.Demo.ContentHash,
                p.TeamsByRound,
                p.Kills,
                p.Deaths,
                p.Damage,
                p.DamageByRound))
            .ToListAsync(ct);
        var ids = demos.Select(d => d.Id).ToList();

        var rounds = await db.Rounds
            .Where(r => ids.Contains(r.DemoId))
            .OrderBy(r => r.DemoId).ThenBy(r => r.Number)
            .Select(r => new RoundInfoRow(r.DemoId, r.Number, r.FreezeEndTick, r.Winner))
            .ToListAsync(ct);

        var facts = await db.Encounters
            .Where(e => e.PlayerSteamId == steamId && ids.Contains(e.DemoId))
            .Select(e => new Facts(
                e.Id,
                e.DemoId,
                e.RoundNumber,
                e.OpponentSteamId,
                e.StartTick,
                e.EndTick,
                e.Outcome,
                e.TimeToFirstShot,
                e.FirstShotHit,
                e.SpeedRatioAtFirstShot,
                e.AngularErrorAtFirstShot,
                e.FirstShotWeapon,
                e.OpponentWeapon,
                e.Flags,
                e.OvershootProbability,
                e.UndershootProbability,
                e.MovingShotProbability,
                e.HastyProbability,
                e.SlowReactionProbability,
                e.SmallFlickProbability,
                e.MediumFlickProbability,
                e.LargeFlickProbability,
                e.PreAimErrorDegrees,
                e.TimeToKill,
                e.OpponentHealthAtStart,
                e.BlindSeconds,
                e.PreAimHeight,
                e.PlayerSpeedAtStart,
                e.OpponentSpeedAtStart,
                e.Headshot,
                e.DistanceAtFirstShot,
                e.TrackingSeconds,
                e.TrackingOnTarget,
                e.TrackingLag))
            .ToListAsync(ct);

        var named = names
            ? await db.DemoPlayers
                .Where(p => ids.Contains(p.DemoId))
                .Select(p => new { p.DemoId, p.SteamId, p.Name })
                .ToDictionaryAsync(n => (n.DemoId, n.SteamId), n => n.Name, ct)
            : [];

        return new PlayerData(
            demos,
            rounds.GroupBy(r => r.DemoId).ToDictionary(g => g.Key, g => (IReadOnlyList<RoundInfoRow>)g.ToList()),
            facts.GroupBy(f => f.DemoId).ToDictionary(g => g.Key, g => (IReadOnlyList<Facts>)g.ToList()),
            named);
    }

    private MatchSummary Summarize(DemoInfo d, PlayerData data)
    {
        var rounds = data.RoundsOf(d.Id);
        var won = 0;
        var lost = 0;
        for (var i = 0; i < rounds.Count; i++)
        {
            switch (Won(d.Teams, i, rounds[i].Winner))
            {
                case true: won++; break;
                case false: lost++; break;
            }
        }

        var facts = data.FactsOf(d.Id);
        var habit = Enum.GetValues<AimCategory>()
            .Select(c => (Category: c, Count: facts.Count(f => (f.Flags & (1 << (int)c)) != 0)))
            .Where(x => x.Count > 0)
            .OrderByDescending(x => x.Count)
            .Select(x => (AimCategory?)x.Category)
            .FirstOrDefault();

        return new MatchSummary(
            d.Id,
            d.MapName,
            d.FileName,
            d.PlayedAt,
            d.PlayedAtSource,
            won,
            lost,
            Side(d.Teams, 0),
            facts.Count,
            facts.Count(f => f.Outcome == EncounterOutcome.Kill),
            facts.Count(f => f.Outcome == EncounterOutcome.Death),
            facts.Count(f => f.FirstShotHit == true),
            facts.Count(f => f.FirstShotHit is not null),
            habit,
            d.AnalysisVersionKey == currentAnalysisVersion,
            d.ContentHash,
            d.Kills,
            d.Deaths,
            d.Damage,
            d.Teams.Count(c => c is 'T' or 'C'));
    }

    private static EncounterRow Row(Facts f, DemoInfo demo, PlayerData data)
    {
        var freezeEnd = data.RoundsOf(demo.Id).FirstOrDefault(r => r.Number == f.RoundNumber)?.FreezeEndTick ?? f.StartTick;
        var rate = Math.Max(demo.TickRate, 1);
        // Indexed by AimCategory.
        float[] probabilities = [f.POvershoot, f.PUndershoot, f.PMovingShot, f.PHasty, f.PSlowReaction, f.PSmallFlick, f.PMediumFlick, f.PLargeFlick];
        var score = Enum.GetValues<AimCategory>()
            .Where(c => (f.Flags & (1 << (int)c)) != 0)
            .Sum(c => probabilities[(int)c]);

        return new EncounterRow(
            f.Id,
            demo.Id,
            demo.MapName,
            f.RoundNumber,
            (f.StartTick - freezeEnd) / (double)rate,
            data.NameOf(demo.Id, f.Opponent),
            f.Weapon,
            f.OpponentWeapon,
            f.Outcome,
            (f.EndTick - f.StartTick) / (double)rate,
            f.TimeToFirstShot,
            f.ErrorAtFirstShot,
            f.SpeedRatio,
            f.Flags,
            score,
            Blindness.IsFlashed(f.BlindSeconds));
    }

    /// <summary>Parses <c>DemoPlayerRecord.DamageByRound</c>; null when it wasn't recorded or doesn't parse.</summary>
    private static int[]? DamageByRound(string? stored)
    {
        if (stored is null)
            return null;

        var parts = stored.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var damage = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out damage[i]))
                return null;
        }

        return damage;
    }

    private static char Side(string teams, int round) => round < teams.Length ? teams[round] : '-';

    /// <summary>Null when the player's side is unknown, or nobody won: the demo ended during the round.</summary>
    private static bool? Won(string teams, int round, Team winner) => (Side(teams, round), winner) switch
    {
        (_, not (Team.Terrorist or Team.CounterTerrorist)) => null,
        ('T', _) => winner == Team.Terrorist,
        ('C', _) => winner == Team.CounterTerrorist,
        _ => null,
    };

    private sealed record DemoInfo(
        int Id,
        string MapName,
        string FileName,
        DateTimeOffset? PlayedAt,
        PlayedAtSource PlayedAtSource,
        int TickRate,
        string AnalysisVersionKey,
        string ContentHash,
        string Teams,
        int? Kills,
        int? Deaths,
        int? Damage,
        string? DamageByRound);

    private sealed record RoundInfoRow(int DemoId, int Number, int FreezeEndTick, Team Winner);

    private sealed record Facts(
        int Id,
        int DemoId,
        int RoundNumber,
        ulong Opponent,
        int StartTick,
        int EndTick,
        EncounterOutcome Outcome,
        double? TimeToFirstShot,
        bool? FirstShotHit,
        float SpeedRatio,
        float ErrorAtFirstShot,
        string Weapon,
        string OpponentWeapon,
        int Flags,
        float POvershoot,
        float PUndershoot,
        float PMovingShot,
        float PHasty,
        float PSlowReaction,
        float PSmallFlick,
        float PMediumFlick,
        float PLargeFlick,
        float? PreAimError,
        double? TimeToKill,
        int OpponentHealthAtStart,
        float BlindSeconds,
        float? PreAimHeight,
        float? PlayerSpeed,
        float? OpponentSpeed,
        bool? Headshot,
        float Distance,
        float? TrackingSeconds,
        float? TrackingOnTarget,
        float? TrackingLag)
    {
        /// <summary>The time to kill when it counts: a kill on an opponent at full health.</summary>
        public double? CountedTimeToKill => TimeToKill is { } t && Core.Encounters.TimeToKill.Counts(OpponentHealthAtStart) ? t : null;

        public static Facts From(EncounterRecord e) => new(
            e.Id,
            e.DemoId,
            e.RoundNumber,
            e.OpponentSteamId,
            e.StartTick,
            e.EndTick,
            e.Outcome,
            e.TimeToFirstShot,
            e.FirstShotHit,
            e.SpeedRatioAtFirstShot,
            e.AngularErrorAtFirstShot,
            e.FirstShotWeapon,
            e.OpponentWeapon,
            e.Flags,
            e.OvershootProbability,
            e.UndershootProbability,
            e.MovingShotProbability,
            e.HastyProbability,
            e.SlowReactionProbability,
            e.SmallFlickProbability,
            e.MediumFlickProbability,
            e.LargeFlickProbability,
            e.PreAimErrorDegrees,
            e.TimeToKill,
            e.OpponentHealthAtStart,
            e.BlindSeconds,
            e.PreAimHeight,
            e.PlayerSpeedAtStart,
            e.OpponentSpeedAtStart,
            e.Headshot,
            e.DistanceAtFirstShot,
            e.TrackingSeconds,
            e.TrackingOnTarget,
            e.TrackingLag);
    }

    private sealed record PlayerData(
        IReadOnlyList<DemoInfo> Demos,
        IReadOnlyDictionary<int, IReadOnlyList<RoundInfoRow>> Rounds,
        IReadOnlyDictionary<int, IReadOnlyList<Facts>> Facts,
        IReadOnlyDictionary<(int DemoId, ulong SteamId), string> Names)
    {
        public IReadOnlyList<RoundInfoRow> RoundsOf(int demoId) => Rounds.TryGetValue(demoId, out var rounds) ? rounds : [];

        public IReadOnlyList<Facts> FactsOf(int demoId) => Facts.TryGetValue(demoId, out var facts) ? facts : [];

        public string NameOf(int demoId, ulong steamId) =>
            Names.TryGetValue((demoId, steamId), out var name) ? name : steamId.ToString();
    }
}
