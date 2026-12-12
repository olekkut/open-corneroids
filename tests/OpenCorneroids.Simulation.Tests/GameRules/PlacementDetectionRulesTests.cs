using OpenCorneroids.Simulation.GameRules;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class PlacementDetectionRulesTests
{
    [Fact]
    public void Detect_SingleCellBlockBumpingRevisionWithoutAddingObject_ReturnsBlockPlaced()
    {
        var outcome = PlacementDetectionRules.Detect(revisionBefore: 10, revisionAfter: 11, objectsBefore: 2, objectsAfter: 2);

        Assert.Equal(PlacementOutcomeKind.BlockPlaced, outcome);
        Assert.Equal("--place: placed Container at (1, 2, 3)", PlacementDetectionRules.FormatMessage(outcome, "Container", "(1, 2, 3)"));
    }

    [Fact]
    public void Detect_MultiBlockAddingObject_ReturnsObjectPlaced()
    {
        var outcome = PlacementDetectionRules.Detect(revisionBefore: 10, revisionAfter: 11, objectsBefore: 2, objectsAfter: 3);

        Assert.Equal(PlacementOutcomeKind.ObjectPlaced, outcome);
        Assert.Equal("--place: placed Console at (4, 5, 6)", PlacementDetectionRules.FormatMessage(outcome, "Console", "(4, 5, 6)"));
    }

    [Fact]
    public void Detect_UnchangedRevisionAndObjectCount_ReturnsNothingPlaced()
    {
        var outcome = PlacementDetectionRules.Detect(revisionBefore: 10, revisionAfter: 10, objectsBefore: 2, objectsAfter: 2);

        Assert.Equal(PlacementOutcomeKind.NothingPlaced, outcome);
        Assert.Equal("--place: nothing placed (see the HUD message)", PlacementDetectionRules.FormatMessage(outcome, null, null));
    }
}
