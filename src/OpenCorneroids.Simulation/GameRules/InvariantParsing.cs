using System.Globalization;
using System.Text;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Culture-invariant integer parsing, world-seed resolution, and UI number/timestamp formatting so non-US locales
/// (such as Swedish or Finnish, whose <see cref="NumberFormatInfo.NegativeSign"/> is Unicode U+2212, or Polish/German,
/// which use comma decimals) parse ASCII command-line/menu input and render consistent HUD text.
/// </summary>
public static class InvariantParsing
{
    public static bool TryParseInt(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Resolves a world seed from text: an ASCII integer is used as is, other non-empty text is hashed with FNV-1a
    /// (UTF-8), and empty or whitespace text obtains a random seed from <paramref name="nextRandom"/>.
    /// </summary>
    public static int ParseSeed(string? text, Func<int> nextRandom)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return nextRandom();
        if (TryParseInt(trimmed, out var seed)) return seed;
        uint hash = 2166136261;
        foreach (var b in Encoding.UTF8.GetBytes(trimmed))
            hash = (hash ^ b) * 16777619;
        return (int)hash;
    }

    /// <summary>Default numeric formatting for slider readouts.</summary>
    public static string FormatSliderValue(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>ISO-like local save timestamp ("yyyy-MM-dd HH:mm") independent of locale date/time separators.</summary>
    public static string FormatSavedTimestamp(DateTime localTime) =>
        localTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
