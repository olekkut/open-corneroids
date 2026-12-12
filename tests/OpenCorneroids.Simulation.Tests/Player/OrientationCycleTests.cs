using OpenCorneroids.Simulation.Player;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class OrientationCycleTests
{
    [Fact]
    public void Next_VisitsAll24DistinctOrientationsAndLoopsBackToDefault()
    {
        var seen = new HashSet<Orientation>();
        var current = Orientation.Default;

        for (int step = 0; step < Orientation.Count; step++)
        {
            Assert.True(seen.Add(current), $"Duplicate orientation at step {step}: {current}");
            var next = OrientationCycle.Next(current);
            Assert.NotEqual(current, next);
            current = next;
        }

        Assert.Equal(Orientation.Count, seen.Count);
        Assert.Equal(Orientation.Default, current);
    }

    [Fact]
    public void Next_AdvancesSpinOnlyWhenUpWrapsToDefault()
    {
        var o = Orientation.Default;
        for (int i = 0; i < 5; i++)
        {
            o = OrientationCycle.Next(o);
            Assert.Equal(0, o.Spin);
        }

        var wrapped = OrientationCycle.Next(o);
        Assert.Equal(Orientation.Default.Up, wrapped.Up);
        Assert.Equal(1, wrapped.Spin);
    }
}
