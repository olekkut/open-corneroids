using Godot;
using OpenCorneroids.Game.Content;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Grids;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.World;

/// <summary>What the player aims at: a grid block, or a whole world object, in one grid.</summary>
/// <param name="Grid">The grid it belongs to: the static world or a ship.</param>
/// <param name="Cell">The grid cell (grid-local); for an object its origin, so aiming at different cells of one object
/// is one target (drilling progress survives moving the aim across a door).</param>
/// <param name="Object">The object, or null for a grid block.</param>
public readonly record struct BlockTarget(BlockGrid Grid, Vector3I Cell, WorldObject? Object);

/// <summary>
/// A bounded cubic block grid with its own transform: the static asteroid world (<see cref="VoxelWorld"/>) or a ship
/// (<see cref="ShipGrid"/>). Single-cell blocks live in a chunked array, each chunk meshed into one MeshInstance3D;
/// multi-cell blocks are world objects (<see cref="WorldObject"/>) beside it. Block (x,y,z) occupies the unit cube from
/// (x,y,z) to (x+1,y+1,z+1) in the grid's LOCAL coordinates; meshes, lights and object nodes are children of this node,
/// so moving or turning the node moves everything. Point-light blocks get a real light.
/// </summary>
/// <remarks>
/// Two occupancy maps sit next to the cells: footprint cell → object (what placing must not overlap) and model cell →
/// object (what is solid). <see cref="IsSolid"/> is the single answer to "can I pass through / does the ray stop
/// here", shared by collision, the ray cast and mining; footprint space that is not model (thruster exhaust, door
/// travel) is passable but reserved. Every query and edit takes grid-local cells; <see cref="Node3D.ToLocal"/> and
/// <see cref="Node3D.ToGlobal"/> convert.
/// </remarks>
public abstract partial class BlockGrid : Node3D
{
    public const int ChunkSize = 16;

    /// <summary>The grid blocks, with per-chunk counts and the object model cells, so emptiness, block counts and
    /// <see cref="IsSolid"/> never scan or hash.</summary>
    readonly VoxelCells _voxels;
    readonly int _chunks;
    readonly Dictionary<int, WorldObject> _objects = new();
    readonly Dictionary<Vector3I, WorldObject> _footprints = new();
    readonly Dictionary<Vector3I, WorldObject> _solid = new();
    readonly HashSet<Vector3I> _fullCells = new();
    /// <summary>Grid cells holding a powered block (<see cref="BlockPalette.IsPowered"/>), kept up to date by every
    /// edit so power networks never scan the whole grid.</summary>
    readonly HashSet<Vector3I> _powered = new();
    /// <summary>Grid cells holding a gun block (a turned single-cell cannon), kept up to date like <see cref="_powered"/>
    /// so firing never scans the grid for guns.</summary>
    readonly HashSet<Vector3I> _guns = new();
    int _nextObjectId = 1;
    BlockPalette _palette = null!;
    BlockTextures _textures = null!;
    TextureMapping _mapping;
    ObjectPartCache _parts = new();

    /// <param name="size">Edge length in cells; a positive multiple of <see cref="ChunkSize"/>.</param>
    protected BlockGrid(int size)
    {
        if (size < ChunkSize || size % ChunkSize != 0)
            throw new ArgumentOutOfRangeException(nameof(size), size, $"A grid edge must be a positive multiple of {ChunkSize}.");
        GridSize = size;
        _chunks = size / ChunkSize;
        _voxels = new VoxelCells(size);
        _chunkNodes = new MeshInstance3D?[_chunks * _chunks * _chunks];
        _dirty = new DirtyChunks(_chunkNodes.Length);
        _batched = new List<WorldObject>?[_chunkNodes.Length];
        _objectChunkNodes = new MeshInstance3D?[_chunkNodes.Length];
        _objectsDirty = new DirtyChunks(_chunkNodes.Length);
        _batching = BatchingWanted;
        // Processed after every other node, so the edits of a frame are meshed in that same frame.
        ProcessPriority = RemeshPriority;
        SolidQuery = (x, y, z) => IsSolid(new Vector3I(x, y, z));
        Systems = new GridSystems(this);
    }

