namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure keyboard key-matching and capture precedence rules for consistent Linux and non-US layout handling:
/// accepts either logical or physical Escape (supporting XKB <c>caps:swapescape</c>) and prefers physical keycodes
/// when capturing key bindings.
/// </summary>
public static class InputKeyRules
{
    public static bool IsEscapeKey(long keycode, long physicalKeycode, long escapeKeycode) =>
        keycode == escapeKeycode || physicalKeycode == escapeKeycode;

    public static long PreferredBindKey(long physicalKeycode, long logicalKeycode, long noneKeycode = 0) =>
        physicalKeycode != noneKeycode ? physicalKeycode : logicalKeycode;
}
