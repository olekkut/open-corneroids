namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Context-scoped cache for derived mesh/model parts. Changing the context clears cached entries automatically, and
/// <see cref="Clear"/> drops both cached parts and the strong reference to <typeparamref name="TContext"/> so
/// session-scoped resources (such as textures and palettes) are never pinned past the life of a world.
/// </summary>
public sealed class ScopedPartCache<TContext, TKey, TPart>
    where TKey : notnull
{
    readonly Dictionary<TKey, TPart> _parts = new();
    TContext? _context;
    bool _hasContext;

    public int Count => _parts.Count;

    public bool HasContext => _hasContext;

    public TPart GetOrAdd(TContext context, TKey key, Func<TPart> build)
    {
        if (!_hasContext || !EqualityComparer<TContext>.Default.Equals(_context, context))
        {
            _parts.Clear();
            _context = context;
            _hasContext = true;
        }

        if (!_parts.TryGetValue(key, out var part))
            _parts[key] = part = build();
        return part;
    }

    public void Clear()
    {
        _parts.Clear();
        _context = default;
        _hasContext = false;
    }
}
