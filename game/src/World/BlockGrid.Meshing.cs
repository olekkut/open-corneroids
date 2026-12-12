using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Content;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Grids;
using OpenCorneroids.Simulation.Shapes;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.World;

public abstract partial class BlockGrid
{
    const int MaxLights = 64;

    readonly MeshInstance3D?[] _chunkNodes;
    /// <summary>Chunks whose meshes wait for the end of the frame (<see cref="FlushMeshes"/>).</summary>
    readonly DirtyChunks _dirty;
    readonly List<int> _toBuild = new();
    readonly Dictionary<Vector3I, OmniLight3D> _lights = new();
    /// <summary>Grid cells drawn with their unpowered textures (<see cref="SetInactive"/>).</summary>
    readonly HashSet<Vector3I> _inactive = new();
    /// <summary>Grid cells and multi-block object ids currently on an unpowered network (whether or not they have
    /// distinct unpowered textures), used to turn off block-mounted lights.</summary>
    readonly HashSet<Vector3I> _unpoweredCells = new();
    readonly HashSet<int> _unpoweredObjects = new();
    /// <summary>Lights of light-emitting objects, by object id, capped separately from grid lights so neither starves the
    /// other. Children of the grid, not of the object's mesh, so they stay when objects are drawn merged.</summary>
    readonly Dictionary<int, OmniLight3D> _objectLights = new();
    /// <summary>Whether objects other than doors are drawn merged per chunk (<c>cl_batch_objects</c>).</summary>
    bool _batching;
    /// <summary>The merged-drawn objects of each chunk, by the chunk of their origin.</summary>
    readonly List<WorldObject>?[] _batched;
    /// <summary>Each chunk's merged object mesh, beside its block mesh.</summary>
    readonly MeshInstance3D?[] _objectChunkNodes;
    /// <summary>Chunks whose merged object meshes wait for the end of the frame.</summary>
    readonly DirtyChunks _objectsDirty;

    /// <summary>
    /// The block's textured model as placed objects show it (same faces, regions and <see cref="TextureMapping"/>),
    /// built at origin zero so one mesh serves wherever it is moved to. For the placement ghost, with its own material.
    /// </summary>
    public ArrayMesh? ModelMesh(ushort block, Orientation o, Material material) =>
        _palette.Shape(block) is { } shape ? ObjectMesher.Build(shape, Int3.Zero, o, _mapping, _textures, material) : null;

    ArrayMesh BuildObjectMesh(ushort block, BlockShape shape, Int3 origin, Orientation o, bool active) =>
        ObjectMesher.Build(shape, origin, o, _mapping, _textures, _palette.IsCutout(block) ? _textures.Cutout : _textures.Opaque, active);

    /// <summary>An object's own mesh node, drawn only within the view distance; the caller adds it to the grid.</summary>
    MeshInstance3D ObjectNode(int id, ushort block, BlockShape shape, Int3 origin, Orientation o, bool active) =>
        Settings.Visuals.Chunk(new MeshInstance3D
        {
            Name = $"Object_{id}",
            Mesh = BuildObjectMesh(block, shape, origin, o, active),
        });

    /// <summary>Moves the model's mesh and its light to where open fraction <paramref name="open"/> has them. A merged
    /// object never moves (only doors do, and they keep their own node).</summary>
    void PlaceNode(WorldObject obj, float open)
    {
        var offset = obj.Door is { } door ? obj.Orientation.Apply(DoorMotion.Offset(open, door)).ToGodot() : Vector3.Zero;
        if (obj.Node is { } node) node.Position = offset;
        if (_objectLights.TryGetValue(obj.Id, out var light))
            light.Position = obj.Shape.ModelBox(obj.Origin, obj.Orientation).Center.ToGodot() + offset;
    }

    // ---- inactive textures and block lights ----

    /// <summary>For the chunk mesher: the grid block here is drawn with its unpowered textures.</summary>
    public bool IsInactive(Vector3I p) => _inactive.Count > 0 && _inactive.Contains(p);

