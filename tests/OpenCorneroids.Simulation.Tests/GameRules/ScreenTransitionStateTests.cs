using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ScreenTransitionStateTests
{
    [Fact]
    public void ConcurrentLoad_IsRejectedUntilCurrentLoadEnds()
    {
        var state = new ScreenTransitionState();

        Assert.True(state.TryBeginLoad(out int firstGen));
        Assert.Equal(ScreenPhase.Loading, state.Phase);
        Assert.True(state.IsLoadActive(firstGen));

        // Second rapid load click is rejected while first load is in flight.
        Assert.False(state.TryBeginLoad(out int secondGen));
        Assert.Equal(0, secondGen);
        Assert.True(state.IsLoadActive(firstGen));

        // Ending first load back to menu (e.g. error or confirmation prompt) permits a new load.
        Assert.True(state.EndLoadToMenu(firstGen));
        Assert.Equal(ScreenPhase.Idle, state.Phase);
        Assert.False(state.IsLoadActive(firstGen));

        Assert.True(state.TryBeginLoad(out int thirdGen));
        Assert.NotEqual(firstGen, thirdGen);
        Assert.True(state.CompleteLoadToWorld(thirdGen));
        Assert.Equal(ScreenPhase.InWorld, state.Phase);
    }

    [Fact]
    public void CloseWhileLoading_InvalidatesInFlightLoadAndQuitsImmediately()
    {
        var state = new ScreenTransitionState();
        Assert.True(state.TryBeginLoad(out int gen));

        Assert.Equal(CloseRequestAction.QuitImmediately, state.RequestClose());
        Assert.Equal(ScreenPhase.Closing, state.Phase);
        Assert.False(state.IsLoadActive(gen));
        Assert.False(state.CompleteLoadToWorld(gen));
        Assert.False(state.EndLoadToMenu(gen));
        Assert.False(state.TryBeginLoad(out _));
    }

    [Fact]
    public void CloseWhileLeaving_IsIgnoredToPreventDoubleSave()
    {
        var state = new ScreenTransitionState();
        state.EnterWorldDirectly();

        Assert.True(state.TryBeginLeave());
        Assert.Equal(ScreenPhase.Leaving, state.Phase);
        // Duplicate leave request is ignored.
        Assert.False(state.TryBeginLeave());
        // Window close while saving/leaving is ignored.
        Assert.Equal(CloseRequestAction.Ignore, state.RequestClose());
        Assert.Equal(ScreenPhase.Leaving, state.Phase);

        // If leave save succeeds, returning to Idle allows subsequent close.
        Assert.True(state.CompleteLeaveToMenu());
        Assert.Equal(ScreenPhase.Idle, state.Phase);
        Assert.Equal(CloseRequestAction.QuitImmediately, state.RequestClose());
    }

    [Fact]
    public void LeaveSaveFailure_KeepsWorldAliveAndAllowsKeepPlayingOrLeaveAnyway()
    {
        var state = new ScreenTransitionState();
        state.EnterWorldDirectly();

        Assert.True(state.TryBeginLeave());
        // While save-error dialog is open in Leaving, window close is still ignored.
        Assert.Equal(CloseRequestAction.Ignore, state.RequestClose());

        // User chooses "Keep playing".
        Assert.True(state.FailLeaveBackToWorld());
        Assert.Equal(ScreenPhase.InWorld, state.Phase);

        // User tries leaving again and chooses "Leave without saving".
        Assert.True(state.TryBeginLeave());
        Assert.True(state.CompleteLeaveToMenu());
        Assert.Equal(ScreenPhase.Idle, state.Phase);
    }

    [Fact]
    public void RepeatedCloseOnSaveFailure_DoesNotStackDialogsAndResumesOnCancel()
    {
        var state = new ScreenTransitionState();
        state.EnterWorldDirectly();

        Assert.Equal(CloseRequestAction.SaveWorldThenQuit, state.RequestClose());
        Assert.Equal(ScreenPhase.ConfirmingClose, state.Phase);

        // Second close click while error dialog is open is ignored (no double save or stacked dialog).
        Assert.Equal(CloseRequestAction.Ignore, state.RequestClose());
        Assert.False(state.TryBeginLeave());

        // User clicks "Keep playing" -> back to InWorld.
        Assert.True(state.CancelCloseConfirm());
        Assert.Equal(ScreenPhase.InWorld, state.Phase);

        // Next close request saves again; user clicks "Quit without saving".
        Assert.Equal(CloseRequestAction.SaveWorldThenQuit, state.RequestClose());
        Assert.True(state.ConfirmClose());
        Assert.Equal(ScreenPhase.Closing, state.Phase);
        Assert.Equal(CloseRequestAction.Ignore, state.RequestClose());
    }

    [Fact]
    public void MarkExited_InvalidatesActiveLoadAndBlocksFutureTransitions()
    {
        var state = new ScreenTransitionState();
        Assert.True(state.TryBeginLoad(out int gen));

        state.MarkExited();

        Assert.Equal(ScreenPhase.Closing, state.Phase);
        Assert.False(state.IsLoadActive(gen));
        Assert.False(state.CompleteLoadToWorld(gen));
        Assert.False(state.TryBeginLoad(out _));
        Assert.Equal(CloseRequestAction.Ignore, state.RequestClose());
    }
}
