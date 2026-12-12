using System.Globalization;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Display text and badge opacity for a single inventory, container, trash, or hotbar slot.</summary>
public readonly record struct ItemSlotPresentation(string Badge, float BadgeAlpha, string Count);

/// <summary>
/// Pure presentation rule for item slots: preserved unknown items (<c>hasItem == false</c> with <c>count &gt; 0</c>)
/// display a <c>"?"</c> badge and their invariant stack count rather than appearing blank.
/// </summary>
public static class ItemSlotDisplay
{
    public const string UnknownBadge = "?";

    public static ItemSlotPresentation Format(
        string? itemBadge,
        bool hasItem,
        bool hasIcon,
        int count,
        string placeholder,
        string? countOverride = null)
    {
        bool unknownStack = !hasItem && count > 0;
        string badge = hasItem
            ? (hasIcon ? "" : (itemBadge ?? ""))
            : unknownStack ? UnknownBadge : placeholder;
        float alpha = hasItem || unknownStack ? 1f : 0.55f;
        string countText = countOverride
            ?? ((hasItem || unknownStack) && count >= 1
                ? count.ToString(CultureInfo.InvariantCulture)
                : "");
        return new ItemSlotPresentation(badge, alpha, countText);
    }
}