    /// <summary>Power networks and how they look, and for a ship its thrusters. The static world has them too, so a
    /// structure shows the same textures before and after it is launched.</summary>
    public GridSystems Systems { get; }

    /// <summary>Console colour-group bindings, key assignments, and bound cameras on this grid.</summary>
    public ShipConsoleBindings Consoles { get; } = new();

    /// <summary>
    /// What the chests (container blocks) on this grid hold, keyed by cell. Forgotten whenever a cell changes, so a new
    /// block never finds old contents; <see cref="GridSet.Break"/> takes them out first to spill them.
    /// </summary>
    public GridContainers Containers { get; } = new();

    /// <summary>Edge length of the cubic grid, in cells.</summary>
    public int GridSize { get; }

    public BlockPalette Palette => _palette;

    /// <summary>Bumped by every edit (blocks, objects), so derived data such as a ship's mass knows when to recompute.</summary>
    public int Revision { get; private set; }

    /// <summary>Bumped whenever an object's model cells move (a door sliding), which <see cref="Revision"/> does not
    /// count: what is solid changed, but nothing was built or broken.</summary>
    public int ModelRevision { get; private set; }

    /// <summary>
    /// When false, open doors stay open instead of closing after their time (<c>--open-doors</c>, so a screenshot taken
    /// seconds later still shows them open).
    /// </summary>
    public bool AutoCloseDoors { get; set; } = true;

    public IReadOnlyCollection<WorldObject> Objects => _objects.Values;

    /// <summary>The refusal for a placement that leaves the grid, e.g. "No room: that would reach outside the world".</summary>
    protected abstract string OutsideMessage { get; }

    public void Initialize(BlockPalette palette, BlockTextures textures, TextureMapping mapping, ObjectPartCache? parts = null)
    {
        _palette = palette;
        _textures = textures;
        _mapping = mapping;
        _parts = parts ?? new ObjectPartCache();
        CellsReplaced();
    }

    /// <summary>Session-scoped multi-block mesh part cache shared by every grid in the same world.</summary>
    public ObjectPartCache Parts => _parts;

    /// <summary>The cells with their bookkeeping, for data a grid kind derives from them (a ship's collision points).</summary>
    protected VoxelCells CellStore => _voxels;

    /// <summary>The block atlas, e.g. for a material that draws models differently (the placement ghost).</summary>
    public BlockTextures Textures => _textures;

    /// <summary>How multi-block faces lay out their texture regions; a new grid (a ship) takes the world's.</summary>
    public TextureMapping Mapping => _mapping;

    // ---- coordinates ----

    /// <summary>A world direction in local axes (the grid is never scaled, so lengths are kept).</summary>
    public Vector3 DirectionToLocal(Vector3 world) => GlobalTransform.Basis.Inverse() * world;

    /// <summary>The world centre of the grid's cube and its bounding-sphere radius, for cheap "can this matter" tests.</summary>
    public (Vector3 Center, float Radius) Bounds => (ToGlobal(Vector3.One * (GridSize * 0.5f)), GridSize * 0.8661f);

    /// <summary>How many 16³ sectors hold any block: what the original counts to cap the parasites on an entity. Kept
    /// up to date by every edit.</summary>
    public int FilledChunks => _voxels.FilledChunks;