    /// <summary>
    /// Which blocks show their unpowered (<c>deactiveTextures</c>) textures: the grid cells in <paramref name="cells"/>
    /// and the objects in <paramref name="objects"/>; everything else shows its active ones. Only what changed is
    /// remeshed: the chunks of grid cells that switched, and the meshes of objects that switched. Blocks without
    /// unpowered textures of their own are skipped, since they look the same either way.
    /// </summary>
    public void SetInactive(IReadOnlySet<Vector3I> cells, IReadOnlySet<WorldObject> objects)
    {
        _unpoweredCells.Clear();
        _unpoweredCells.UnionWith(cells);
        _unpoweredObjects.Clear();
        foreach (var obj in objects) _unpoweredObjects.Add(obj.Id);

        var wanted = new HashSet<Vector3I>();
        foreach (var p in cells)
            if (_palette.HasInactive(Get(p))) wanted.Add(p);
        var chunks = new HashSet<Vector3I>();
        foreach (var p in _inactive)
            if (!wanted.Contains(p)) chunks.Add(ChunkOf(p));
        foreach (var p in wanted)
            if (!_inactive.Contains(p)) chunks.Add(ChunkOf(p));
        _inactive.Clear();
        _inactive.UnionWith(wanted);
        foreach (var chunk in chunks) MarkChunk(chunk);

        foreach (var obj in _objects.Values)
        {
            bool active = !objects.Contains(obj) || !_palette.HasInactive(obj.Block);
            if (obj.Active == active) continue;
            obj.Active = active;
            if (obj.Node is { } node) node.Mesh = BuildObjectMesh(obj.Block, obj.Shape, obj.Origin, obj.Orientation, active);
            else _objectsDirty.Mark(SlotOf(obj.Origin));
        }

        UpdateLightVisibility();
    }

    /// <summary>Re-applies <c>cl_lighting</c> and per-block power state to every live grid's block lights.</summary>
    public static void LightingChanged()
    {
        foreach (var grid in Live) grid.UpdateLightVisibility();
    }

    void UpdateLightVisibility()
    {
        bool lightingOn = Settings.Visuals.LightingOn;
        foreach (var (cell, light) in _lights)
            light.Visible = BlockLightRules.IsLightVisible(lightingOn, blockActive: !_unpoweredCells.Contains(cell));
        foreach (var (id, light) in _objectLights)
            light.Visible = BlockLightRules.IsLightVisible(lightingOn, blockActive: !_unpoweredObjects.Contains(id));
    }

    void AddObjectLight(int id, ItemDef item)
    {
        if (item.Get<LightComponent>() is not { } light || _objectLights.Count >= MaxLights) return;
        var omni = PointLights.MakeBlockLight(light.Light.Color, light.Light.Radius,
            BlockLightRules.IsLightVisible(Settings.Visuals.LightingOn, blockActive: true));
        omni.Name = $"ObjectLight_{id}";
        _objectLights[id] = omni;
        AddChild(omni);
    }

    void RemoveObjectLight(int id)
    {
        if (_objectLights.Remove(id, out var light)) NodeLifetime.FreeSafely(light);
        _unpoweredObjects.Remove(id);
    }

    /// <summary>Recreates the lights of light-emitting blocks and the powered-cell set from the cells.</summary>
    void RebuildLights()
    {
        foreach (var light in _lights.Values) NodeLifetime.FreeSafely(light);
        _lights.Clear();
        _unpoweredCells.Clear();
        _powered.Clear();
        _guns.Clear();
        foreach (var (cell, block) in Blocks())
        {
            UpdateLight(cell, block);
            TrackPower(cell, block);
        }
    }

    void UpdateLight(Vector3I p, ushort block)
    {
        if (_lights.Remove(p, out var old)) NodeLifetime.FreeSafely(old);
        _unpoweredCells.Remove(p);
        if (block == BlockPalette.Air || _lights.Count >= MaxLights) return;
        if (_palette.Item(block).Get<LightComponent>() is not { } light) return;
        var omni = PointLights.MakeBlockLight(light.Light.Color, light.Light.Radius,
            BlockLightRules.IsLightVisible(Settings.Visuals.LightingOn, blockActive: true));
        omni.Position = new Vector3(p.X + 0.5f, p.Y + 0.5f, p.Z + 0.5f);
        _lights[p] = omni;
        AddChild(omni);
    }

    // ---- merged object meshes (cl_batch_objects) ----

