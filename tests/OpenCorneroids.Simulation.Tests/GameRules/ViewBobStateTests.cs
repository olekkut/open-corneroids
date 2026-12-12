using System.Numerics;
using OpenCorneroids.Simulation.GameRules;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ViewBobStateTests
{
    [Fact]
    public void Apply_ThenTryConsumeUndo_ReturnsAppliedOffsetOnce()
    {
        var bob = new ViewBobState();

        var applied = bob.Apply(speed: 8f, enabled: true, inputLocked: false, randX: 1.0, randY: 0.0);

        Assert.Equal(new Vector2(ViewBobState.MaxRadians, -ViewBobState.MaxRadians), applied);
        Assert.True(bob.HasOffset);
        Assert.True(bob.TryConsumeUndo(out var undo));
        Assert.Equal(applied, undo);
        Assert.False(bob.HasOffset);
        Assert.False(bob.TryConsumeUndo(out _));
    }

    [Fact]
    public void ResetOnExternalTransform_MakesNextUndoANoOp()
    {
        var bob = new ViewBobState();
        var applied = bob.Apply(speed: 8f, enabled: true, inputLocked: false, randX: 0.75, randY: 0.25);
        Assert.NotEqual(Vector2.Zero, applied);

        bob.ResetOnExternalTransform();

        Assert.False(bob.HasOffset);
        Assert.False(bob.TryConsumeUndo(out var undo));
        Assert.Equal(Vector2.Zero, undo);
    }

    [Fact]
    public void Apply_DisabledOrLockedOrSlowSpeed_ProducesZeroOffset()
    {
        var bob = new ViewBobState();

        Assert.Equal(Vector2.Zero, bob.Apply(speed: 8f, enabled: false, inputLocked: false, randX: 1.0, randY: 1.0));
        Assert.Equal(Vector2.Zero, bob.Apply(speed: 8f, enabled: true, inputLocked: true, randX: 1.0, randY: 1.0));
        Assert.Equal(Vector2.Zero, bob.Apply(speed: 4f, enabled: true, inputLocked: false, randX: 1.0, randY: 1.0));
        Assert.Equal(Vector2.Zero, bob.Apply(speed: float.NaN, enabled: true, inputLocked: false, randX: 1.0, randY: 1.0));
        Assert.False(bob.HasOffset);
    }
}
