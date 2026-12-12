using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class SeatExitTransitionTests
{
    static readonly SeatSessionState SeatedFiringState = new(
        Seated: true,
        HasSeatLookBehindCamera: true,
        PrimaryHeld: true,
        SecondaryHeld: true,
        PilotingHud: true,
        SelectionVisible: false,
        ShowingOnFootControls: false,
        BoardedVisible: false);

    [Fact]
    public void OnShipDestroyed_ResetsHeldButtonsAndRestoresOnFootControlsHint()
    {
        var next = SeatExitTransition.OnShipDestroyed(SeatedFiringState);

        Assert.False(next.Seated);
        Assert.False(next.HasSeatLookBehindCamera);
        Assert.False(next.PrimaryHeld);
        Assert.False(next.SecondaryHeld);
        Assert.False(next.PilotingHud);
        Assert.True(next.SelectionVisible);
        Assert.True(next.ShowingOnFootControls);
        Assert.False(next.BoardedVisible);
    }

    [Fact]
    public void StandUp_ResetsHeldButtonsRestoresControlsAndBoardsShip()
    {
        var next = SeatExitTransition.StandUp(SeatedFiringState);

        Assert.False(next.Seated);
        Assert.False(next.HasSeatLookBehindCamera);
        Assert.False(next.PrimaryHeld);
        Assert.False(next.SecondaryHeld);
        Assert.False(next.PilotingHud);
        Assert.True(next.SelectionVisible);
        Assert.True(next.ShowingOnFootControls);
        Assert.True(next.BoardedVisible);
    }

    [Fact]
    public void OnShipDestroyedAndStandUp_AgreeOnAllCleanupFieldsExceptBoarded()
    {
        var destroyed = SeatExitTransition.OnShipDestroyed(SeatedFiringState);
        var stoodUp = SeatExitTransition.StandUp(SeatedFiringState);

        Assert.Equal(stoodUp with { BoardedVisible = false }, destroyed);
    }
}
