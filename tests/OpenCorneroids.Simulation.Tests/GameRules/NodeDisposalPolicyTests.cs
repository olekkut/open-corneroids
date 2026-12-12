using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class NodeDisposalPolicyTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void InvalidInstance_ReturnsNone(bool isInstanceValid, bool isInsideTree)
    {
        Assert.Equal(NodeFreeAction.None, NodeDisposalPolicy.Decide(isInstanceValid, isInsideTree));
    }

    [Fact]
    public void ValidAndInsideTree_ReturnsQueueFree()
    {
        Assert.Equal(NodeFreeAction.QueueFree, NodeDisposalPolicy.Decide(isInstanceValid: true, isInsideTree: true));
    }

    [Fact]
    public void ValidAndOffTree_ReturnsDetachAndFreeImmediately()
    {
        Assert.Equal(NodeFreeAction.DetachAndFreeImmediately, NodeDisposalPolicy.Decide(isInstanceValid: true, isInsideTree: false));
    }
}
