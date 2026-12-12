using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Which display operations must run for startup preferences or a cvar update.</summary>
public readonly record struct DisplayApplyPlan(bool ApplyVSync, bool ApplyWindowMode);

/// <summary>
/// Separates V-Sync updates from window mode/size updates so toggling <c>cl_vsync</c> alone never un-maximizes or
/// resizes the game window.
/// </summary>
public static class DisplayApplyRules
{
    public static bool IsVSyncCvar(Cvar cvar) => cvar == Cvars.VSync;

    public static bool IsWindowCvar(Cvar cvar) =>
        cvar == Cvars.Fullscreen || cvar == Cvars.ResolutionWidth || cvar == Cvars.ResolutionHeight;

    /// <summary>Startup display work for loaded preferences: V-Sync and window mode/size are decided independently.</summary>
    public static DisplayApplyPlan ForStartup(CvarStore cvars)
    {
        ArgumentNullException.ThrowIfNull(cvars);
        bool applyVSync = !cvars.IsDefault(Cvars.VSync);
        bool applyWindow = !cvars.IsDefault(Cvars.Fullscreen)
                           || !cvars.IsDefault(Cvars.ResolutionWidth)
                           || !cvars.IsDefault(Cvars.ResolutionHeight);
        return new DisplayApplyPlan(applyVSync, applyWindow);
    }

    /// <summary>Live display work for a single changed cvar.</summary>
    public static DisplayApplyPlan ForChangedCvar(Cvar changedCvar)
    {
        ArgumentNullException.ThrowIfNull(changedCvar);
        return new DisplayApplyPlan(IsVSyncCvar(changedCvar), IsWindowCvar(changedCvar));
    }
}

/// <summary>
/// Coalesces user-config saves and display updates across a batch of cvar assignments (such as applying the Graphics
/// dialog) so <c>config.cfg</c> is written and window mode/size is applied at most once.
/// </summary>
public sealed class SettingsApplyBatcher
{
    int _depth;
    bool _userConfigDirty;
    bool _vsyncDirty;
    bool _windowModeDirty;

    public void OnCvarChanged(Cvar cvar, Action writeConfig, Action applyVSync, Action applyWindowMode, bool allowConfigWrite = true)
    {
        bool write = allowConfigWrite && cvar.Flags.HasFlag(CvarFlags.User);
        var plan = DisplayApplyRules.ForChangedCvar(cvar);
        if (_depth > 0)
        {
            _userConfigDirty |= write;
            _vsyncDirty |= plan.ApplyVSync;
            _windowModeDirty |= plan.ApplyWindowMode;
            return;
        }
        Flush(write, plan.ApplyVSync, plan.ApplyWindowMode, writeConfig, applyVSync, applyWindowMode);
    }

    public void RunBatched(Action body, Action writeConfig, Action applyVSync, Action applyWindowMode)
    {
        ArgumentNullException.ThrowIfNull(body);
        _depth++;
        try
        {
            body();
        }
        finally
        {
            _depth--;
            if (_depth == 0)
            {
                var (write, vsync, window) = (_userConfigDirty, _vsyncDirty, _windowModeDirty);
                _userConfigDirty = _vsyncDirty = _windowModeDirty = false;
                Flush(write, vsync, window, writeConfig, applyVSync, applyWindowMode);
            }
        }
    }

    static void Flush(bool write, bool vsync, bool window, Action writeConfig, Action applyVSync, Action applyWindowMode)
    {
        if (write) writeConfig();
        if (vsync) applyVSync();
        if (window) applyWindowMode();
    }
}
