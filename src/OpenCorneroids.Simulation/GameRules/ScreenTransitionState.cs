namespace OpenCorneroids.Simulation.GameRules;

/// <summary>High-level screen lifecycle phase owned by <c>Main</c>.</summary>
public enum ScreenPhase
{
    Idle,
    Loading,
    InWorld,
    Leaving,
    ConfirmingClose,
    Closing,
}

/// <summary>Action to perform when a window close request arrives in the current <see cref="ScreenPhase"/>.</summary>
public enum CloseRequestAction
{
    Ignore,
    QuitImmediately,
    SaveWorldThenQuit,
}

/// <summary>
/// Single-flight screen transition state machine for <c>Main</c>: serializes async world loads, prevents concurrent
/// leave/close saves and stacked close-error dialogs, and invalidates stale async continuations after exit.
/// </summary>
public sealed class ScreenTransitionState
{
    int _loadGeneration;

    public ScreenPhase Phase { get; private set; } = ScreenPhase.Idle;

    public int LoadGeneration => _loadGeneration;

    /// <summary>Starts a single-flight async load when <see cref="ScreenPhase.Idle"/>; refuses concurrent loads.</summary>
    public bool TryBeginLoad(out int generation)
    {
        if (Phase != ScreenPhase.Idle)
        {
            generation = 0;
            return false;
        }

        Phase = ScreenPhase.Loading;
        generation = ++_loadGeneration;
        return true;
    }

    /// <summary>True only while <paramref name="generation"/> is still the active in-flight load.</summary>
    public bool IsLoadActive(int generation) =>
        Phase == ScreenPhase.Loading && generation == _loadGeneration;

    /// <summary>Commits an active async load into <see cref="ScreenPhase.InWorld"/>.</summary>
    public bool CompleteLoadToWorld(int generation)
    {
        if (!IsLoadActive(generation)) return false;
        Phase = ScreenPhase.InWorld;
        return true;
    }

    /// <summary>Ends an active async load back to <see cref="ScreenPhase.Idle"/> (on error or user confirmation prompt).</summary>
    public bool EndLoadToMenu(int generation)
    {
        if (!IsLoadActive(generation)) return false;
        Phase = ScreenPhase.Idle;
        return true;
    }

    /// <summary>Records a synchronous transition straight into a running world.</summary>
    public void EnterWorldDirectly()
    {
        if (Phase == ScreenPhase.Closing) return;
        _loadGeneration++;
        Phase = ScreenPhase.InWorld;
    }

    /// <summary>Records a direct transition back to the menu, invalidating any earlier load generation.</summary>
    public void EnterMenuDirectly()
    {
        if (Phase == ScreenPhase.Closing) return;
        _loadGeneration++;
        Phase = ScreenPhase.Idle;
    }

    /// <summary>Starts saving and leaving the current world; allowed only from <see cref="ScreenPhase.InWorld"/>.</summary>
    public bool TryBeginLeave()
    {
        if (Phase != ScreenPhase.InWorld) return false;
        Phase = ScreenPhase.Leaving;
        return true;
    }

    /// <summary>Completes a leave transition back to the menu.</summary>
    public bool CompleteLeaveToMenu()
    {
        if (Phase != ScreenPhase.Leaving) return false;
        Phase = ScreenPhase.Idle;
        return true;
    }

    /// <summary>Aborts a failed leave transition and returns to <see cref="ScreenPhase.InWorld"/>.</summary>
    public bool FailLeaveBackToWorld()
    {
        if (Phase != ScreenPhase.Leaving) return false;
        Phase = ScreenPhase.InWorld;
        return true;
    }

    /// <summary>
    /// Decides how to handle a window close request:
    /// <list type="bullet">
    /// <item><see cref="ScreenPhase.Idle"/> or <see cref="ScreenPhase.Loading"/>: cancels any in-flight load and quits immediately.</item>
    /// <item><see cref="ScreenPhase.InWorld"/>: enters <see cref="ScreenPhase.ConfirmingClose"/> to save once (and ask on failure).</item>
    /// <item><see cref="ScreenPhase.Leaving"/>, <see cref="ScreenPhase.ConfirmingClose"/>, or <see cref="ScreenPhase.Closing"/>: ignored.</item>
    /// </list>
    /// </summary>
    public CloseRequestAction RequestClose()
    {
        switch (Phase)
        {
            case ScreenPhase.Idle:
            case ScreenPhase.Loading:
                _loadGeneration++;
                Phase = ScreenPhase.Closing;
                return CloseRequestAction.QuitImmediately;

            case ScreenPhase.InWorld:
                Phase = ScreenPhase.ConfirmingClose;
                return CloseRequestAction.SaveWorldThenQuit;

            case ScreenPhase.Leaving:
            case ScreenPhase.ConfirmingClose:
            case ScreenPhase.Closing:
            default:
                return CloseRequestAction.Ignore;
        }
    }

    /// <summary>Confirms quitting from <see cref="ScreenPhase.ConfirmingClose"/>.</summary>
    public bool ConfirmClose()
    {
        if (Phase != ScreenPhase.ConfirmingClose) return false;
        _loadGeneration++;
        Phase = ScreenPhase.Closing;
        return true;
    }

    /// <summary>Cancels a save-failure close prompt and resumes <see cref="ScreenPhase.InWorld"/>.</summary>
    public bool CancelCloseConfirm()
    {
        if (Phase != ScreenPhase.ConfirmingClose) return false;
        Phase = ScreenPhase.InWorld;
        return true;
    }

    /// <summary>Marks shutdown (such as <c>_ExitTree</c>), invalidating any pending async continuations.</summary>
    public void MarkExited()
    {
        _loadGeneration++;
        Phase = ScreenPhase.Closing;
    }
}
