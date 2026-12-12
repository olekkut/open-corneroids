using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class TargetLivenessTests
{
    sealed class FakeGrid
    {
        public bool Alive { get; set; } = true;
        public ushort Block { get; set; } = 5;
        public bool Solid { get; set; } = true;

        public ushort ReadBlockOrThrow() =>
            Alive ? Block : throw new ObjectDisposedException(nameof(FakeGrid));

        public bool IsSolidOrThrow() =>
            Alive ? Solid : throw new ObjectDisposedException(nameof(FakeGrid));
    }

    [Fact]
    public void TryResolveBlock_WhenNoTarget_ReturnsFalseWithoutTouchingGrid()
    {
        var dead = new FakeGrid { Alive = false };

        bool ok = TargetLiveness.TryResolveBlock(false, dead, g => g.Alive, g => g.ReadBlockOrThrow(), out var block);

        Assert.False(ok);
        Assert.Equal(TargetLiveness.Air, block);
    }

    [Fact]
    public void TryResolveBlock_WhenGridRemovedOrDisposed_ReturnsFalseWithoutCallingReadBlock()
    {
        var dead = new FakeGrid { Alive = false, Block = 7 };

        bool ok = TargetLiveness.TryResolveBlock(true, dead, g => g.Alive, g => g.ReadBlockOrThrow(), out var block);

        Assert.False(ok);
        Assert.Equal(TargetLiveness.Air, block);
    }

    [Fact]
    public void TryResolveBlock_WhenBlockBrokenToAir_ReturnsFalse()
    {
        var grid = new FakeGrid { Alive = true, Block = TargetLiveness.Air };

        bool ok = TargetLiveness.TryResolveBlock(true, grid, g => g.Alive, g => g.ReadBlockOrThrow(), out var block);

        Assert.False(ok);
        Assert.Equal(TargetLiveness.Air, block);
    }

    [Fact]
    public void TryResolveBlock_WhenGridAliveAndBlockPresent_ReturnsTrueWithBlock()
    {
        var grid = new FakeGrid { Alive = true, Block = 12 };

        bool ok = TargetLiveness.TryResolveBlock(true, grid, g => g.Alive, g => g.ReadBlockOrThrow(), out var block);

        Assert.True(ok);
        Assert.Equal((ushort)12, block);
    }

    [Fact]
    public void IsAimLive_WhenGridDisposed_ReturnsFalseWithoutCallingIsHitSolid()
    {
        var dead = new FakeGrid { Alive = false, Solid = true };

        Assert.False(TargetLiveness.IsAimLive(true, dead, g => g.Alive, g => g.IsSolidOrThrow()));
    }

    [Fact]
    public void IsAimLive_WhenHitCellBrokenToAir_ReturnsFalse()
    {
        var grid = new FakeGrid { Alive = true, Solid = false };

        Assert.False(TargetLiveness.IsAimLive(true, grid, g => g.Alive, g => g.IsSolidOrThrow()));
    }

    [Fact]
    public void IsAimLive_WhenGridAliveAndHitSolid_ReturnsTrue()
    {
        var grid = new FakeGrid { Alive = true, Solid = true };

        Assert.True(TargetLiveness.IsAimLive(true, grid, g => g.Alive, g => g.IsSolidOrThrow()));
    }

    [Fact]
    public void IsSeatLive_ChecksNullAndShipLiveness()
    {
        var live = new FakeGrid { Alive = true };
        var dead = new FakeGrid { Alive = false };

        Assert.False(TargetLiveness.IsSeatLive<FakeGrid>(null, g => g.Alive));
        Assert.False(TargetLiveness.IsSeatLive(dead, g => g.Alive));
        Assert.True(TargetLiveness.IsSeatLive(live, g => g.Alive));
    }
}
