namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Stable integer ID table for live grid/ship instances with explicit pruning so destroyed ships are released from
/// both the lookup dictionary and backing slot list without shifting the IDs of surviving grids.
/// </summary>
public sealed class GridIdTable<T>
    where T : class
{
    readonly Dictionary<T, int> _ids = new();
    readonly List<T?> _byId = [];
    readonly List<(T Item, int Id)> _toPrune = [];

    /// <summary>Number of currently tracked (unpruned) instances.</summary>
    public int Count => _ids.Count;

    /// <summary>Returns the stable ID of <paramref name="item"/>, assigning a new slot if not already tracked.</summary>
    public int GetOrAdd(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_ids.TryGetValue(item, out int id)) return id;
        id = _byId.Count;
        _byId.Add(item);
        _ids[item] = id;
        return id;
    }

    /// <summary>Returns the live instance at <paramref name="id"/>, or null if absent, pruned, or no longer alive.</summary>
    public T? GetLive(int id, Func<T, bool> isAlive) =>
        id >= 0 && id < _byId.Count && _byId[id] is { } item && isAlive(item) ? item : null;

    /// <summary>
    /// Drops every entry for which <paramref name="isAlive"/> returns false from both the dictionary and backing slot
    /// list (nulling its slot so surviving IDs stay stable). Returns the number of pruned entries.
    /// </summary>
    public int Prune(Func<T, bool> isAlive)
    {
        ArgumentNullException.ThrowIfNull(isAlive);
        _toPrune.Clear();
        foreach (var kv in _ids)
        {
            if (!isAlive(kv.Key))
                _toPrune.Add((kv.Key, kv.Value));
        }

        for (int i = 0; i < _toPrune.Count; i++)
        {
            var (item, id) = _toPrune[i];
            _ids.Remove(item);
            if (id >= 0 && id < _byId.Count) _byId[id] = null;
        }

        int removed = _toPrune.Count;
        _toPrune.Clear();
        return removed;
    }
}
