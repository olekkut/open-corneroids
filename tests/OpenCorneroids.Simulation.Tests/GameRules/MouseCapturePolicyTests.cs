using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class MouseCapturePolicyTests
{
    [Fact]
    public void AllClear_CapturesMouse()
    {
        Assert.True(MouseCapturePolicy.ShouldCaptureMouse(
            windowsOpen: false,
            menusOpen: false,
            consoleOpen: false,
            beaconDialogOpen: false,
            isDead: false,
            inputLocked: false));
    }

    [Theory]
    [InlineData(true, false, false, false, false, false)]   // GameWindows open
    [InlineData(false, true, false, false, false, false)]   // Layer-6 menu open (Welcome / GameMenu / Options)
    [InlineData(false, false, true, false, false, false)]   // Debug console open
    [InlineData(false, false, false, true, false, false)]   // Beacon name dialog open
    [InlineData(false, false, false, false, true, false)]   // Player dead (Respawn button visible)
    [InlineData(false, false, false, false, false, true)]   // Scripted/timed run input lock
    [InlineData(true, false, true, false, false, false)]    // Chest + Debug console
    [InlineData(false, true, false, false, true, false)]    // Dead + Game menu
    public void AnyBlockerActive_DoesNotCaptureMouse(
        bool windowsOpen,
        bool menusOpen,
        bool consoleOpen,
        bool beaconDialogOpen,
        bool isDead,
        bool inputLocked)
    {
        Assert.False(MouseCapturePolicy.ShouldCaptureMouse(
            windowsOpen, menusOpen, consoleOpen, beaconDialogOpen, isDead, inputLocked));
    }

    [Theory]
    [InlineData(true, false, false)]    // Dead: F1 refused so death dialog cannot be trapped behind Help -> Start!
    [InlineData(true, true, false)]     // Dead + window open: refused
    [InlineData(false, true, false)]    // Alive + window open: refused
    [InlineData(false, false, true)]    // Alive + no window open: allowed
    public void CanOpenHelp_BlocksWhenDeadOrWindowOpen(bool isDead, bool windowOpen, bool expected)
    {
        Assert.Equal(expected, MouseCapturePolicy.CanOpenHelp(isDead, windowOpen));
    }

    [Fact]
    public void ChatOpen_BlocksMouseCapture()
    {
        Assert.False(MouseCapturePolicy.ShouldCaptureMouse(
            windowsOpen: false,
            menusOpen: false,
            consoleOpen: false,
            beaconDialogOpen: false,
            isDead: false,
            inputLocked: false,
            chatOpen: true));

        Assert.True(MouseCapturePolicy.ShouldCaptureMouse(
            windowsOpen: false,
            menusOpen: false,
            consoleOpen: false,
            beaconDialogOpen: false,
            isDead: false,
            inputLocked: false,
            chatOpen: false));
    }
}
