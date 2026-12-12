using OpenCorneroids.Simulation.Creatures;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Dynamic-light registration and initial-visibility rules for world and creature emitters governed by
/// <c>cl_lighting</c>.
/// </summary>
public static class DynamicLightRules
{
    public const string LightGroup = "dynamic_lights";

    /// <summary>Whether this creature carries a dynamic point light that must obey <c>cl_lighting</c>.</summary>
    public static bool HasDynamicLight(CreatureKind kind) => kind == CreatureKind.Scavenger;

    /// <summary>Initial visibility of a newly registered dynamic light.</summary>
    public static bool InitialVisible(CvarStore cvars)
    {
        ArgumentNullException.ThrowIfNull(cvars);
        return cvars.Bool(Cvars.Lighting);
    }

    /// <summary>Registers a dynamic light in <see cref="LightGroup"/> and applies its initial visibility.</summary>
    public static void RegisterLight(CvarStore cvars, Action<string> addToGroup, Action<bool> setVisible)
    {
        ArgumentNullException.ThrowIfNull(cvars);
        ArgumentNullException.ThrowIfNull(addToGroup);
        ArgumentNullException.ThrowIfNull(setVisible);
        addToGroup(LightGroup);
        setVisible(InitialVisible(cvars));
    }
}
