using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Shapes;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class DoorTickRulesTests
{
    [Fact]
    public void StepWorldDoors_WhenPlayerDead_ContinuesAdvancingDoorsWithoutBodyBlocker()
    {
        var door = new DoorComponent(Vector3.UnitY, Distance: 2f, Speed: 4f, TimeMs: 2000);
        var state = new DoorState(Open: 0.2f, Opening: true, HeldOpenMs: 0f);
        bool? checkedBody = null;

        bool stepped = DoorTickRules.StepWorldDoors(0.25f, playerDead: true, playerSeated: false, (dt, checkBody) =>
        {
            checkedBody = checkBody;
            state = DoorMotion.Advance(state, door, dt);
        });

        Assert.True(stepped);
        Assert.False(checkedBody);
        Assert.True(state.Open > 0.2f);
    }

    [Fact]
    public void StepWorldDoors_WhenPlayerSeated_AdvancesDoorsWithoutBodyBlocker()
    {
        bool? checkedBody = null;
        bool stepped = DoorTickRules.StepWorldDoors(0.1f, playerDead: false, playerSeated: true, (_, checkBody) =>
        {
            checkedBody = checkBody;
        });

        Assert.True(stepped);
        Assert.False(checkedBody);
    }

    [Fact]
    public void StepWorldDoors_WhenPlayerAliveAndOnFoot_EnablesBodyBlocker()
    {
        bool? checkedBody = null;
        bool stepped = DoorTickRules.StepWorldDoors(0.1f, playerDead: false, playerSeated: false, (_, checkBody) =>
        {
            checkedBody = checkBody;
        });

        Assert.True(stepped);
        Assert.True(checkedBody);
    }

    [Fact]
    public void IsBlockedByPlayer_OnlyConsultsOverlapWhenAliveAndUnseated()
    {
        int calls = 0;
        bool Overlap() { calls++; return true; }

        Assert.False(DoorTickRules.IsBlockedByPlayer(playerDead: true, playerSeated: false, Overlap));
        Assert.False(DoorTickRules.IsBlockedByPlayer(playerDead: false, playerSeated: true, Overlap));
        Assert.Equal(0, calls);

        Assert.True(DoorTickRules.IsBlockedByPlayer(playerDead: false, playerSeated: false, Overlap));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void StepWorldDoors_NonPositiveOrNonFiniteDelta_DoesNotStep(float delta)
    {
        bool called = false;
        Assert.False(DoorTickRules.StepWorldDoors(delta, playerDead: false, playerSeated: false, (_, _) => called = true));
        Assert.False(called);
    }
}
