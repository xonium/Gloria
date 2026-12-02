using Gloria.Core.Encounters;
using Gloria.Core.Ingestion;
using Gloria.Core.Sprays;
using Gloria.Core.Weapons;

namespace Gloria.Core.Analysis;

/// <summary>Where one player's bullets with one gun landed in one demo.</summary>
/// <param name="Weapon">Normalized weapon name, the variant fired (<c>m4a1_silencer</c>).</param>
/// <param name="Shots">Bullets fired in live rounds, hit or not.</param>
/// <param name="Head">Bullets that hit an enemy's head.</param>
/// <param name="Body">Bullets that hit an enemy's chest or stomach.</param>
/// <param name="Limbs">Bullets that hit an enemy's arm or leg.</param>
public sealed record HitGroupStats(ulong SteamId, string Weapon, int Shots, int Head, int Body, int Limbs)
{
    public int Hits => Head + Body + Limbs;
}

/// <summary>
/// Counts every player's shots and hits per gun and body part, from the shot attribution and the hurt events' hit
/// group. A bullet that went through one enemy into another counts once, by the first one it hit; a shotgun blast
/// counts once.
/// </summary>
public static class HitGroupAnalyzer
{
    /// <summary>Bump when the result changes, so stored hit groups are re-analyzed.</summary>
    public const int Version = 1;

    private const int HeadGroup = 1;
    private const int ChestGroup = 2;
    private const int StomachGroup = 3;
    private const int NeckGroup = 8;

    public static IReadOnlyList<HitGroupStats> Compute(ParsedDemo demo)
    {
        var index = DemoIndex.For(demo);
        var result = new List<HitGroupStats>();
        foreach (var steamId in demo.Players.Select(p => p.SteamId).Distinct())
        {
            // Weapon -> shots, head, body, limbs.
            var tallies = new Dictionary<string, int[]>(StringComparer.Ordinal);
            var hurts = index.HurtsBy(steamId).ToList();
            var lastTick = -1;
            foreach (var shot in index.ShotsBy(steamId))
            {
                // The second victim of the same bullet.
                if (shot.Tick == lastTick || !SprayAnalyzer.InLiveRound(demo, shot.Tick))
                    continue;

                lastTick = shot.Tick;
                if (!tallies.TryGetValue(shot.Weapon, out var tally))
                    tallies[shot.Weapon] = tally = new int[4];

                tally[0]++;
                if (shot is not { HitTick: { } hitTick, Target: { } victim })
                    continue;

                var hurt = hurts.FirstOrDefault(h => h.Tick == hitTick && h.VictimSteamId == victim && StaticWeaponData.SameGun(shot.Weapon, h.Weapon));
                tally[hurt?.HitGroup switch
                {
                    HeadGroup or NeckGroup => 1,
                    ChestGroup or StomachGroup or null => 2,
                    // 0 is "generic": the game didn't say, and most of a player is body.
                    0 => 2,
                    _ => 3,
                }]++;
            }

            result.AddRange(tallies
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => new HitGroupStats(steamId, t.Key, t.Value[0], t.Value[1], t.Value[2], t.Value[3])));
        }

        return result;
    }
}
