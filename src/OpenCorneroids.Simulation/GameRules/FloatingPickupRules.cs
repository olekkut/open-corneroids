namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure pickup eligibility rules for floating world items: dead players neither start picking up items nor receive
/// an in-flight pickup, so items dropped on death (<c>sv_death_drop_items 1</c>) stay floating until respawn.
/// </summary>
public static class FloatingPickupRules
{
    /// <summary>True when a floating item may begin flying toward the player.</summary>
    public static bool CanStartPickup(
        double age,
        double pickupDelay,
        bool playerDead,
        float distance,
        float pickupReach,
        bool inventoryHasRoom) =>
        !playerDead
        && inventoryHasRoom
        && double.IsFinite(age)
        && double.IsFinite(pickupDelay)
        && age >= pickupDelay
        && float.IsFinite(distance)
        && float.IsFinite(pickupReach)
        && distance >= 0f
        && pickupReach >= 0f
        && distance <= pickupReach;

    /// <summary>True when an item already flying toward the player may finish pickup.</summary>
    public static bool CanContinuePickup(bool playerDead) => !playerDead;
}
