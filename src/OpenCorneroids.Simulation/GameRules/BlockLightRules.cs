namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure visibility rule for block-mounted lights: a light shines only while global dynamic lighting
/// (<c>cl_lighting</c>) is enabled and the owning block's power network is active.
/// </summary>
public static class BlockLightRules
{
    public static bool IsLightVisible(bool lightingEnabled, bool blockActive) =>
        lightingEnabled && blockActive;
}
