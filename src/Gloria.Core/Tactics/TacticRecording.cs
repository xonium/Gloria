using System.Numerics;
using Gloria.Core.Ingestion;
using Gloria.Core.Replays;

namespace Gloria.Core.Tactics;

/// <summary>
/// A tactic as a group played it, for the tactics builder spike (docs/tactics-builder.md): every role's path from the
/// start (t0) and the utility they threw, by where and when it went off. A plan and an attempt at it have the same
/// shape, so <see cref="TacticScorer"/> compares two of these.
/// </summary>
/// <param name="Seconds">How long the tactic runs from t0.</param>
public sealed record TacticRecording(
    string Map,
    string Name,
    float Seconds,
    IReadOnlyList<TacticRole> Roles,
    IReadOnlyList<TacticUtility> Utility)
{
    public const int Version = 1;

    /// <summary>Seconds between two path samples.</summary>
    public const float SampleSeconds = 0.25f;

    /// <summary>
    /// Cuts a recording out of a round replay, from the end of the freeze time (t0) for <paramref name="seconds"/>
    /// (default: to the end of the round). Roles are the players of <paramref name="team"/>, or everyone.
    /// </summary>
    public static TacticRecording FromReplay(
        RoundReplay replay, string map, string name, Func<ulong, string> nameOf, Team? team = null, float? seconds = null)
    {
        var t0 = replay.FreezeEndTick;
        var length = Math.Min(seconds ?? float.MaxValue, (replay.LastTick - t0) / (float)replay.TickRate);
        length = Math.Max(0, length);
        var samples = (int)MathF.Floor(length / SampleSeconds) + 1;

        var players = replay.Players.Where(p => team is null || p.Team == team).ToList();
        var roles = players.Select(p =>
        {
            float[] x = new float[samples], y = new float[samples], z = new float[samples];
            for (var i = 0; i < samples; i++)
            {
                var sample = (int)Math.Round(replay.SampleOf(t0 + i * SampleSeconds * replay.TickRate));
                var there = p.Has(sample, ReplayFlags.Present | ReplayFlags.Alive);
                x[i] = there ? p.X[sample] : float.NaN;
                y[i] = there ? p.Y[sample] : float.NaN;
                z[i] = there ? p.Z[sample] : float.NaN;
            }

            return new TacticRole(nameOf(p.SteamId), p.SteamId, p.Team, x, y, z);
        }).ToList();

        var endTick = t0 + length * replay.TickRate;
        var utility = replay.Utility
            .Where(u => u.StartTick >= t0 && u.StartTick <= endTick && u.Thrower is not null)
            .Select(u => (Utility: u, Role: players.FindIndex(p => p.SteamId == u.Thrower)))
            .Where(x => x.Role >= 0)
            .Select(x => new TacticUtility(
                x.Role,
                x.Utility.Kind,
                (x.Utility.StartTick - t0) / (float)replay.TickRate,
                x.Utility.Position,
                x.Utility.ThrowOrigin,
                x.Utility.ThrowTick is { } thrown ? (thrown - t0) / (float)replay.TickRate : null))
            .OrderBy(u => u.Seconds)
            .ToList();

        return new TacticRecording(map, name, length, roles, utility);
    }
}

/// <summary>One player's path, sampled every <see cref="TacticRecording.SampleSeconds"/> from t0; NaN while dead.</summary>
public sealed record TacticRole(string Name, ulong SteamId, Team Team, float[] X, float[] Y, float[] Z)
{
    /// <summary>Where the role was at <paramref name="seconds"/> after t0, or null when dead or past the end.</summary>
    public Vector3? At(float seconds)
    {
        var i = (int)MathF.Round(seconds / TacticRecording.SampleSeconds);
        if (i < 0 || i >= X.Length || float.IsNaN(X[i]))
            return null;
        return new Vector3(X[i], Y[i], Z[i]);
    }

    /// <summary>The last sample where the role was alive, as seconds after t0.</summary>
    public float? LastAlive
    {
        get
        {
            for (var i = X.Length - 1; i >= 0; i--)
            {
                if (!float.IsNaN(X[i]))
                    return i * TacticRecording.SampleSeconds;
            }

            return null;
        }
    }
}

/// <param name="Role">Index into <see cref="TacticRecording.Roles"/>.</param>
/// <param name="Seconds">When it went off (a smoke bloomed, a flash or HE exploded, a fire started), after t0.</param>
/// <param name="Position">Where it went off.</param>
/// <param name="Origin">Where it was thrown from, when known.</param>
/// <param name="ThrownSeconds">When it was thrown, after t0, when known.</param>
public readonly record struct TacticUtility(
    int Role,
    GrenadeKind Kind,
    float Seconds,
    Vector3 Position,
    Vector3? Origin = null,
    float? ThrownSeconds = null);