    /// <summary>
    /// Finds the closest solid cell (grid block or object model cell) within <paramref name="maxDistance"/> of
    /// <paramref name="localPos"/> (grid-local coordinates). Empty chunks are skipped in one check, and objects whose
    /// cells all lie further away than the best cell so far are skipped by their bounds.
    /// </summary>
    public (Vector3I Cell, float Distance)? NearestSolidBlock(Vector3 localPos, float maxDistance)
    {
        float bestDistSq = maxDistance * maxDistance;
        Vector3I? bestCell = null;

        int minCx = Math.Max(0, Mathf.FloorToInt((localPos.X - maxDistance) / ChunkSize));
        int maxCx = Math.Min(_chunks - 1, Mathf.FloorToInt((localPos.X + maxDistance) / ChunkSize));
        int minCy = Math.Max(0, Mathf.FloorToInt((localPos.Y - maxDistance) / ChunkSize));
        int maxCy = Math.Min(_chunks - 1, Mathf.FloorToInt((localPos.Y + maxDistance) / ChunkSize));
        int minCz = Math.Max(0, Mathf.FloorToInt((localPos.Z - maxDistance) / ChunkSize));
        int maxCz = Math.Min(_chunks - 1, Mathf.FloorToInt((localPos.Z + maxDistance) / ChunkSize));

        int loX = Math.Max(0, Mathf.FloorToInt(localPos.X - maxDistance));
        int hiX = Math.Min(GridSize - 1, Mathf.FloorToInt(localPos.X + maxDistance));
        int loY = Math.Max(0, Mathf.FloorToInt(localPos.Y - maxDistance));
        int hiY = Math.Min(GridSize - 1, Mathf.FloorToInt(localPos.Y + maxDistance));
        int loZ = Math.Max(0, Mathf.FloorToInt(localPos.Z - maxDistance));
        int hiZ = Math.Min(GridSize - 1, Mathf.FloorToInt(localPos.Z + maxDistance));

        for (int cz = minCz; cz <= maxCz; cz++)
        for (int cy = minCy; cy <= maxCy; cy++)
        for (int cx = minCx; cx <= maxCx; cx++)
        {
            int slot = (cz * _chunks + cy) * _chunks + cx;
            if (_voxels.BlocksInChunk(slot) == 0) continue;
            int z0 = Math.Max(loZ, cz * ChunkSize), z1 = Math.Min(hiZ, (cz + 1) * ChunkSize - 1);
            int y0 = Math.Max(loY, cy * ChunkSize), y1 = Math.Min(hiY, (cy + 1) * ChunkSize - 1);
            int x0 = Math.Max(loX, cx * ChunkSize), x1 = Math.Min(hiX, (cx + 1) * ChunkSize - 1);
            for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (_voxels[(z * GridSize + y) * GridSize + x] == BlockPalette.Air) continue;
                float d2 = localPos.DistanceSquaredTo(new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    bestCell = new Vector3I(x, y, z);
                }
            }
        }

