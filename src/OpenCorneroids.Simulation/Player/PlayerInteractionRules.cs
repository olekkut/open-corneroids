namespace OpenCorneroids.Simulation.Player;

/// <summary>
/// Pure interaction reach, console-binding target eligibility, and crosshair prompt rules.
/// </summary>
public static class PlayerInteractionRules
{
    /// <summary>
    /// Whether E and F reach the aimed block (<paramref name="useReach"/>). A pinned aim always reaches.
    /// </summary>
    public static bool CanUseTarget(bool hasTarget, bool hasPinnedAim, float aimDistance, float useReach) =>
        hasTarget && (hasPinnedAim || aimDistance <= useReach);

    /// <summary>
    /// Whether a target block on the console's grid can be bound by the currently equipped console tool.
    /// </summary>
    public static bool CanBindTarget(
        bool isCameraTool,
        bool gunsOnlyConsole,
        bool targetIsCamera,
        bool targetIsThruster,
        bool targetIsGun)
    {
        if (isCameraTool) return targetIsCamera;
        return gunsOnlyConsole ? targetIsGun : (targetIsThruster || targetIsGun);
    }

    /// <summary>
    /// Formats the crosshair hint text for the current tool or aimed block.
    /// </summary>
    public static string BuildCenterPrompt(
        bool windowOpen,
        bool seated,
        bool hasCameraBindTool,
        bool hasTriggerBindTool,
        bool hasBeaconTool,
        string beaconPrompt,
        bool showHints,
        bool canUseTarget,
        bool isConsole,
        bool canEditPowered,
        bool canUseBlock)
    {
        if (windowOpen || seated) return "";
        if (hasCameraBindTool) return "Choose a camera block you wish to bind to the console!";
        if (hasTriggerBindTool) return "Choose blocks you wish to control!\n\nPress F again to assign keys!";
        if (hasBeaconTool) return beaconPrompt;
        if (!showHints || !canUseTarget) return "";
        if (isConsole) return "F to edit\nE to use";
        return (canEditPowered, canUseBlock) switch
        {
            (true, true) => "F to edit\nE to use",
            (true, false) => "F to edit",
            (false, true) => "E to use",
            _ => "",
        };
    }
}