    /// <summary>The <c>cl_batch_objects</c> setting.</summary>
    static bool BatchingWanted => Settings.GameSettings.Cvars.Bool(Simulation.Settings.Cvars.BatchObjects);

    /// <summary>Reused for every merged object mesh: opaque and see-through models go into separate surfaces.</summary>
    static readonly MeshBatch OpaqueBatch = new(), CutoutBatch = new();

    /// <summary>The chunk slot of the cell <paramref name="p"/> (inside the grid): where an object with that origin is drawn.</summary>
    int SlotOf(Int3 p) => (p.Z / ChunkSize * _chunks + p.Y / ChunkSize) * _chunks + p.X / ChunkSize;

    /// <summary>Draws the object as part of its origin chunk's merged mesh from the next flush.</summary>
    void Batch(WorldObject obj)
    {
        int slot = SlotOf(obj.Origin);
        (_batched[slot] ??= new()).Add(obj);
        _objectsDirty.Mark(slot);
    }

    /// <summary>Takes the object out of its chunk's merged mesh from the next flush.</summary>
    void Unbatch(WorldObject obj)
    {
        int slot = SlotOf(obj.Origin);
        if (_batched[slot]?.Remove(obj) == true) _objectsDirty.Mark(slot);
    }

    /// <summary>
    /// Switches every live grid between merged object meshes and one node per object, when <c>cl_batch_objects</c>
    /// changes. A grid outside the tree catches up when it enters it.
    /// </summary>
    public static void BatchingChanged()
    {
        foreach (var grid in Live) grid.SetBatching(BatchingWanted);
    }

    /// <summary>Moves every object but the doors into the merged meshes, or out of them into nodes of their own.</summary>
    void SetBatching(bool on)
    {
        if (_batching == on) return;
        _batching = on;
        foreach (var obj in _objects.Values)
        {
            if (obj.Door is not null) continue;
            if (on && obj.Node is { } node)
            {
                NodeLifetime.FreeSafely(node);
                obj.Node = null;
                Batch(obj);
            }
            else if (!on && obj.Node is null)
            {
                Unbatch(obj);
                obj.Node = ObjectNode(obj.Id, obj.Block, obj.Shape, obj.Origin, obj.Orientation, obj.Active);
                AddChild(obj.Node);
                PlaceNode(obj, obj.DoorState.Open);
            }
        }
    }

    /// <summary>Builds the merged object meshes of the chunks that changed since the last flush: every waiting one, as
    /// they are only copies of cached arrays.</summary>
    void FlushObjects()
    {
        if (_objectsDirty.Count == 0) return;
        _objectsDirty.Take(int.MaxValue, _ => 0, _toBuild);
        foreach (int slot in _toBuild) RebuildObjectSlot(slot);
    }

    /// <summary>One chunk's merged object mesh: each object's cached part moved to its origin, opaque models in the first
    /// surface and see-through ones in the second, as in the block meshes.</summary>
    void RebuildObjectSlot(int slot)
    {
        using var timing = PerfMonitor.Measure(PerfMonitor.Remesh);
        OpaqueBatch.Clear();
        CutoutBatch.Clear();
        if (_batched[slot] is { } objects)
            foreach (var obj in objects)
            {
                var part = _parts.Get(_palette, _textures, _mapping, obj.Block, obj.Shape, obj.Orientation, obj.Active);
                (_palette.IsCutout(obj.Block) ? CutoutBatch : OpaqueBatch).Add(part, obj.Origin.ToVector3());
            }
        if (OpaqueBatch.IsEmpty && CutoutBatch.IsEmpty)
        {
            NodeLifetime.FreeSafely(_objectChunkNodes[slot]);
            _objectChunkNodes[slot] = null;
            return;
        }
        var mesh = new ArrayMesh();
        if (!OpaqueBatch.IsEmpty)
            ObjectMesher.AddSurface(mesh, OpaqueBatch.Positions, OpaqueBatch.Normals, OpaqueBatch.Uvs, OpaqueBatch.Indices, _textures.Opaque);
        if (!CutoutBatch.IsEmpty)
            ObjectMesher.AddSurface(mesh, CutoutBatch.Positions, CutoutBatch.Normals, CutoutBatch.Uvs, CutoutBatch.Indices, _textures.Cutout);
        if (_objectChunkNodes[slot] is null)
        {
            var chunk = ChunkAt(slot);
            _objectChunkNodes[slot] = Settings.Visuals.Chunk(new MeshInstance3D { Name = $"Objects_{chunk.X}_{chunk.Y}_{chunk.Z}" });
            AddChild(_objectChunkNodes[slot]);
        }
        _objectChunkNodes[slot]!.Mesh = mesh;
    }

