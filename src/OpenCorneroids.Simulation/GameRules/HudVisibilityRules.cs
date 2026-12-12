namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure visibility rules for the HUD layer and death overlay: toggling HUD visibility (<c>F6</c>) hides regular HUD
/// elements (crosshair, hotbar, markers, telemetry) without ever hiding the death/respawn dialog.
/// </summary>
public static class HudVisibilityRules
{
    /// <summary>True when the death/respawn overlay must be visible (always when dead, regardless of <c>F6</c>).</summary>
    public static bool IsDeathOverlayVisible(bool deathShown, bool hudHidden) => deathShown;

    /// <summary>True when regular HUD elements (crosshair, hotbar, markers, debug plate) should be visible.</summary>
    public static bool IsHudContentVisible(bool deathShown, bool hudHidden) => !hudHidden;

    /// <summary>True when the owning HUD CanvasLayer itself must stay visible.</summary>
    public static bool IsLayerVisible(bool deathShown, bool hudHidden) => !hudHidden || deathShown;
}
