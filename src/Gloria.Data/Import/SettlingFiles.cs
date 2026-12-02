namespace Gloria.Data.Import;

/// <summary>
/// Files that appeared in a watched folder and may still be written: CS2 downloads a demo over several seconds, and
/// a copy takes as long. A file has settled once its size has stayed the same for a quiet period.
/// </summary>
public sealed class SettlingFiles(TimeSpan quiet)
{
    private readonly Dictionary<string, (long Size, DateTimeOffset Since)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public int Count
    {
        get
        {
            lock (_lock)
                return _pending.Count;
        }
    }

    /// <summary>The file was created or changed.</summary>
    public void Saw(string path, DateTimeOffset now)
    {
        lock (_lock)
            _pending[path] = (-1, now);
    }

    public void Clear()
    {
        lock (_lock)
            _pending.Clear();
    }

    /// <summary>
    /// The files whose size hasn't changed for the quiet period, which are then forgotten. Files that are gone
    /// (<paramref name="sizeOf"/> returns null) are forgotten too; empty ones keep waiting.
    /// </summary>
    public IReadOnlyList<string> Settled(DateTimeOffset now, Func<string, long?> sizeOf)
    {
        var settled = new List<string>();
        lock (_lock)
        {
            foreach (var (path, (size, since)) in _pending.ToList())
            {
                if (sizeOf(path) is not { } current)
                {
                    _pending.Remove(path);
                }
                else if (current != size)
                {
                    _pending[path] = (current, now);
                }
                else if (current > 0 && now - since >= quiet)
                {
                    _pending.Remove(path);
                    settled.Add(path);
                }
            }
        }

        return settled;
    }
}
