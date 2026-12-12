using System.Numerics;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ClusterMassTests
{
    static float? StrictPaletteMass(ushort block) => block switch
    {
        0 => throw new NullReferenceException("Palette.Item(0) is null"),
        1 => 2f,
        2 => 6f,
        3 => 0f,
        _ => null,
    };

    [Fact]
    public void Compute_ClusterWithMultiBlockObjectCells_ResolvesMassWithoutIndexingAir()
    {
        var singleCell = new Int3(4, 4, 4);
        var objCellA = new Int3(5, 4, 4);
        var objCellB = new Int3(6, 4, 4);
        var objCenter = new Vector3(6f, 4.5f, 4.5f);

        var solid = new HashSet<Int3> { singleCell, objCellA, objCellB };
        var gridBlocks = new Dictionary<Int3, ushort> { [singleCell] = 1 };
        var objects = new Dictionary<Int3, (int ObjectId, Vector3 Center, ushort Block)>
        {
            [objCellA] = (10, objCenter, 2),
            [objCellB] = (10, objCenter, 2),
        };

        var result = ClusterMass.Compute(
            objCellB,
            p => p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < 16 && p.Y < 16 && p.Z < 16,
            solid.Contains,
            p => ClusterMass.SampleCell(
                p,
                gridBlocks.GetValueOrDefault(p, ClusterMass.Air),
                objects.TryGetValue(p, out var obj) ? obj : null,
                StrictPaletteMass));

        // Single-cell block: mass 2 at (4.5, 4.5, 4.5); multi-block object counted once: mass 6 at (6.0, 4.5, 4.5).
        // Weighted X = (2 * 4.5 + 6 * 6.0) / 8 = 45 / 8 = 5.625.
        Assert.Equal(3, result.Visited.Count);
        Assert.Contains(singleCell, result.Visited);
        Assert.Contains(objCellA, result.Visited);
        Assert.Contains(objCellB, result.Visited);
        Assert.Equal(5.625f, result.Center.X, 4);
        Assert.Equal(4.5f, result.Center.Y, 4);
        Assert.Equal(4.5f, result.Center.Z, 4);
    }

    [Fact]
    public void Compute_MultiBlockOnlyCluster_CountsObjectOnceAtModelCenter()
    {
        var objCells = new[] { new Int3(2, 3, 4), new Int3(3, 3, 4), new Int3(2, 4, 4), new Int3(3, 4, 4) };
        var solid = new HashSet<Int3>(objCells);
        var center = new Vector3(3f, 4f, 4.5f);

        var result = ClusterMass.Compute(
            objCells[0],
            _ => true,
            solid.Contains,
            p => ClusterMass.SampleCell(p, ClusterMass.Air, (42, center, 2), StrictPaletteMass));

        Assert.Equal(4, result.Visited.Count);
        Assert.Equal(center, result.Center);
    }

    [Fact]
    public void SampleCell_SolidCellWithNeitherGridNorObject_FallsBackToUnitMassWithoutIndexingAir()
    {
        var cell = new Int3(1, 2, 3);
        var sample = ClusterMass.SampleCell(cell, ClusterMass.Air, null, StrictPaletteMass);

        Assert.Null(sample.ObjectId);
        Assert.Equal(new Vector3(1.5f, 2.5f, 3.5f), sample.Center);
        Assert.Equal(1f, sample.Mass);
    }

    [Fact]
    public void Compute_NonSolidOrOutOfGridStart_ReturnsCellCenterAndEmptyVisited()
    {
        var start = new Int3(2, 5, 7);
        var result = ClusterMass.Compute(
            start,
            _ => true,
            _ => false,
            _ => throw new InvalidOperationException("Should not sample non-solid start"));

        Assert.Empty(result.Visited);
        Assert.Equal(new Vector3(2.5f, 5.5f, 7.5f), result.Center);
    }

    [Fact]
    public void Compute_ZeroOrNonFiniteMass_FallsBackToUnitMass()
    {
        var a = new Int3(0, 0, 0);
        var b = new Int3(1, 0, 0);
        var solid = new HashSet<Int3> { a, b };

        var result = ClusterMass.Compute(
            a,
            _ => true,
            solid.Contains,
            p => ClusterMass.SampleCell(p, p == a ? (ushort)3 : (ushort)4, null, StrictPaletteMass));

        Assert.Equal(2, result.Visited.Count);
        Assert.Equal(1f, result.Center.X, 4);
        Assert.Equal(0.5f, result.Center.Y, 4);
        Assert.Equal(0.5f, result.Center.Z, 4);
    }
}
