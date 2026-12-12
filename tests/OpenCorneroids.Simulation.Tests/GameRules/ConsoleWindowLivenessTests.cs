using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ConsoleWindowLivenessTests
{
    sealed class FakeGrid
    {
        public bool Alive { get; set; } = true;
        public bool HasConsole { get; set; } = true;

        public bool CheckConsoleOrThrow() =>
            Alive ? HasConsole : throw new ObjectDisposedException(nameof(FakeGrid));
    }

    [Fact]
    public void IsConsoleAlive_WhenShipDestroyed_ReturnsFalseWithoutTouchingGrid()
    {
        var deadShip = new FakeGrid { Alive = false, HasConsole = true };

        Assert.False(ConsoleWindowLiveness.IsConsoleAlive(deadShip, g => g.Alive, g => g.CheckConsoleOrThrow()));
    }

    [Fact]
    public void IsConsoleAlive_WhenConsoleBlockBroken_ReturnsFalse()
    {
        var ship = new FakeGrid { Alive = true, HasConsole = false };

        Assert.False(ConsoleWindowLiveness.IsConsoleAlive(ship, g => g.Alive, g => g.CheckConsoleOrThrow()));
    }

    [Fact]
    public void IsConsoleAlive_WhenShipAndConsolePresent_ReturnsTrue()
    {
        var ship = new FakeGrid { Alive = true, HasConsole = true };

        Assert.True(ConsoleWindowLiveness.IsConsoleAlive(ship, g => g.Alive, g => g.CheckConsoleOrThrow()));
    }

    [Fact]
    public void DestroyedConsoleWhileWindowOpen_TriggersAutoCloseAndBlocksAssignKey()
    {
        bool consolePresent = true;
        Func<bool> stillThere = () => consolePresent;

        Assert.False(ConsoleWindowLiveness.ShouldAutoClose(consoleWindowOpen: true, stillThere));
        Assert.True(ConsoleWindowLiveness.CanMutateOrBind(consoleWindowOpen: true, stillThere));

        consolePresent = false;

        Assert.True(ConsoleWindowLiveness.ShouldAutoClose(consoleWindowOpen: true, stillThere));
        Assert.False(ConsoleWindowLiveness.CanMutateOrBind(consoleWindowOpen: true, stillThere));
    }

    [Fact]
    public void ClosedWindow_NeverAutoClosesOrAllowsMutation()
    {
        Assert.False(ConsoleWindowLiveness.ShouldAutoClose(consoleWindowOpen: false, () => false));
        Assert.False(ConsoleWindowLiveness.CanMutateOrBind(consoleWindowOpen: false, () => true));
    }
}
