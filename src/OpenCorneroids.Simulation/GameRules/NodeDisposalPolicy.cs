namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Disposal strategy for a scene node depending on whether it is valid and inside the active SceneTree.</summary>
public enum NodeFreeAction
{
    None,
    QueueFree,
    DetachAndFreeImmediately,
}

/// <summary>
/// Pure decision rule for safely freeing a scene-graph node: calling <c>QueueFree</c> on a node outside the
/// SceneTree fails and leaks the node, so off-tree nodes must be detached from any parent and freed immediately.
/// </summary>
public static class NodeDisposalPolicy
{
    public static NodeFreeAction Decide(bool isInstanceValid, bool isInsideTree) =>
        !isInstanceValid ? NodeFreeAction.None
        : isInsideTree ? NodeFreeAction.QueueFree
        : NodeFreeAction.DetachAndFreeImmediately;
}
