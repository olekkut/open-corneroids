namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Result of a CLI preview-placement hook (<c>--preview ... --place</c>).</summary>
public enum PlacementOutcomeKind
{
    NothingPlaced,
    ObjectPlaced,
    BlockPlaced,
}

/// <summary>
/// Pure placement-detection rule for <c>WorldView.PlacePreviewed()</c>: recognizes both multi-block objects (which
/// increment object count) and single-cell grid blocks (which bump grid <c>Revision</c> without adding an object).
/// </summary>
public static class PlacementDetectionRules
{
    public static PlacementOutcomeKind Detect(
        int revisionBefore,
        int revisionAfter,
        int objectsBefore,
        int objectsAfter)
    {
        if (objectsAfter > objectsBefore) return PlacementOutcomeKind.ObjectPlaced;
        if (revisionAfter != revisionBefore) return PlacementOutcomeKind.BlockPlaced;
        return PlacementOutcomeKind.NothingPlaced;
    }

    public static string FormatMessage(PlacementOutcomeKind outcome, string? itemName, string? coordinates) =>
        outcome switch
        {
            PlacementOutcomeKind.ObjectPlaced or PlacementOutcomeKind.BlockPlaced =>
                $"--place: placed {itemName ?? "block"}{(string.IsNullOrEmpty(coordinates) ? "" : $" at {coordinates}")}",
            _ => "--place: nothing placed (see the HUD message)",
        };
}
