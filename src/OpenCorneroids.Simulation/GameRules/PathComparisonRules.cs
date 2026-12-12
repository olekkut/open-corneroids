namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// OS-aware filesystem path comparison rules: case-sensitive (<see cref="StringComparison.Ordinal"/>) on Linux and
/// other case-sensitive filesystems, case-insensitive on Windows and macOS.
/// </summary>
public static class PathComparisonRules
{
    public static bool IsCaseSensitiveOs =>
        !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS();

    public static StringComparison Comparison(bool caseSensitive) =>
        caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static StringComparer Comparer(bool caseSensitive) =>
        caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public static StringComparison OsComparison => Comparison(IsCaseSensitiveOs);

    public static StringComparer OsComparer => Comparer(IsCaseSensitiveOs);

    /// <summary>True when <paramref name="candidateFullPath"/> lies strictly inside <paramref name="folderFullPath"/>.</summary>
    public static bool IsInsideDirectory(string folderFullPath, string candidateFullPath, bool caseSensitive, char directorySeparator)
    {
        if (string.IsNullOrEmpty(folderFullPath) || string.IsNullOrEmpty(candidateFullPath))
            return false;
        string prefix = folderFullPath.TrimEnd(directorySeparator) + directorySeparator;
        return candidateFullPath.StartsWith(prefix, Comparison(caseSensitive));
    }

    public static bool IsInsideDirectory(string folderFullPath, string candidateFullPath) =>
        IsInsideDirectory(folderFullPath, candidateFullPath, IsCaseSensitiveOs, Path.DirectorySeparatorChar);

    public static bool PathsEqual(string a, string b, bool caseSensitive) =>
        string.Equals(a, b, Comparison(caseSensitive));

    public static bool PathsEqual(string a, string b) =>
        PathsEqual(a, b, IsCaseSensitiveOs);

    /// <summary>Deduplicates paths preserving order under the requested case sensitivity.</summary>
    public static List<string> Deduplicate(IEnumerable<string> paths, bool caseSensitive)
    {
        var seen = new HashSet<string>(Comparer(caseSensitive));
        var result = new List<string>();
        foreach (var path in paths)
            if (seen.Add(path)) result.Add(path);
        return result;
    }
}
