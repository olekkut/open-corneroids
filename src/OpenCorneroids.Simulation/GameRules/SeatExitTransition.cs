namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Snapshot of seat, held-button, and HUD flags changed when leaving a ship pilot seat.</summary>
public readonly record struct SeatSessionState(
    bool Seated,
    bool HasSeatLookBehindCamera,
    bool PrimaryHeld,
    bool SecondaryHeld,
    bool PilotingHud,
    bool SelectionVisible,
    bool ShowingOnFootControls,
    bool BoardedVisible);

/// <summary>
/// Pure state transitions for exiting a pilot seat: both voluntary <see cref="StandUp"/> and abrupt
/// <see cref="OnShipDestroyed"/> clear held mouse buttons and restore on-foot HUD controls hints; only
/// <see cref="StandUp"/> leaves the player boarded on the ship.
/// </summary>
public static class SeatExitTransition
{
    public static SeatSessionState StandUp(SeatSessionState _) =>
        new(
            Seated: false,
            HasSeatLookBehindCamera: false,
            PrimaryHeld: false,
            SecondaryHeld: false,
            PilotingHud: false,
            SelectionVisible: true,
            ShowingOnFootControls: true,
            BoardedVisible: true);

    public static SeatSessionState OnShipDestroyed(SeatSessionState _) =>
        new(
            Seated: false,
            HasSeatLookBehindCamera: false,
            PrimaryHeld: false,
            SecondaryHeld: false,
            PilotingHud: false,
            SelectionVisible: true,
            ShowingOnFootControls: true,
            BoardedVisible: false);
}