    // ---- chunk remeshing and scheduling ----

    /// <summary>Remeshes every chunk at once (a load or a new world, which must not wait for the per-frame budget) and
    /// recreates the lights of light-emitting blocks, which <see cref="SetRaw"/> skips.</summary>
    public void RebuildAll()
    {
        RebuildLights();
        MarkAllChunks();
        FlushMeshes();
    }

    /// <summary>Marks every chunk for remeshing, in slot order.</summary>
    void MarkAllChunks()
    {
        for (int slot = 0; slot < _chunkNodes.Length; slot++) _dirty.Mark(slot);
    }

    /// <summary>Marks for remeshing the chunks holding these cells or any of their face neighbours.</summary>
    void RebuildAround(IEnumerable<Vector3I> cells)
    {
        var chunks = new HashSet<Vector3I>();
        foreach (var p in cells)
        {
            chunks.Add(ChunkOf(p));
            for (int axis = 0; axis < 3; axis++)
            {
                var step = Vector3I.Zero;
                step[axis] = 1;
                chunks.Add(ChunkOf(p + step));
                chunks.Add(ChunkOf(p - step));
            }
        }
        foreach (var chunk in chunks) MarkChunk(chunk);
    }

    /// <summary>
    /// After the fully covered object cells changed: marks for remeshing only the chunks of grid blocks next to those cells, the
    /// only faces <see cref="HidesFaces"/> affects. A door sliding through open space changes its full cells twice per
    /// cell of travel and would otherwise remesh several chunks each time for no visible change.
    /// </summary>
    void RebuildFacesAgainst(IEnumerable<Vector3I> cells)
    {
        var chunks = new HashSet<Vector3I>();
        foreach (var p in cells)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                var step = Vector3I.Zero;
                step[axis] = 1;
                if (Get(p + step) != BlockPalette.Air) chunks.Add(ChunkOf(p + step));
                if (Get(p - step) != BlockPalette.Air) chunks.Add(ChunkOf(p - step));
            }
        }
        foreach (var chunk in chunks) MarkChunk(chunk);
    }

    static Vector3I ChunkOf(Vector3I p) =>
        new(Mathf.FloorToInt(p.X / (float)ChunkSize), Mathf.FloorToInt(p.Y / (float)ChunkSize), Mathf.FloorToInt(p.Z / (float)ChunkSize));

    /// <summary>After every other node's <c>_Process</c> (Godot runs lower priorities first).</summary>
    const int RemeshPriority = 1000;

    /// <summary>Decides once per frame which waiting chunks of all grids are built (<c>cl_remesh_per_frame</c>).</summary>
    static readonly RemeshScheduler Scheduler = new();

    /// <summary>Every grid in the scene tree, and its queue at the same index, for <see cref="FlushAllMeshes"/>.</summary>
    static readonly List<BlockGrid> Live = new();
    static readonly List<DirtyChunks> LiveQueues = new();
    static readonly List<(int Queue, int Slot)> ToBuild = new();

    /// <summary>The camera in each live grid's local space, filled only when the per-frame limit has to choose.</summary>
    static Vector3[] _eyes = [];

    /// <summary>Squared distance from the camera to a chunk centre. Grids are never scaled, so this is the world
    /// distance and chunks of different grids compare fairly.</summary>
    static readonly Func<int, int, float> DistanceToEye = (queue, slot) => Live[queue].ChunkCenter(slot).DistanceSquaredTo(_eyes[queue]);

    /// <summary>Chunks waiting for their mesh.</summary>
    public int PendingChunks => _dirty.Count;

    public override void _EnterTree()
    {
        Live.Add(this);
        LiveQueues.Add(_dirty);
        SetBatching(BatchingWanted);
        UpdateLightVisibility();
    }

    public override void _ExitTree()
    {
        int index = Live.IndexOf(this);
        if (index >= 0)
        {
            Live.RemoveAt(index);
            LiveQueues.RemoveAt(index);
        }
        if (Live.Count == 0)
        {
            _parts.Clear();
            OpaqueBatch.Clear();
            CutoutBatch.Clear();
        }
    }

    /// <summary>The first grid processed in a frame flushes every grid; the others find nothing left to do.</summary>
    public override void _Process(double delta)
    {
        if (Scheduler.StartFrame((long)Engine.GetProcessFrames())) FlushAllMeshes(GetViewport()?.GetCamera3D());
    }

    /// <summary>
    /// Builds the meshes of the chunks that edits marked since the last flush, in every grid in the tree: each chunk once
    /// however many edits touched it, as the original rebuilds a changed sector once, in the next frame. With
    /// <c>cl_remesh_per_frame</c> above 0 only that many are built per frame, the nearest to the camera first whichever
    /// grid they are in, and the rest wait (the original builds one per frame); at 0 (ours, the default) every waiting
    /// chunk is built now. Runs after every other node each frame, so a frame's edits show in that frame, including
    /// those of a grid added to the tree during the frame.
    /// </summary>
    static void FlushAllMeshes(Camera3D? camera)
    {
        foreach (var grid in Live) grid.FlushObjects();
        int waiting = 0;
        foreach (var queue in LiveQueues) waiting += queue.Count;
        if (waiting == 0) return;
        int perFrame = Settings.GameSettings.Cvars.Int(Simulation.Settings.Cvars.RemeshPerFrame);
        if (perFrame > 0 && perFrame < waiting)
        {
            if (_eyes.Length < Live.Count) _eyes = new Vector3[Math.Max(Live.Count, _eyes.Length * 2)];
            for (int i = 0; i < Live.Count; i++)
                _eyes[i] = camera is null ? Vector3.One * (Live[i].GridSize * 0.5f) : Live[i].ToLocal(camera.GlobalPosition);
        }
        Scheduler.Take(LiveQueues, perFrame, DistanceToEye, ToBuild);
        foreach (var (queue, slot) in ToBuild) Live[queue].RebuildSlot(slot);
    }

    /// <summary>
    /// Builds every waiting chunk of this grid now, ignoring <c>cl_remesh_per_frame</c>: for a load, a new world or an
    /// imported structure, which must not appear piece by piece.
    /// </summary>
    public void FlushMeshes()
    {
        _dirty.Take(int.MaxValue, _ => 0, _toBuild);
        foreach (int slot in _toBuild) RebuildSlot(slot);
        FlushObjects();
    }

    /// <summary>Queues a chunk's mesh for <see cref="FlushMeshes"/>; chunks outside the grid are ignored.</summary>
    void MarkChunk(Vector3I chunk)
    {
        if (chunk.X < 0 || chunk.Y < 0 || chunk.Z < 0 || chunk.X >= _chunks || chunk.Y >= _chunks || chunk.Z >= _chunks) return;
        _dirty.Mark((chunk.Z * _chunks + chunk.Y) * _chunks + chunk.X);
    }

    Vector3I ChunkAt(int slot) => new(slot % _chunks, slot / _chunks % _chunks, slot / (_chunks * _chunks));

    Vector3 ChunkCenter(int slot) => ((Vector3)ChunkAt(slot) + new Vector3(0.5f, 0.5f, 0.5f)) * ChunkSize;

    void RebuildSlot(int slot)
    {
        var chunk = ChunkAt(slot);
        using var timing = PerfMonitor.Measure(PerfMonitor.Remesh);
        var mesh = ChunkMesher.Build(this, chunk * ChunkSize, ChunkSize, _textures.Opaque, _textures.Cutout);
        if (mesh is null)
        {
            NodeLifetime.FreeSafely(_chunkNodes[slot]);
            _chunkNodes[slot] = null;
            return;
        }
        if (_chunkNodes[slot] is null)
        {
            _chunkNodes[slot] = Settings.Visuals.Chunk(new MeshInstance3D { Name = $"Chunk_{chunk.X}_{chunk.Y}_{chunk.Z}" });
            AddChild(_chunkNodes[slot]);
        }
        _chunkNodes[slot]!.Mesh = mesh;
    }
}
