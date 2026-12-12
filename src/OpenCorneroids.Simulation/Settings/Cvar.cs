using System.Globalization;
using System.Text;

namespace OpenCorneroids.Simulation.Settings;

/// <summary>Where a setting lives and who may change it.</summary>
[Flags]
public enum CvarFlags
{
    None = 0,
    /// <summary>A game rule (<c>sv_</c>): saved with the world, and in multiplayer owned by the server.</summary>
    World = 1,
    /// <summary>A player preference (<c>cl_</c>): saved in the player's own config file, whatever world is loaded.</summary>
    User = 2,
    /// <summary>Only changes while <c>sv_cheats</c> is 1, and goes back to its default when cheats are turned off.</summary>
    Cheat = 4,
}

/// <summary>The kind of value a setting holds. Numeric settings keep a <see cref="double"/>; string settings keep sanitized text.</summary>
public enum CvarKind
{
    /// <summary>0 or 1; accepts on/off, true/false, yes/no.</summary>
    Bool,
    /// <summary>A whole number.</summary>
    Int,
    /// <summary>A real number.</summary>
    Float,
    /// <summary>Ours: a single-line sanitized text value (such as the multiplayer player name).</summary>
    String,
}

/// <summary>
/// The definition of one console setting: its name, the default (the original game's value where the original has
/// one), the range it may take and what it does. Values live in a <see cref="CvarStore"/>, so the definitions can be
/// shared freely.
/// </summary>
public sealed class Cvar
{
    public Cvar(string name, CvarKind kind, double defaultValue, CvarFlags flags, string description,
        double min = double.NegativeInfinity, double max = double.PositiveInfinity)
    {
        ValidateCommon(name, flags, description);
        if (kind == CvarKind.String)
            throw new ArgumentException($"Setting '{name}': string settings must use the string constructor.", nameof(kind));
        if (kind == CvarKind.Bool) (min, max) = (0, 1);
        if (min > max) throw new ArgumentException($"Setting '{name}': min {min} is above max {max}.", nameof(min));
        if (!double.IsFinite(defaultValue) || defaultValue < min || defaultValue > max)
            throw new ArgumentException($"Setting '{name}': default {defaultValue} is outside {min}..{max}.", nameof(defaultValue));
        if (kind == CvarKind.Int && defaultValue != Math.Round(defaultValue))
            throw new ArgumentException($"Setting '{name}': default {defaultValue} is not a whole number.", nameof(defaultValue));

        Name = name;
        Kind = kind;
        Default = defaultValue;
        DefaultText = "";
        MaxLength = 0;
        AllowEmpty = false;
        Flags = flags;
        Description = description;
        Min = min;
        Max = max;
    }

    /// <summary>Ours: defines a text-valued setting with a default string and maximum character length.</summary>
    public Cvar(string name, string defaultText, CvarFlags flags, string description, int maxLength = 32, bool allowEmpty = false)
    {
        ValidateCommon(name, flags, description);
        ArgumentNullException.ThrowIfNull(defaultText);
        if (maxLength < 1)
            throw new ArgumentException($"Setting '{name}': maxLength {maxLength} must be at least 1.", nameof(maxLength));

        var sanitized = SanitizeText(defaultText, maxLength);
        if (!allowEmpty && sanitized.Length == 0)
            throw new ArgumentException($"Setting '{name}': default text may not be empty.", nameof(defaultText));
        if (defaultText.Length > maxLength)
            throw new ArgumentException($"Setting '{name}': default text exceeds max length {maxLength}.", nameof(defaultText));

        Name = name;
        Kind = CvarKind.String;
        Default = 0;
        DefaultText = sanitized;
        MaxLength = maxLength;
        AllowEmpty = allowEmpty;
        Flags = flags;
        Description = description;
        Min = 0;
        Max = maxLength;
    }

    static void ValidateCommon(string name, CvarFlags flags, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        if (name.Any(c => char.IsWhiteSpace(c) || c == ';' || c == '"'))
            throw new ArgumentException($"Setting name '{name}' may not contain spaces, ';' or '\"'.", nameof(name));
        if (flags.HasFlag(CvarFlags.World) && flags.HasFlag(CvarFlags.User))
            throw new ArgumentException($"Setting '{name}' cannot be both a world rule and a user preference.", nameof(flags));
    }

