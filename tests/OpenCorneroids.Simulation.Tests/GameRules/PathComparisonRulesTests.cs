using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class PathComparisonRulesTests
{
    [Fact]
    public void IsInsideDirectory_CaseSensitive_RejectsSiblingFolderDifferingOnlyInCase()
    {
        Assert.False(PathComparisonRules.IsInsideDirectory(
            folderFullPath: "/var/data/OpenCorneroids",
            candidateFullPath: "/var/data/opencorneroids/other.cfg",
            caseSensitive: true,
            directorySeparator: '/'));

        Assert.True(PathComparisonRules.IsInsideDirectory(
            folderFullPath: "/var/data/OpenCorneroids",
            candidateFullPath: "/var/data/OpenCorneroids/autoexec.cfg",
            caseSensitive: true,
            directorySeparator: '/'));
    }

    [Fact]
    public void IsInsideDirectory_CaseInsensitive_AcceptsCaseVariantOnWindowsOrMac()
    {
        Assert.True(PathComparisonRules.IsInsideDirectory(
            folderFullPath: @"C:\Data\OpenCorneroids",
            candidateFullPath: @"C:\Data\opencorneroids\autoexec.cfg",
            caseSensitive: false,
            directorySeparator: '\\'));

        Assert.False(PathComparisonRules.IsInsideDirectory(
            folderFullPath: @"C:\Data\OpenCorneroids",
            candidateFullPath: @"C:\Data\OpenCorneroidsExtra\autoexec.cfg",
            caseSensitive: false,
            directorySeparator: '\\'));
    }

    [Fact]
    public void DeduplicateAndPathsEqual_KeepDistinctCaseVariantsWhenCaseSensitive()
    {
        var paths = new[] { "/srv/worlds/asteroid.ocworld", "/srv/worlds/Asteroid.ocworld", "/srv/worlds/asteroid.ocworld" };

        var linuxResult = PathComparisonRules.Deduplicate(paths, caseSensitive: true);
        Assert.Equal(["/srv/worlds/asteroid.ocworld", "/srv/worlds/Asteroid.ocworld"], linuxResult);
        Assert.False(PathComparisonRules.PathsEqual("/srv/worlds/asteroid.ocworld", "/srv/worlds/Asteroid.ocworld", caseSensitive: true));

        var windowsResult = PathComparisonRules.Deduplicate(paths, caseSensitive: false);
        Assert.Equal(["/srv/worlds/asteroid.ocworld"], windowsResult);
        Assert.True(PathComparisonRules.PathsEqual("/srv/worlds/asteroid.ocworld", "/srv/worlds/Asteroid.ocworld", caseSensitive: false));
    }
}
