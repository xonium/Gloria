namespace Gloria.Core.Highlights;

/// <summary>Health the player removed from one opponent at a tick.</summary>
public readonly record struct DamageHit(int Tick, ulong Victim, int Damage);

/// <summary>The damage behind a kill chain and the span it was dealt over.</summary>
/// <param name="SpanStartTick">The first hit on one of the chain's victims, or the first kill without one.</param>
public readonly record struct ChainDamage(int Damage, int SpanStartTick)
{
    /// <summary>
    /// Sums the player's <paramref name="hits"/> from the first hit on one of the chain's victims (no earlier than
    /// <see cref="HighlightThresholds.DamageLeadSeconds"/> before the first kill) to the last kill. Hits on other
    /// opponents inside that span count too. A hit seen twice (two encounters with the same opponent overlap) counts once.
    /// </summary>
    public static ChainDamage Of(KillChain chain, IEnumerable<DamageHit> hits, int tickRate)
    {
        var earliest = chain.FirstTick - (int)Math.Round(HighlightThresholds.DamageLeadSeconds * Math.Max(tickRate, 1));
        var inWindow = hits
            .Where(h => h.Tick >= earliest && h.Tick <= chain.LastTick && h.Damage > 0)
            .DistinctBy(h => (h.Tick, h.Victim))
            .ToList();

        var victims = chain.Kills.Select(k => k.Victim).ToHashSet();
        var start = inWindow.Where(h => victims.Contains(h.Victim)).Select(h => h.Tick).DefaultIfEmpty(chain.FirstTick).Min();
        start = Math.Min(start, chain.FirstTick);
        return new ChainDamage(inWindow.Where(h => h.Tick >= start).Sum(h => h.Damage), start);
    }

    public double SpanSeconds(KillChain chain, int tickRate) => (chain.LastTick - SpanStartTick) / (double)Math.Max(tickRate, 1);
}
