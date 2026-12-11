using System.Text.Json;
using Gloria.Core.Ingestion;
using Gloria.Core.Strategies;

namespace Gloria.Data;

/// <summary>
/// The names the user gave strategies, per map and side, in the <c>strategy-nicknames</c> setting. Each keeps the
/// strategy's rounds at the time, by demo content hash, so it finds the strategy again after new imports and
/// re-analysis (<see cref="StrategyNicknames.Match"/>). A nickname applies whatever the buy filter.
/// </summary>
public sealed class StrategyNicknameStore(AppSettings settings)
{
    public const string Key = "strategy-nicknames";

    private sealed record Entry(string Map, string Side, string Name, List<string> Rounds);

    public IReadOnlyList<StrategyNickname> For(string map, Team side) =>
        Load()
            .Where(e => Same(e, map, side))
            .Select(e => new StrategyNickname(e.Name, e.Rounds))
            .ToList();

    /// <summary>
    /// Names a strategy: drops the nickname it had (<paramref name="previous"/>), then saves <paramref name="name"/> with
    /// the strategy's rounds. An empty name only drops it.
    /// </summary>
    public void Set(string map, Team side, string? previous, string? name, IEnumerable<string> rounds)
    {
        var entries = Load();
        name = name?.Trim();
        entries.RemoveAll(e => Same(e, map, side) && (e.Name == previous || e.Name == name));
        if (!string.IsNullOrEmpty(name))
            entries.Add(new Entry(map, SideKey(side), name, rounds.Distinct().ToList()));
        settings.Set(Key, entries.Count == 0 ? null : JsonSerializer.Serialize(entries));
    }

    private List<Entry> Load()
    {
        if (settings.Get(Key) is not { Length: > 0 } json)
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<Entry>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool Same(Entry e, string map, Team side) =>
        string.Equals(e.Map, map, StringComparison.OrdinalIgnoreCase) && e.Side == SideKey(side);

    private static string SideKey(Team side) => side == Team.CounterTerrorist ? "ct" : "t";
}