    public string Name { get; }
    public CvarKind Kind { get; }
    public double Default { get; }
    /// <summary>Ours: default text for <see cref="CvarKind.String"/> settings; empty for numeric settings.</summary>
    public string DefaultText { get; }
    /// <summary>Ours: maximum character length for <see cref="CvarKind.String"/> settings; 0 for numeric settings.</summary>
    public int MaxLength { get; }
    /// <summary>Ours: whether a <see cref="CvarKind.String"/> setting accepts an empty string after sanitization.</summary>
    public bool AllowEmpty { get; }
    public CvarFlags Flags { get; }
    public string Description { get; }
    public double Min { get; }
    public double Max { get; }

    public bool IsCheat => Flags.HasFlag(CvarFlags.Cheat);

    /// <summary>
    /// The value is read once, when a world loads (the inventory size, for one): changing it does nothing until the
    /// world is loaded again, and the console says so.
    /// </summary>
    public bool AppliesOnLoad { get; init; }

    /// <summary>The default value formatted as raw text (for config files, saves and console help).</summary>
    public string DefaultFormatted => Kind == CvarKind.String ? DefaultText : Format(Default);

    /// <summary>The value as typed in the console and written to config files: <c>1</c>, <c>20</c>, <c>0.25</c>.</summary>
    public string Format(double value)
    {
        if (!double.IsFinite(value))
            return value.ToString(CultureInfo.InvariantCulture);

        return Kind switch
        {
            CvarKind.Bool => value != 0 ? "1" : "0",
            CvarKind.Int when Math.Round(value) is >= long.MinValue and < 9223372036854775808.0 =>
                ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture),
            _ => value.ToString("0.######", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>The allowed values, for help text: <c>0/1</c>, <c>0..512</c>, <c>0.1..50</c>, <c>text, max 24 chars</c>, <c>any</c>.</summary>
    public string RangeText => Kind switch
    {
        CvarKind.Bool => "0/1",
        CvarKind.String => $"text, max {MaxLength} chars",
        _ => (double.IsNegativeInfinity(Min) && double.IsPositiveInfinity(Max))
            ? "any"
            : $"{(double.IsNegativeInfinity(Min) ? "" : Format(Min))}..{(double.IsPositiveInfinity(Max) ? "" : Format(Max))}",
    };

    /// <summary>
    /// Ours: strips control characters, <c>;</c> and <c>"</c> so config lines stay safe, trims surrounding whitespace,
    /// and clamps to <paramref name="maxLength"/> characters.
    /// </summary>
    public static string SanitizeText(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsControl(c) || c == ';' || c == '"') continue;
            sb.Append(c);
        }
        var cleaned = sb.ToString().Trim();
        if (maxLength > 0 && cleaned.Length > maxLength)
            cleaned = cleaned[..maxLength].TrimEnd();
        return cleaned;
    }

    /// <summary>Ours: sanitizes and validates <paramref name="text"/> for a <see cref="CvarKind.String"/> setting.</summary>
    public bool TryParseString(string? text, out string value, out string? error)
    {
        error = null;
        if (Kind != CvarKind.String)
        {
            value = "";
            error = $"{Name} is not a text setting.";
            return false;
        }
        var cleaned = SanitizeText(text, MaxLength);
        if (!AllowEmpty && cleaned.Length == 0)
        {
            value = "";
            error = $"{Name} cannot be empty (up to {MaxLength} characters).";
            return false;
        }
        value = cleaned;
        return true;
    }

    /// <summary>
    /// Reads <paramref name="text"/> as a value of this setting. Out-of-range numbers are refused rather than clamped,
    /// so a typo never silently becomes the limit; whole-number settings refuse fractions.
    /// </summary>
    public bool TryParse(string text, out double value, out string? error)
    {
        value = 0;
        error = null;
        if (Kind == CvarKind.String)
        {
            error = $"{Name} is a text setting ({RangeText}).";
            return false;
        }
        var t = (text ?? "").Trim();
        if (Kind == CvarKind.Bool)
        {
            switch (t.ToLowerInvariant())
            {
                case "1" or "on" or "true" or "yes" or "enable" or "enabled":
                    value = 1;
                    return true;
                case "0" or "off" or "false" or "no" or "disable" or "disabled":
                    value = 0;
                    return true;
                default:
                    error = $"'{t}' is not a valid value for {Name}; expected 0 or 1.";
                    return false;
            }
        }

        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed))
        {
            error = $"'{t}' is not a number; {Name} takes {RangeText}.";
            return false;
        }
        if (Kind == CvarKind.Int && parsed != Math.Round(parsed))
        {
            error = $"{Name} takes whole numbers ({RangeText}).";
            return false;
        }
        if (parsed < Min || parsed > Max)
        {
            error = $"{t} is outside {Name}'s range {RangeText}.";
            return false;
        }
        value = parsed;
        return true;
    }

    public override string ToString() => Name;
}
