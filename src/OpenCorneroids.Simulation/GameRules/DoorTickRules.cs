namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// World-level door stepping rules: doors advance every frame regardless of whether the player is dead or seated,
/// while player body-blocking checks apply only when the player is alive and unseated.
/// </summary>
public static class DoorTickRules
{
    public static bool ShouldStepDoors(float delta) => float.IsFinite(delta) && delta > 0f;

    public static bool ShouldCheckPlayerBodyBlocker(bool playerDead, bool playerSeated) =>
        !playerDead && !playerSeated;

    /// <summary>
    /// Evaluates whether the player's body blocks a closing door: only calls <paramref name="bodyOverlaps"/> when
    /// the player is alive and on foot.
    /// </summary>
    public static bool IsBlockedByPlayer(bool playerDead, bool playerSeated, Func<bool> bodyOverlaps)
    {
        ArgumentNullException.ThrowIfNull(bodyOverlaps);
        return ShouldCheckPlayerBodyBlocker(playerDead, playerSeated) && bodyOverlaps();
    }

    /// <summary>
    /// Steps world and ship doors independent of player death/seating, passing whether the player body may block
    /// closing doors.
    /// </summary>
    public static bool StepWorldDoors(float delta, bool playerDead, bool playerSeated, Action<float, bool> stepGrids)
    {
        ArgumentNullException.ThrowIfNull(stepGrids);
        if (!ShouldStepDoors(delta)) return false;
        stepGrids(delta, ShouldCheckPlayerBodyBlocker(playerDead, playerSeated));
        return true;
    }
}
