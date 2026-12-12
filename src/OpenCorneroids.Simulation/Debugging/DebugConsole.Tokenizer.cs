using System.Globalization;

namespace OpenCorneroids.Simulation.Debugging;

public sealed partial class DebugConsole
{
    /// <summary>A line without its <c>//</c> comment (outside quotes).</summary>
    static string StripComment(string line)
    {
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuotes = !inQuotes;
            else if (!inQuotes && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/') return line[..i];
        }
        return line;
    }

    static IEnumerable<string> SplitStatements(string line)
    {
        int start = 0;
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuotes = !inQuotes;
            else if (line[i] == ';' && !inQuotes)
            {
                yield return line[start..i];
                start = i + 1;
            }
        }
        if (start <= line.Length) yield return line[start..];
    }

    static List<string> Tokenize(string statement)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < statement.Length)
        {
            while (i < statement.Length && char.IsWhiteSpace(statement[i])) i++;
            if (i >= statement.Length) break;

            if (statement[i] == '"')
            {
                i++;
                int start = i;
                while (i < statement.Length && statement[i] != '"') i++;
                tokens.Add(statement[start..i]);
                if (i < statement.Length) i++;
            }
            else
            {
                int start = i;
                while (i < statement.Length && !char.IsWhiteSpace(statement[i])) i++;
                tokens.Add(statement[start..i]);
            }
        }
        return tokens;
    }

    static bool TryParseBool(string token, out bool value)
    {
        switch (token.ToLowerInvariant())
        {
            case "on" or "true" or "1" or "yes" or "enable":
                value = true;
                return true;
            case "off" or "false" or "0" or "no" or "disable":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    static bool TryParseCoord(string token, float current, out float result)
    {
        if (token.StartsWith('~'))
        {
            if (token.Length == 1)
            {
                result = current;
                return float.IsFinite(result);
            }
            if (float.TryParse(token[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out float offset) && float.IsFinite(offset))
            {
                result = current + offset;
                return float.IsFinite(result);
            }
            result = 0f;
            return false;
        }
        return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && float.IsFinite(result);
    }
}
