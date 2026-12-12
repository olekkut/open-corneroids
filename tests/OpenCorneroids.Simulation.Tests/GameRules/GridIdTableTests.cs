using System.Runtime.CompilerServices;
using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class GridIdTableTests
{
    sealed class FakeShip
    {
        public bool Alive { get; set; } = true;
    }

    [Fact]
    public void Prune_RemovesDeadShipsAndKeepsSurvivingIdsStable()
    {
        var table = new GridIdTable<FakeShip>();
        var world = new FakeShip();
        var ship1 = new FakeShip();
        var ship2 = new FakeShip();

        int worldId = table.GetOrAdd(world);
        int ship1Id = table.GetOrAdd(ship1);
        int ship2Id = table.GetOrAdd(ship2);
        Assert.Equal(3, table.Count);

        ship1.Alive = false;
        int pruned = table.Prune(s => s.Alive);

        Assert.Equal(1, pruned);
        Assert.Equal(2, table.Count);
        Assert.Same(world, table.GetLive(worldId, s => s.Alive));
        Assert.Null(table.GetLive(ship1Id, s => s.Alive));
        Assert.Same(ship2, table.GetLive(ship2Id, s => s.Alive));
        Assert.Equal(ship2Id, table.GetOrAdd(ship2));
    }

    [Fact]
    public void Prune_ReleasesStrongReferencesSoDeadShipsCanBeCollected()
    {
        var table = new GridIdTable<FakeShip>();
        var weak = RegisterAndKillShip(table);

        int pruned = table.Prune(s => s.Alive);
        Assert.Equal(1, pruned);
        Assert.Equal(0, table.Count);

        for (int i = 0; i < 4 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(weak.IsAlive);
    }

    [Fact]
    public void GetLive_HandlesOutOfRangeAndDeadEntries()
    {
        var table = new GridIdTable<FakeShip>();
        var ship = new FakeShip();
        int id = table.GetOrAdd(ship);

        Assert.Null(table.GetLive(-1, s => s.Alive));
        Assert.Null(table.GetLive(99, s => s.Alive));
        Assert.Same(ship, table.GetLive(id, s => s.Alive));

        ship.Alive = false;
        Assert.Null(table.GetLive(id, s => s.Alive));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference RegisterAndKillShip(GridIdTable<FakeShip> table)
    {
        var ship = new FakeShip();
        table.GetOrAdd(ship);
        ship.Alive = false;
        return new WeakReference(ship);
    }
}