        foreach (var obj in _objects.Values)
        {
            if (DistanceSquaredToCells(localPos, obj.CellSpan) > bestDistSq) continue;
            foreach (var cell in obj.ModelCells)
            {
                float d2 = localPos.DistanceSquaredTo(new Vector3(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f));
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    bestCell = cell;
                }
            }
        }

        return bestCell is { } found ? (found, MathF.Sqrt(bestDistSq)) : null;
    }

    /// <summary>Squared distance from <paramref name="p"/> to the box of the cells an object's model can cover: no
    /// cell centre of it is nearer.</summary>
    static float DistanceSquaredToCells(Vector3 p, ModelCellSpan span)
    {
        float dx = Math.Max(0, Math.Max(span.Lo.X - p.X, p.X - (span.Hi.X + 1)));
        float dy = Math.Max(0, Math.Max(span.Lo.Y - p.Y, p.Y - (span.Hi.Y + 1)));
        float dz = Math.Max(0, Math.Max(span.Lo.Z - p.Z, p.Z - (span.Hi.Z + 1)));
        return dx * dx + dy * dy + dz * dz;
    }

    int _clusterRevision = -1;
    int _clusterModelRevision = -1;
    readonly Dictionary<Vector3I, Vector3> _clusterCenterCache = new();

    /// <summary>
    /// Returns the world-space centre of mass of the connected solid cluster containing <paramref name="cell"/>.
    /// Cached and invalidated when the grid revision changes.
    /// </summary>
    public Vector3 ClusterCenterOfMass(Vector3I cell)
    {
        if (Revision != _clusterRevision || ModelRevision != _clusterModelRevision)
        {
            _clusterCenterCache.Clear();
            _clusterRevision = Revision;
            _clusterModelRevision = ModelRevision;
        }

        if (_clusterCenterCache.TryGetValue(cell, out var cached))
            return cached;

        if (!InGrid(cell) || !IsSolid(cell))
            return ToGlobal((Vector3)cell + new Vector3(0.5f, 0.5f, 0.5f));

        var result = ClusterMass.Compute(
            cell.ToInt3(),
            p => InGrid(p.ToGodot()),
            p => IsSolid(p.ToGodot()),
            p =>
            {
                var gp = p.ToGodot();
                ushort block = Get(gp);
                (int ObjectId, System.Numerics.Vector3 Center, ushort Block)? multi = null;
                if (block == BlockPalette.Air && ObjectAt(gp) is { } obj)
                    multi = (obj.Id, obj.Shape.ModelBox(obj.Origin, obj.Orientation).Center, obj.Block);
                return ClusterMass.SampleCell(p, block, multi, b => Palette.Item(b).Block?.Mass);
            });

        var worldCenter = ToGlobal(result.Center.ToGodot());

        foreach (var v in result.Visited)
            _clusterCenterCache[v.ToGodot()] = worldCenter;

        return worldCenter;
    }

    // ---- cells ----

    public bool InGrid(Vector3I p) =>
        p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < GridSize && p.Y < GridSize && p.Z < GridSize;

    /// <summary>The grid block at <paramref name="p"/>; objects are not in the grid, see <see cref="IsSolid"/>.</summary>
    public ushort Get(Vector3I p) => InGrid(p) ? _voxels[Index(p)] : BlockPalette.Air;

    // ---- turned cells ----
    // A single-cell block normally has no orientation: the cell holds only the block. Blocks whose look or use depends
    // on which way they face (BlockPalette.IsTurnable: a console, a crafting station, a cannon) may be turned when
    // placed; their orientation lives here, keyed by cell, and is cleared whenever the cell changes.
    readonly Dictionary<Vector3I, Orientation> _turned = new();

    /// <summary>How the grid block at <paramref name="p"/> is turned; <see cref="Orientation.Default"/> for most cells.</summary>
    public Orientation TurnOf(Vector3I p) => _turned.Count > 0 && _turned.TryGetValue(p, out var o) ? o : Orientation.Default;

    /// <summary>Every turned cell, for saves and for a launch carrying them onto a ship.</summary>
    public IReadOnlyDictionary<Vector3I, Orientation> Turned => _turned;

    /// <summary>Turns the grid block at <paramref name="p"/> (a turnable one) and remeshes it.</summary>
    public void SetTurn(Vector3I p, Orientation o)
    {
        if (!InGrid(p) || !Turn(p, _voxels[Index(p)], o)) return;
        Revision++;
        RebuildAround([p]);
    }

    /// <summary>Records <paramref name="o"/> for the cell without remeshing; false when nothing changed.</summary>
    bool Turn(Vector3I p, ushort block, Orientation o)
    {
        if (block == BlockPalette.Air || o == Orientation.Default || !_palette.IsTurnable(block)) return _turned.Remove(p);
        if (_turned.TryGetValue(p, out var old) && old == o) return false;
        _turned[p] = o;
        return true;
    }

    /// <summary>Copies every cell, in <c>(z * GridSize + y) * GridSize + x</c> order, into <paramref name="buffer"/>
    /// (GridSize³ long), for work done off the main thread on a snapshot.</summary>
    public void CopyCellsTo(ushort[] buffer) => _voxels.CopyTo(buffer);

    /// <summary>A grid block or an object's model is there: collision, ray casts and mining stop here. Two array reads.</summary>
    public bool IsSolid(Vector3I p) => _voxels.IsSolid(p.X, p.Y, p.Z);

    /// <summary><see cref="IsSolid"/> in the form <see cref="Simulation.Physics.VoxelCollider"/> takes, made once so the
    /// per-frame collision of the player against every grid allocates nothing.</summary>
    public Func<int, int, int, bool> SolidQuery { get; }

    /// <summary>
    /// What takes up <paramref name="p"/> for another grid's placement: the grid block there, or the object whose
    /// footprint covers it (its model, exhaust or door travel), or air when nothing does (also outside the grid, which is
    /// no concern of another grid's).
    /// </summary>
    public ushort OccupantAt(Vector3I p)
    {
        var block = Get(p);
        return block != BlockPalette.Air ? block : _footprints.TryGetValue(p, out var obj) ? obj.Block : BlockPalette.Air;
    }

    /// <summary>Nothing may be placed here: outside the grid, a grid block, or any object's footprint.</summary>
    public bool IsReserved(Vector3I p) => ReservedProblem(p) is not null;

    /// <summary>Why nothing may be placed at <paramref name="p"/> (see <see cref="IsReserved"/>), or null if something may.</summary>
    public string? ReservedProblem(Vector3I p) =>
        !InGrid(p) ? OutsideMessage
        : Get(p) != BlockPalette.Air ? "No room: blocks are in the way"
        : _footprints.TryGetValue(p, out var obj) ? $"No room: that space belongs to {_palette.Item(obj.Block).Name}"
        : null;

    /// <summary>For the chunk mesher: an opaque object model fills this cell, so grid faces against it are hidden.</summary>
    public bool HidesFaces(Vector3I p) => _fullCells.Contains(p);

    /// <summary>The object whose model covers <paramref name="p"/>, if any.</summary>
    public WorldObject? ObjectAt(Vector3I p) => _solid.GetValueOrDefault(p);

    /// <summary>The object whose full footprint (model, exhaust wash or door travel) covers <paramref name="p"/>, if any.</summary>
    public WorldObject? FootprintObjectAt(Vector3I p) => _footprints.GetValueOrDefault(p);

    /// <summary>The object whose placement <see cref="WorldObject.Origin"/> is <paramref name="origin"/>, if any.
    /// Console bindings record an object's origin, which for some orientations is an empty exhaust cell rather than a solid cell.</summary>
    public WorldObject? ObjectAtOrigin(Vector3I origin) =>
        _footprints.TryGetValue(origin, out var obj) && obj.Origin == origin.ToInt3() ? obj : null;

    /// <summary>What a ray stopping at the solid cell <paramref name="hit"/> targets.</summary>
    public BlockTarget TargetAt(Vector3I hit) =>
        ObjectAt(hit) is { } obj ? new BlockTarget(this, obj.Origin.ToGodot(), obj) : new BlockTarget(this, hit, null);

    /// <summary>The palette index of a target (air if it is gone).</summary>
    public ushort BlockOf(BlockTarget target) =>
        target.Object is { } obj ? (_objects.ContainsKey(obj.Id) ? obj.Block : BlockPalette.Air) : Get(target.Cell);

    /// <summary>Removes the target, grid block or whole object.</summary>
    public void Break(BlockTarget target)
    {
        if (target.Object is { } obj) RemoveObject(obj);
        else Set(target.Cell, BlockPalette.Air);
    }

    /// <summary>No grid block and no object left.</summary>
    public bool IsEmpty => _objects.Count == 0 && _voxels.Count == 0;

    /// <summary>Grid blocks (objects not counted), kept up to date by every edit.</summary>
    public int GridBlockCount => _voxels.Count;

    /// <summary>Every grid block that is not air, with its cell, in cell order; empty chunks are skipped.</summary>
    public IEnumerable<(Vector3I Cell, ushort Block)> Blocks()
    {
        foreach (var (cell, block) in _voxels.Blocks()) yield return (cell.ToGodot(), block);
    }

    /// <summary>The smallest and largest cell holding a grid block, or null when there is none; only the outer chunks
    /// are scanned.</summary>
    public (Vector3I Min, Vector3I Max)? BlockBounds() =>
        _voxels.TryBlockBounds(out var min, out var max) ? (min.ToGodot(), max.ToGodot()) : null;

    /// <summary>Grid cells holding a gun block (objects are in <see cref="Objects"/>).</summary>
    public IReadOnlyCollection<Vector3I> GunCells => _guns;

    /// <summary>Grid blocks that take part in power networks, with their cells (objects are in <see cref="Objects"/>).</summary>
    public IEnumerable<(Vector3I Cell, ushort Block)> PoweredBlocks() => _powered.Select(p => (p, Get(p)));

    /// <summary>Keeps the powered-cell and gun-cell sets in step with the block now at <paramref name="p"/>.</summary>
    void TrackPower(Vector3I p, ushort block)
    {
        if (_palette.IsPowered(block)) _powered.Add(p);
        else _powered.Remove(p);
        if (_palette.IsGun(block)) _guns.Add(p);
        else _guns.Remove(p);
    }

    /// <summary>A block went away or was replaced: its console bindings and chest contents go with it.</summary>
    void ForgetBlockState(Int3 cell)
    {
        Consoles.RemoveBlock(cell);
        Containers.Forget(cell);
    }

    /// <summary>The one place a grid block is written: the cell store and what derives from it (a ship's mass).</summary>
    void WriteCell(Vector3I p, ushort block)
    {
        var old = _voxels.SetAt(Index(p), block);
        if (old != block) BlockChanged(p, old, block);
    }

    /// <summary>A grid block changed from <paramref name="old"/> to <paramref name="now"/> (either may be air).</summary>
    protected virtual void BlockChanged(Vector3I p, ushort old, ushort now) { }

    /// <summary>An object was placed (<paramref name="added"/>) or removed.</summary>
    protected virtual void ObjectChanged(WorldObject obj, bool added) { }

    /// <summary>Every grid block may have changed at once (a load, a new palette): derived data starts over.</summary>
    protected virtual void CellsReplaced() { }

    /// <summary>Sets a block without remeshing; call <see cref="RebuildAll"/> afterwards. For world generation.</summary>
    public void SetRaw(Vector3I p, ushort block)
    {
        if (!InGrid(p)) return;
        if (_voxels[Index(p)] != block) ForgetBlockState(p.ToInt3());
        WriteCell(p, block);
        _turned.Remove(p);
        TrackPower(p, block);
        Revision++;
    }

    /// <summary>Sets a grid block and marks the affected chunks for remeshing. Returns false outside the grid, or for an object
    /// block, which belongs in <see cref="AddObject"/>.</summary>
    public bool Set(Vector3I p, ushort block) => Set(p, block, Orientation.Default);

    /// <summary>As <see cref="Set(Vector3I, ushort)"/>, turned by <paramref name="o"/> if the block is turnable.</summary>
    public bool Set(Vector3I p, ushort block, Orientation o)
    {
        if (!InGrid(p) || (block != BlockPalette.Air && _palette.IsObject(block))) return false;
        if (_voxels[Index(p)] != block) ForgetBlockState(p.ToInt3());
        WriteCell(p, block);
        Turn(p, block, o);
        Revision++;
        UpdateLight(p, block);
        TrackPower(p, block);
        var chunk = new Vector3I(p.X / ChunkSize, p.Y / ChunkSize, p.Z / ChunkSize);
        MarkChunk(chunk);
        // A block on a chunk border also changes which faces the neighbouring chunk shows.
        for (int axis = 0; axis < 3; axis++)
        {
            int local = p[axis] % ChunkSize;
            var step = Vector3I.Zero;
            step[axis] = 1;
            if (local == 0) MarkChunk(chunk - step);
            if (local == ChunkSize - 1) MarkChunk(chunk + step);
        }
        return true;
    }

    /// <summary>Empties many cells with one remesh of the touched chunks (a launch takes a whole structure out).</summary>
    public void ClearCells(IReadOnlyCollection<Vector3I> cells) => SetCells(cells.Select(p => (p, BlockPalette.Air)).ToList());

    /// <summary>
    /// Sets many grid blocks with one remesh of the touched chunks (cells outside the grid and object blocks are
    /// skipped, as <see cref="Set"/> refuses them).
    /// </summary>
    public void SetCells(IReadOnlyCollection<(Vector3I Cell, ushort Block)> cells)
    {
        foreach (var (p, block) in cells)
        {
            if (!InGrid(p) || (block != BlockPalette.Air && _palette.IsObject(block)) || _voxels[Index(p)] == block) continue;
            ForgetBlockState(p.ToInt3());
            WriteCell(p, block);
            _turned.Remove(p);
            UpdateLight(p, block);
            TrackPower(p, block);
        }
        Revision++;
        RebuildAround(cells.Select(c => c.Cell));
    }

    int Index(Vector3I p) => (p.Z * GridSize + p.Y) * GridSize + p.X;
}
