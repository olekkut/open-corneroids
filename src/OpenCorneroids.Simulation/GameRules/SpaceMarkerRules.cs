namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Visibility and alpha calculation for 3D space markers (asteroids, ships, beacons). Ships use their tight
/// <c>LocalExtent.Radius</c> rather than half their grid dimension so small ships in 64³ or 128³ grids stay marked
/// at short range outside their hull.
/// </summary>
public static class SpaceMarkerRules
{
    public const float NearFadeMeters = 20f;
    public const float FarFadeRangeMeters = 3000f;
    public const float MinAlpha = 0.35f;
    public const float MaxAlpha = 0.85f;

    /// <summary>Sanitizes a body's tight extent radius for marker culling and near fade-in.</summary>
    public static float BodyRadius(float localExtentRadius) =>
        float.IsFinite(localExtentRadius) && localExtentRadius > 0f ? localExtentRadius : 0f;

    /// <summary>
    /// Computes whether a marker should be drawn and its opacity. Returns false when the target is behind the camera
    /// or the camera is inside <paramref name="bodyRadius"/>.
    /// </summary>
    public static bool TryAlpha(float distance, float bodyRadius, bool behindCamera, bool fadeNear, out float alpha)
    {
        float radius = BodyRadius(bodyRadius);
        if (behindCamera || !float.IsFinite(distance) || distance < radius)
        {
            alpha = 0f;
            return false;
        }
        float near = fadeNear ? Math.Clamp((distance - radius) / NearFadeMeters, 0f, 1f) : 1f;
        alpha = near * Math.Clamp(1.4f - distance / FarFadeRangeMeters, MinAlpha, MaxAlpha);
        return true;
    }
}
