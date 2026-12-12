using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class DisplayApplyRulesTests
{
    [Fact]
    public void ForStartup_OnlyVsyncChanged_AppliesVsyncWithoutChangingWindowMode()
    {
        var cvars = new CvarStore();
        cvars.Set(Cvars.VSync, false);

        var plan = DisplayApplyRules.ForStartup(cvars);

        Assert.True(plan.ApplyVSync);
        Assert.False(plan.ApplyWindowMode);
    }

    [Fact]
    public void ForStartup_AllDefaults_AppliesNeither()
    {
        var cvars = new CvarStore();

        var plan = DisplayApplyRules.ForStartup(cvars);

        Assert.False(plan.ApplyVSync);
        Assert.False(plan.ApplyWindowMode);
    }

    [Fact]
    public void ForStartup_ResolutionOrFullscreenChanged_AppliesWindowMode()
    {
        var withWindowed = new CvarStore();
        withWindowed.Set(Cvars.Fullscreen, false);
        Assert.Equal(new DisplayApplyPlan(false, true), DisplayApplyRules.ForStartup(withWindowed));

        var withResolution = new CvarStore();
        withResolution.Set(Cvars.ResolutionWidth, 1280);
        withResolution.Set(Cvars.ResolutionHeight, 720);
        Assert.Equal(new DisplayApplyPlan(false, true), DisplayApplyRules.ForStartup(withResolution));
    }

    [Fact]
    public void ForChangedCvar_VsyncOnlyDoesNotRequestWindowModeApply()
    {
        Assert.Equal(new DisplayApplyPlan(true, false), DisplayApplyRules.ForChangedCvar(Cvars.VSync));
        Assert.Equal(new DisplayApplyPlan(false, true), DisplayApplyRules.ForChangedCvar(Cvars.Fullscreen));
        Assert.Equal(new DisplayApplyPlan(false, true), DisplayApplyRules.ForChangedCvar(Cvars.ResolutionWidth));
        Assert.Equal(new DisplayApplyPlan(false, true), DisplayApplyRules.ForChangedCvar(Cvars.ResolutionHeight));
        Assert.Equal(new DisplayApplyPlan(false, false), DisplayApplyRules.ForChangedCvar(Cvars.Fov));
    }

    [Fact]
    public void SettingsApplyBatcher_GraphicsDialogChanges_WritesConfigAndAppliesDisplayOnce()
    {
        var cvars = new CvarStore();
        var batcher = new SettingsApplyBatcher();
        int writes = 0, vsyncApplies = 0, windowApplies = 0;

        cvars.Changed += (cvar, _) =>
            batcher.OnCvarChanged(cvar, () => writes++, () => vsyncApplies++, () => windowApplies++);

        batcher.RunBatched(() =>
        {
            cvars.Set(Cvars.ResolutionWidth, 1280);
            cvars.Set(Cvars.ResolutionHeight, 720);
            cvars.Set(Cvars.Fullscreen, false);
            cvars.Set(Cvars.VSync, false);
            cvars.Set(Cvars.Lighting, false);
            cvars.Set(Cvars.Fov, 75);
        }, () => writes++, () => vsyncApplies++, () => windowApplies++);

        Assert.Equal(1, writes);
        Assert.Equal(1, vsyncApplies);
        Assert.Equal(1, windowApplies);
    }

    [Fact]
    public void SettingsApplyBatcher_BatchedVsyncToggleOnly_NeverAppliesWindowMode()
    {
        var cvars = new CvarStore();
        var batcher = new SettingsApplyBatcher();
        int writes = 0, vsyncApplies = 0, windowApplies = 0;

        cvars.Changed += (cvar, _) =>
            batcher.OnCvarChanged(cvar, () => writes++, () => vsyncApplies++, () => windowApplies++);

        // Leave Fullscreen and Resolution at their current values (defaults) and toggle only VSync.
        batcher.RunBatched(() =>
        {
            cvars.Set(Cvars.ResolutionWidth, cvars.Int(Cvars.ResolutionWidth));
            cvars.Set(Cvars.ResolutionHeight, cvars.Int(Cvars.ResolutionHeight));
            cvars.Set(Cvars.Fullscreen, cvars.Bool(Cvars.Fullscreen));
            cvars.Set(Cvars.VSync, false);
        }, () => writes++, () => vsyncApplies++, () => windowApplies++);

        Assert.Equal(1, writes);
        Assert.Equal(1, vsyncApplies);
        Assert.Equal(0, windowApplies);
    }
}
