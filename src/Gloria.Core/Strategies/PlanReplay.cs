using Gloria.Core.Analysis;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;
using Gloria.Core.Tactics;

namespace Gloria.Core.Strategies;

/// <summary>
/// A plan as a round replay, so the radar that plays back real rounds plays it too. Roles become players with
/// SteamIDs 1 to n (the other side's, when shown, from <see cref="OpponentIds"/> + 1), facing the way they move; t0 (the
/// freeze end) is tick 0.
/// </summary>
public static class PlanReplay
{
    public const int TickRate = 64;

    /// <summary>How long a planned smoke, fire or decoy shows, as in a real round.</summary>
    private static int Duration(GrenadeKind kind) => kind switch
    {
        GrenadeKind.Smoke => (int)(RoundReplayBuilder.SmokeSeconds * TickRate),
        GrenadeKind.Fire => (int)(RoundReplayBuilder.FireSeconds * TickRate),
        GrenadeKind.Decoy => (int)(RoundReplayBuilder.DecoySeconds * TickRate),
        _ => 0,
    };

    /// <summary>SteamIDs of the other side's roles start after this, so they never clash with the plan's.</summary>
    public const ulong OpponentIds = 100;

    /// <param name="opponents">The other side's response to show with the plan (<see cref="StrategyResponse"/>), or null.</param>
    public static RoundReplay From(StrategyPlan plan, TacticRecording? opponents = null)
    {
        var recording = plan.Recording;
        var interval = RoundReplay.DefaultSampleInterval;
        var count = Math.Max(1, (int)(recording.Seconds * TickRate) / interval + 1);

        var players = recording.Roles.Select((role, r) => Player(role, (ulong)(r + 1), count, interval)).ToList();
        var utility = Utility(recording, 0).ToList();
        if (opponents is not null)
        {
            players.AddRange(opponents.Roles.Select((role, r) => Player(role, OpponentIds + (ulong)(r + 1), count, interval)));
            utility.AddRange(Utility(opponents, OpponentIds).Where(u => u.StartTick <= (count - 1) * interval));
            utility.Sort((a, b) => a.StartTick.CompareTo(b.StartTick));
        }

        var bomb = new List<ReplayBomb>();
        if (plan.PlantSeconds is { } plantAt && plan.PlantPosition is { } where)
            bomb.Add(new ReplayBomb((int)MathF.Round(plantAt * TickRate), BombAction.Planted, null, where, plan.PlantSite, false));

        return new RoundReplay(TickRate, 0, 0, (count - 1) * interval, interval, count, players, [], utility, bomb);
    }

    /// <summary>The roles' names, keyed by the SteamIDs <see cref="From"/> gives them.</summary>
    public static IReadOnlyDictionary<ulong, string> Names(StrategyPlan plan, TacticRecording? opponents = null) =>
        plan.Recording.Roles.Select((role, r) => (Id: (ulong)(r + 1), role.Name))
            .Concat((opponents?.Roles ?? []).Select((role, r) => (Id: OpponentIds + (ulong)(r + 1), role.Name)))
            .ToDictionary(x => x.Id, x => x.Name);

    private static IEnumerable<ReplayUtility> Utility(TacticRecording recording, ulong ids) =>
        recording.Utility.Select(u =>
        {
            var start = (int)MathF.Round(u.Seconds * TickRate);
            int? thrown = u.ThrownSeconds is { } s ? (int)MathF.Round(s * TickRate) : null;
            return new ReplayUtility(u.Kind, ids + (ulong)(u.Role + 1), u.Position, start, start + Duration(u.Kind), u.Origin, thrown);
        });

    private static ReplayPlayer Player(TacticRole role, ulong id, int count, int interval)
    {
        var x = new float[count];
        var y = new float[count];
        var z = new float[count];
        var yaw = new float[count];
        var health = new byte[count];
        var flags = new ReplayFlags[count];
        var lastYaw = 0f;
        for (var i = 0; i < count; i++)
        {
            var seconds = i * interval / (float)TickRate;
            var at = Sample(role, seconds);
            if (at is not var (px, py, pz))
            {
                // Dead: stay where the role fell.
                if (i > 0)
                {
                    x[i] = x[i - 1];
                    y[i] = y[i - 1];
                    z[i] = z[i - 1];
                    yaw[i] = yaw[i - 1];
                }

                flags[i] = i > 0 && flags[i - 1] != ReplayFlags.None ? ReplayFlags.Present : ReplayFlags.None;
                continue;
            }

            x[i] = px;
            y[i] = py;
            z[i] = pz;
            if (Sample(role, seconds + 0.5f) is var (nx, ny, _) && (MathF.Abs(nx - px) > 1 || MathF.Abs(ny - py) > 1))
                lastYaw = MathF.Atan2(ny - py, nx - px) * 180f / MathF.PI;
            yaw[i] = lastYaw;
            health[i] = 100;
            flags[i] = ReplayFlags.Present | ReplayFlags.Alive;
        }

        return new ReplayPlayer(id, role.Team, x, y, z, yaw, health, flags, Array.Empty<TraceWeapon>());
    }

    /// <summary>The role's position at a time, interpolated between its samples; null when dead or past the end.</summary>
    private static (float X, float Y, float Z)? Sample(TacticRole role, float seconds)
    {
        var f = seconds / TacticRecording.SampleSeconds;
        var a = (int)MathF.Floor(f);
        if (a < 0 || a >= role.X.Length || float.IsNaN(role.X[a]))
            return null;
        var b = Math.Min(a + 1, role.X.Length - 1);
        if (float.IsNaN(role.X[b]))
            return (role.X[a], role.Y[a], role.Z[a]);
        var t = f - a;
        return (role.X[a] + (role.X[b] - role.X[a]) * t, role.Y[a] + (role.Y[b] - role.Y[a]) * t, role.Z[a] + (role.Z[b] - role.Z[a]) * t);
    }
}
