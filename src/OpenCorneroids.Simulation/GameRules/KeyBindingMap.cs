namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure key-binding conflict resolution: rebinding an action to a key removes that key from every other action's
/// primary and secondary key bindings so no single key triggers two actions at once.
/// </summary>
public static class KeyBindingMap
{
    /// <summary>
    /// Rebinds <paramref name="targetAction"/> to <paramref name="newKey"/> (or unbinds it when
    /// <paramref name="isNone"/> is true), clearing <paramref name="newKey"/> from all keys of every other action.
    /// </summary>
    public static void Rebind<TKey>(
        IDictionary<string, List<TKey>> bindings,
        string targetAction,
        TKey newKey,
        Func<TKey, bool> isNone,
        IEqualityComparer<TKey>? keyComparer = null)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(targetAction);
        ArgumentNullException.ThrowIfNull(isNone);
        keyComparer ??= EqualityComparer<TKey>.Default;

        bool hasKey = !isNone(newKey);
        if (hasKey)
        {
            foreach (var (action, keys) in bindings)
            {
                if (string.Equals(action, targetAction, StringComparison.Ordinal)) continue;
                keys.RemoveAll(k => keyComparer.Equals(k, newKey));
            }
        }

        if (!bindings.TryGetValue(targetAction, out var targetKeys))
        {
            targetKeys = [];
            bindings[targetAction] = targetKeys;
        }

        targetKeys.Clear();
        if (hasKey)
            targetKeys.Add(newKey);
    }

    /// <summary>String-key convenience overload (case-insensitive by default).</summary>
    public static void Rebind(
        IDictionary<string, List<string>> bindings,
        string targetAction,
        string? newKey,
        StringComparer? keyComparer = null) =>
        Rebind(
            bindings,
            targetAction,
            newKey ?? "",
            static k => string.IsNullOrEmpty(k),
            keyComparer ?? StringComparer.OrdinalIgnoreCase);
}
