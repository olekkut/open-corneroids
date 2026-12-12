namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pairs event subscription strictly with tree membership (<c>_EnterTree</c> / <c>_ExitTree</c>) so an instance
/// initialized and freed off-tree never registers a lingering handler on a process-wide store (such as static
/// <c>CvarStore.Changed</c>).
/// </summary>
public sealed class TreeSubscriptionGate
{
    public bool IsSubscribed { get; private set; }

    public bool OnEnterTree(Action subscribe)
    {
        if (IsSubscribed) return false;
        subscribe();
        IsSubscribed = true;
        return true;
    }

    public bool OnExitTree(Action unsubscribe)
    {
        if (!IsSubscribed) return false;
        IsSubscribed = false;
        unsubscribe();
        return true;
    }
}
