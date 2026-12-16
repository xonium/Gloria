namespace Gloria.Core.Highlights;

/// <summary>What a highlight is ranked by.</summary>
/// <param name="Damage">Health the player removed from opponents over the span (multi-frags and aces).</param>
/// <param name="SpanSeconds">From the first damage on a victim of the chain to the last kill.</param>
/// <param name="FlickDegrees">How far the crosshair turned onto the opponent (flicks).</param>
/// <param name="FlickSeconds">From the start of the turn to the first shot (flicks).</param>
public readonly record struct HighlightScore(
    HighlightKind Kind,
    int Kills,
    int Headshots,
    int Damage = 0,
    double SpanSeconds = 0,
    float FlickDegrees = 0,
    double FlickSeconds = 0)
{
    /// <summary>Damage per second over the span, never divided by less than <see cref="HighlightThresholds.MinSpanSeconds"/>.</summary>
    public double DamagePerSecond => Damage / Math.Max(SpanSeconds, HighlightThresholds.MinSpanSeconds);

    /// <summary>Degrees per second of a flick.</summary>
    public double FlickSpeed => FlickSeconds > 0 ? FlickDegrees / FlickSeconds : 0;

    /// <summary>The number ranked on within a kind and kill count: damage per second, or a flick's speed.</summary>
    public double Value => Kind == HighlightKind.Flick ? FlickSpeed : DamagePerSecond;

    /// <summary>
    /// Best first: aces, then multi-frags, then flicks. Within a kind more kills rank higher, whatever the speed (a 4k
    /// above a faster 3k), then more damage per second (a flick's speed); headshots break ties.
    /// </summary>
    public static IComparer<HighlightScore> BestFirst { get; } = Comparer<HighlightScore>.Create((a, b) =>
    {
        var c = a.Kind.CompareTo(b.Kind);
        if (c == 0)
            c = b.Kills.CompareTo(a.Kills);
        if (c == 0)
            c = b.Value.CompareTo(a.Value);
        if (c == 0)
            c = b.Headshots.CompareTo(a.Headshots);
        return c;
    });
}
