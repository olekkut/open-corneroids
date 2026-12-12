using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class TreeSubscriptionGateTests
{
    [Fact]
    public void OffTreeLifecycle_NeverSubscribesToCvarStore()
    {
        var cvars = new CvarStore();
        var gate = new TreeSubscriptionGate();
        int notifications = 0;
        void Handler(Cvar _, double __) => notifications++;

        // Off-tree setup completes and node is freed without ever entering the tree.
        Assert.False(gate.IsSubscribed);
        Assert.False(gate.OnExitTree(() => cvars.Changed -= Handler));

        cvars.Set(Cvars.Fov, 85);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void EnterAndExitTree_SubscribesSymmetricallyAndReleasesHandlerOnExit()
    {
        var cvars = new CvarStore();
        var gate = new TreeSubscriptionGate();
        int notifications = 0;
        void Handler(Cvar _, double __) => notifications++;

        Assert.True(gate.OnEnterTree(() => cvars.Changed += Handler));
        Assert.True(gate.IsSubscribed);
        // Duplicate enter does not double-subscribe.
        Assert.False(gate.OnEnterTree(() => cvars.Changed += Handler));

        cvars.Set(Cvars.Fov, 82);
        Assert.Equal(1, notifications);

        Assert.True(gate.OnExitTree(() => cvars.Changed -= Handler));
        Assert.False(gate.IsSubscribed);
        // Duplicate exit is a safe no-op.
        Assert.False(gate.OnExitTree(() => cvars.Changed -= Handler));

        cvars.Set(Cvars.Fov, 75);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void ReenteringTree_ResubscribesCleanly()
    {
        var gate = new TreeSubscriptionGate();
        int subscribes = 0, unsubscribes = 0;

        Assert.True(gate.OnEnterTree(() => subscribes++));
        Assert.True(gate.OnExitTree(() => unsubscribes++));
        Assert.True(gate.OnEnterTree(() => subscribes++));
        Assert.True(gate.OnExitTree(() => unsubscribes++));

        Assert.Equal(2, subscribes);
        Assert.Equal(2, unsubscribes);
        Assert.False(gate.IsSubscribed);
    }
}
