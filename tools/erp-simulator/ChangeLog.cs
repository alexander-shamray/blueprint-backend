namespace ErpSimulator;

/// <summary>Records by key, each at the moment it last changed, so a full read and a read since a cursor are one.
/// </summary>
internal sealed class ChangeLog<T>
{
    private readonly Dictionary<string, long> _at = new(StringComparer.Ordinal);
    private readonly SortedList<long, T> _records = [];
    private Action? _script;
    private long _scriptedAt;

    /// <summary>The position of the last change, and zero before any.</summary>
    public long Last { get; private set; }

    public IEnumerable<T> Records => _records.Values;

    public void Set(string key, T record)
    {
        if (_at.TryGetValue(key, out long before))
            _records.Remove(before);

        _at[key] = ++Last;
        _records[Last] = record;
    }

    public bool Holds(string key) => _at.ContainsKey(key);

    public T Get(string key) => _records[_at[key]];

    /// <summary>Has <paramref name="script"/> happen just before the first read from where the log ends now.</summary>
    public void Script(Action script)
    {
        _script = script;
        _scriptedAt = Last;
    }

    /// <summary>Every record that changed after a position, oldest change first.</summary>
    public IReadOnlyList<KeyValuePair<long, T>> After(long position)
    {
        if (_script is { } script && position >= _scriptedAt)
        {
            _script = null;
            script();
        }

        return [.. _records.Where(entry => entry.Key > position)];
    }
}
