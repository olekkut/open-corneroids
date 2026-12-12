namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Unified mouse-capture decision shared across in-world overlays (debug console, in-world windows, modal menus,
/// beacon dialog, multiplayer chat input, death screen, and locked scripted runs), so closing one overlay never
/// captures the mouse while another blocker remains active.
/// </summary>
public static class MouseCapturePolicy
{
    public static bool ShouldCaptureMouse(
        bool windowsOpen,
        bool menusOpen,
        bool consoleOpen,
        bool beaconDialogOpen,
        bool isDead,
        bool inputLocked,
        bool chatOpen = false) =>
        !windowsOpen && !menusOpen && !consoleOpen && !beaconDialogOpen && !isDead && !inputLocked && !chatOpen;

    /// <summary>True when pressing F1 may open the welcome/help overlay (never while dead or over another window).</summary>
    public static bool CanOpenHelp(bool isDead, bool windowOpen) => !isDead && !windowOpen;
}
