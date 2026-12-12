using Godot;
using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Game;

/// <summary>
/// Frees a Godot <see cref="Node"/> safely whether it is attached to the active <see cref="SceneTree"/> or still
/// off-tree (for example during asynchronous world setup before <see cref="Main"/> swaps the world into the tree).
/// </summary>
public static class NodeLifetime
{
    public static void FreeSafely(Node? node)
    {
        if (node is null) return;
        bool valid = GodotObject.IsInstanceValid(node);
        bool inTree = valid && node.IsInsideTree();
        switch (NodeDisposalPolicy.Decide(valid, inTree))
        {
            case NodeFreeAction.QueueFree:
                node.QueueFree();
                break;
            case NodeFreeAction.DetachAndFreeImmediately:
                node.GetParent()?.RemoveChild(node);
                node.Free();
                break;
        }
    }
}
