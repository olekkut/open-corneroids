using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Player;

/// <summary>
/// Cycles block placement orientations for R and middle-mouse presses: the block's top turns through all six axis
/// directions, and after all six the spin advances by one quarter turn so every press changes the facing and all 24
/// cube orientations come round.
/// </summary>
public static class OrientationCycle
{
    /// <summary>Returns the next placement orientation after <paramref name="current"/>.</summary>
    public static Orientation Next(Orientation current)
    {
        var next = current.NextUp();
        return next.Up == Orientation.Default.Up ? next.NextSpin() : next;
    }
}
