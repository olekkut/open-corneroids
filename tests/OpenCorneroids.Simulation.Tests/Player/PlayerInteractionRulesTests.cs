using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class PlayerInteractionRulesTests
{
    [Fact]
    public void CanUseTarget_RequiresTargetAndEitherPinnedAimOrWithinReach()
    {
        Assert.False(PlayerInteractionRules.CanUseTarget(hasTarget: false, hasPinnedAim: true, aimDistance: 0.5f, useReach: 1.7f));
        Assert.True(PlayerInteractionRules.CanUseTarget(hasTarget: true, hasPinnedAim: false, aimDistance: 1.7f, useReach: 1.7f));
        Assert.False(PlayerInteractionRules.CanUseTarget(hasTarget: true, hasPinnedAim: false, aimDistance: 1.8f, useReach: 1.7f));
        Assert.True(PlayerInteractionRules.CanUseTarget(hasTarget: true, hasPinnedAim: true, aimDistance: 50f, useReach: 1.7f));
    }

    [Fact]
    public void CanBindTarget_EnforcesCameraAndGunsOnlyRules()
    {
        Assert.True(PlayerInteractionRules.CanBindTarget(isCameraTool: true, gunsOnlyConsole: false, targetIsCamera: true, targetIsThruster: false, targetIsGun: false));
        Assert.False(PlayerInteractionRules.CanBindTarget(isCameraTool: true, gunsOnlyConsole: false, targetIsCamera: false, targetIsThruster: true, targetIsGun: true));

        Assert.True(PlayerInteractionRules.CanBindTarget(isCameraTool: false, gunsOnlyConsole: false, targetIsCamera: false, targetIsThruster: true, targetIsGun: false));
        Assert.True(PlayerInteractionRules.CanBindTarget(isCameraTool: false, gunsOnlyConsole: false, targetIsCamera: false, targetIsThruster: false, targetIsGun: true));
        Assert.False(PlayerInteractionRules.CanBindTarget(isCameraTool: false, gunsOnlyConsole: false, targetIsCamera: true, targetIsThruster: false, targetIsGun: false));

        Assert.False(PlayerInteractionRules.CanBindTarget(isCameraTool: false, gunsOnlyConsole: true, targetIsCamera: false, targetIsThruster: true, targetIsGun: false));
        Assert.True(PlayerInteractionRules.CanBindTarget(isCameraTool: false, gunsOnlyConsole: true, targetIsCamera: false, targetIsThruster: false, targetIsGun: true));
    }

    [Fact]
    public void BuildCenterPrompt_SelectsExpectedTextAcrossStates()
    {
        Assert.Equal("", PlayerInteractionRules.BuildCenterPrompt(
            windowOpen: true, seated: false, hasCameraBindTool: true, hasTriggerBindTool: false,
            hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
            isConsole: true, canEditPowered: true, canUseBlock: true));

        Assert.Equal("", PlayerInteractionRules.BuildCenterPrompt(
            windowOpen: false, seated: true, hasCameraBindTool: false, hasTriggerBindTool: true,
            hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
            isConsole: true, canEditPowered: true, canUseBlock: true));

        Assert.Equal("Choose a camera block you wish to bind to the console!",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: true, hasTriggerBindTool: false,
                hasBeaconTool: false, beaconPrompt: "", showHints: false, canUseTarget: false,
                isConsole: false, canEditPowered: false, canUseBlock: false));

        Assert.Equal("Choose blocks you wish to control!\n\nPress F again to assign keys!",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: true,
                hasBeaconTool: false, beaconPrompt: "", showHints: false, canUseTarget: false,
                isConsole: false, canEditPowered: false, canUseBlock: false));

        Assert.Equal("Click to remove the beacon!",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
                hasBeaconTool: true, beaconPrompt: "Click to remove the beacon!", showHints: true, canUseTarget: false,
                isConsole: false, canEditPowered: false, canUseBlock: false));

        Assert.Equal("F to edit\nE to use",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
                hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
                isConsole: true, canEditPowered: false, canUseBlock: false));

        Assert.Equal("F to edit",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
                hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
                isConsole: false, canEditPowered: true, canUseBlock: false));

        Assert.Equal("E to use",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
                hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
                isConsole: false, canEditPowered: false, canUseBlock: true));

        Assert.Equal("",
            PlayerInteractionRules.BuildCenterPrompt(
                windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
                hasBeaconTool: false, beaconPrompt: "", showHints: false, canUseTarget: true,
                isConsole: true, canEditPowered: true, canUseBlock: true));
    }
}
