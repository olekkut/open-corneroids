using System.Numerics;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Mass contribution of a single solid cell in a connected cluster: either a single-cell grid block
/// (<see cref="ObjectId"/> is null) or a multi-block object cell (deduplicated by <see cref="ObjectId"/> so the
/// object's mass is counted once at its model centre even when the walk visits multiple cells of that object).
/// </summary>
public readonly record struct ClusterMassSample(int? ObjectId, Vector3 Center, float Mass);

/// <summary>Local-space centre of mass of a 6-connected solid cluster and every cell visited while walking it.</summary>
public readonly record struct ClusterMassResult(Vector3 Center, IReadOnlyList<Int3> Visited);

/// <summary>
/// Walks a 6-connected solid cluster and computes its local-space centre of mass, resolving single-cell grid blocks
/// and multi-block objects safely without indexing the palette with air (0).
/// </summary>
public static class ClusterMass
{
    public const ushort Air = 0;

    static readonly Int3[] Steps =
    [
        new(1, 0, 0), new(-1, 0, 0),
        new(0, 1, 0), new(0, -1, 0),
        new(0, 0, 1), new(0, 0, -1),
    ];

    /// <summary>
    /// Resolves one solid cell's mass sample from its single-cell grid block and optional multi-block object.
    /// Never passes <see cref="Air"/> to <paramref name="massOfBlock"/>.
    /// </summary>
    public static ClusterMassSample SampleCell(
        Int3 cell,
        ushort gridBlock,
        (int ObjectId, Vector3 Center, ushort Block)? multiBlock,
        Func<ushort, float?> massOfBlock)
    {
        if (gridBlock != Air)
        {
            float mass = SanitizeMass(massOfBlock(gridBlock));
            return new ClusterMassSample(null, CellCenter(cell), mass);
        }

        if (multiBlock is { } obj && obj.Block != Air)
        {
            float mass = SanitizeMass(massOfBlock(obj.Block));
            var center = IsFinite(obj.Center) ? obj.Center : CellCenter(cell);
            return new ClusterMassSample(obj.ObjectId, center, mass);
        }

        return new ClusterMassSample(null, CellCenter(cell), 1f);
    }

    public static ClusterMassResult Compute(
        Int3 startCell,
        Func<Int3, bool> inGrid,
        Func<Int3, bool> isSolid,
        Func<Int3, ClusterMassSample> sampleAt)
    {
        var fallback = CellCenter(startCell);
        if (!inGrid(startCell) || !isSolid(startCell))
            return new ClusterMassResult(fallback, Array.Empty<Int3>());

        var visited = new List<Int3>();
        var queue = new Queue<Int3>();
        var seen = new HashSet<Int3>();
        HashSet<int>? seenObjects = null;

        queue.Enqueue(startCell);
        seen.Add(startCell);

        double sx = 0, sy = 0, sz = 0;
        double totalMass = 0;

        while (queue.TryDequeue(out var current))
        {
            visited.Add(current);

            var sample = sampleAt(current);
            bool count = true;
            if (sample.ObjectId is int objId)
            {
                seenObjects ??= new HashSet<int>();
                count = seenObjects.Add(objId);
            }

            if (count)
            {
                float mass = SanitizeMass(sample.Mass);
                var c = IsFinite(sample.Center) ? sample.Center : CellCenter(current);
                sx += (double)c.X * mass;
                sy += (double)c.Y * mass;
                sz += (double)c.Z * mass;
                totalMass += mass;
            }

            foreach (var step in Steps)
            {
                var next = current + step;
                if (inGrid(next) && isSolid(next) && seen.Add(next))
                    queue.Enqueue(next);
            }
        }

        var center = totalMass > 0
            ? new Vector3((float)(sx / totalMass), (float)(sy / totalMass), (float)(sz / totalMass))
            : fallback;
        return new ClusterMassResult(center, visited);
    }

    public static Vector3 CellCenter(Int3 cell) => new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);

    static float SanitizeMass(float? mass) => mass is { } m && float.IsFinite(m) && m > 0f ? m : 1f;

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
