using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Audio;
using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.World;

public abstract partial class BlockGrid
{
    // ---- objects ----

    /// <summary>Why the object block <paramref name="block"/> can't go at <paramref name="origin"/>, or null if it can.
    /// The player's body is the caller's check.</summary>
    public string? ObjectProblem(ushort block, Int3 origin, Orientation o)
    {
        if (_palette.Shape(block) is not { } shape) return $"{_palette.Item(block).Name} is not a multi-block";
        foreach (var cell in shape.Footprint(origin, o))
        {
            var p = cell.ToGodot();
            if (!InGrid(p)) return OutsideMessage;
            if (Get(p) != BlockPalette.Air) return "No room: blocks are in the way";
            if (_footprints.ContainsKey(p)) return $"No room: overlaps {_palette.Item(_footprints[p].Block).Name}";
        }
        return null;
    }

    /// <summary>
    /// Places an object block. Returns null (and changes nothing) when <see cref="ObjectProblem"/> objects, unless
    /// <paramref name="clearGrid"/> is set: then grid blocks in the footprint are removed first (the showcase builds
    /// through rock), though other objects still block it.
    /// </summary>
    /// <param name="open">Door open fraction to resume from (<see cref="DoorState.Resting"/>); ignored for non-doors.</param>
    public WorldObject? AddObject(ushort block, Int3 origin, Orientation o, float open = 0, bool clearGrid = false)
    {
        if (_palette.Shape(block) is not { } shape) return null;
        if (clearGrid)
        {
            var cells = shape.Footprint(origin, o).Select(c => c.ToGodot()).ToList();
            if (cells.Any(p => !InGrid(p) || _footprints.ContainsKey(p))) return null;
            // Cleared without per-cell remeshing (Set rebuilds up to four chunks per cell; a bay door has hundreds of
            // cells), then the touched chunks once.
            ClearCells(cells.Where(p => Get(p) != BlockPalette.Air).ToList());
        }
        else if (ObjectProblem(block, origin, o) is not null) return null;

        var item = _palette.Item(block);
        bool cutout = _palette.IsCutout(block);
        var door = item.Get<DoorComponent>();
        int id = _nextObjectId++;
        // Doors move, so they keep a node of their own; everything else is drawn merged with its chunk when batching.
        var node = door is null && _batching ? null : ObjectNode(id, block, shape, origin, o, active: true);
        var obj = new WorldObject(id, block, shape, origin, o, door, Simulation.Grids.FaceVisibility.ObjectHidesFaces(cutout, _palette.IsSeeThrough(block)), node)
        {
            DoorState = door is null ? DoorState.Closed : DoorState.Resting(open),
        };
        if (node is not null) AddChild(node);
        else Batch(obj);
        AddObjectLight(id, item);
        _objects[obj.Id] = obj;
        foreach (var p in obj.Footprint) _footprints[p] = obj;
        MoveModel(obj, obj.DoorState.Open, obj.CellsAt(obj.DoorState.Open), obj.SpanAt(obj.DoorState.Open));
        ObjectChanged(obj, added: true);
        Revision++;
        return obj;
    }

    public void RemoveObject(WorldObject obj)
    {
        if (!_objects.Remove(obj.Id)) return;
        ForgetBlockState(obj.Origin);
        foreach (var p in obj.Footprint) _footprints.Remove(p);
        foreach (var p in obj.ModelCells) RemoveSolid(p);
        foreach (var p in obj.FullCells) _fullCells.Remove(p);
        RebuildFacesAgainst(obj.FullCells);
        RemoveObjectLight(obj.Id);
        if (obj.Node is { } node) NodeLifetime.FreeSafely(node);
        else Unbatch(obj);
        ObjectChanged(obj, added: false);
        Revision++;
    }

    void RemoveSolid(Vector3I p)
    {
        _solid.Remove(p);
        _voxels.SetObjectCell(p.X, p.Y, p.Z, false);
    }

    /// <summary>Puts the model (cells, hidden grid faces, mesh position) where open fraction <paramref name="open"/> has it.
    /// <paramref name="cells"/> and <paramref name="span"/> are <see cref="WorldObject.CellsAt"/> and
    /// <see cref="WorldObject.SpanAt"/> for that fraction, which the caller has already computed (a sliding door needs
    /// them for the body check too).</summary>
    void MoveModel(WorldObject obj, float open, HashSet<Vector3I> cells, ModelCellSpan span)
    {
        foreach (var p in obj.ModelCells) RemoveSolid(p);
        foreach (var p in cells)
        {
            _solid[p] = obj;
            _voxels.SetObjectCell(p.X, p.Y, p.Z, true);
        }
        if (!cells.SetEquals(obj.ModelCells)) ModelRevision++;
        obj.ModelCells = cells;
        obj.CellSpan = span;

        var full = obj.FullCellsAt(cells, span);
        if (!full.SetEquals(obj.FullCells))
        {
            var changed = new HashSet<Vector3I>(full);
            changed.SymmetricExceptWith(obj.FullCells);
            foreach (var p in obj.FullCells) _fullCells.Remove(p);
            foreach (var p in full) _fullCells.Add(p);
            obj.FullCells = full;
            RebuildFacesAgainst(changed);
        }

        PlaceNode(obj, open);
    }

    // ---- doors ----

    /// <summary>F on a door: reverse it.</summary>
    public void ToggleDoor(WorldObject obj)
    {
        if (obj.Door is null) return;
        var prev = obj.DoorState;
        obj.DoorState = DoorMotion.Toggle(prev);
        if (AudioCueRules.ShouldPlayDoorMoveOnToggle(prev))
            SoundSystem.Current?.PlayWorld(SoundCue.DoorMove, ToGlobal(obj.ModelBox.GetCenter()));
    }

    /// <summary>
    /// Every door fully open at once (<c>--open-doors</c>), except a door whose open model would land in cells
    /// <paramref name="blocked"/> rejects (the player's body): that one stays as it is, the same rule
    /// <see cref="StepDoors"/> keeps. Returns how many doors were left shut that way.
    /// </summary>
    public int OpenAllDoors(Func<Func<Vector3I, bool>, bool> blocked)
    {
        int refused = 0;
        foreach (var obj in _objects.Values.Where(o => o.Door is not null))
        {
            var cells = obj.CellsAt(1);
            var current = obj.ModelCells;
            if (blocked(p => cells.Contains(p) && !current.Contains(p)))
            {
                refused++;
                continue;
            }
            obj.DoorState = new DoorState(1, true, 0);
            MoveModel(obj, 1, cells, obj.SpanAt(1));
        }
        return refused;
    }

    /// <summary>
    /// Moves every door one frame. A door whose model would move into cells where <paramref name="blocked"/> says the
    /// player is stays put; if it was closing, it opens again instead and <paramref name="refusedClose"/> is told, so a
    /// door can never shut on the player (ours; original behaviour unknown). <paramref name="blocked"/> gets a
    /// membership test for the grid-local cells the model would newly enter, so no set is built just to ask, and this grid,
    /// so one callback made once serves every grid.
    /// </summary>
    public void StepDoors(float delta, Func<BlockGrid, Func<Vector3I, bool>, bool> blocked, Action<WorldObject> refusedClose)
    {
        foreach (var obj in _objects.Values)
        {
            if (obj.Door is not { } door) continue;
            var state = obj.DoorState;
            var next = AutoCloseDoors || !state.Opening
                ? DoorMotion.Advance(state, door, delta)
                : new DoorState(DoorMotion.Step(state.Open, 1, door, delta), true, 0);
            if (next.Open == state.Open)
            {
                obj.DoorState = next;
                continue;
            }
            // While the door's cell span stays the same its cells do too: only the mesh moves.
            var span = obj.SpanAt(next.Open);
            if (span == obj.CellSpan)
            {
                obj.DoorState = next;
                PlaceNode(obj, next.Open);
                if (AudioCueRules.ShouldPlayDoorMoveOnStep(state, next))
                    SoundSystem.Current?.PlayWorld(SoundCue.DoorMove, ToGlobal(obj.ModelBox.GetCenter()));
                continue;
            }
            // Computed once and handed to MoveModel, which would otherwise build the same set again.
            var cells = obj.CellsAt(next.Open);
            var current = obj.ModelCells;
            if (!cells.IsSubsetOf(current) && blocked(this, p => cells.Contains(p) && !current.Contains(p)))
            {
                if (!next.Opening)
                {
                    obj.DoorState = new DoorState(state.Open, true, 0);
                    SoundSystem.Current?.PlayWorld(SoundCue.DoorMove, ToGlobal(obj.ModelBox.GetCenter()));
                    refusedClose(obj);
                }
                continue;
            }
            obj.DoorState = next;
            MoveModel(obj, next.Open, cells, span);
            if (AudioCueRules.ShouldPlayDoorMoveOnStep(state, next))
                SoundSystem.Current?.PlayWorld(SoundCue.DoorMove, ToGlobal(obj.ModelBox.GetCenter()));
        }
    }

    // ---- consoles, containers and persistence ----

    /// <summary>The objects for a save (original blockIds, so palette changes can't scramble them).</summary>
    public List<PlacedObject> ExportObjects() =>
        [.. _objects.Values.OrderBy(o => o.Id).Select(o => new PlacedObject(_palette.BlockIdOf(o.Block), o.Origin, o.Orientation.Index, o.DoorState.Open))];

    /// <summary>
    /// Restores saved turns onto the grid blocks already imported. A turn on a cell that is empty, outside the grid or
    /// holds a block that can't be turned (the itemset changed) is dropped: the block stays, facing the default way.
    /// Only the chunks around turned cells are remeshed again.
    /// </summary>
    /// <returns>How many saved turns were dropped.</returns>
    public int ImportTurned(IReadOnlyList<TurnedCell> saved)
    {
        int dropped = 0;
        var turned = new List<(Vector3I, Orientation)>();
        foreach (var t in saved)
        {
            var p = t.Cell.ToGodot();
            if (!Orientation.IsValidIndex(t.Orientation) || !InGrid(p) || !_palette.IsTurnable(_voxels[Index(p)])) dropped++;
            else turned.Add((p, Orientation.FromIndex(t.Orientation)));
        }
        SetTurns(turned);
        return dropped;
    }

    /// <summary>Turns many grid blocks with one remesh of the chunks around them (a launch, a load).</summary>
    public void SetTurns(IReadOnlyCollection<(Vector3I Cell, Orientation Turn)> turns)
    {
        var changed = new List<Vector3I>();
        foreach (var (p, o) in turns)
            if (InGrid(p) && Turn(p, _voxels[Index(p)], o)) changed.Add(p);
        if (changed.Count == 0) return;
        Revision++;
        RebuildAround(changed);
    }

    /// <summary>The turned cells for a save.</summary>
    public List<TurnedCell> ExportTurned() =>
        [.. _turned.OrderBy(t => t.Key.Z).ThenBy(t => t.Key.Y).ThenBy(t => t.Key.X).Select(t => new TurnedCell(t.Key.ToInt3(), t.Value.Index))];

    /// <summary>The console bindings for a save.</summary>
    public IReadOnlyList<SavedConsole> ExportConsoles() => Consoles.ToSnapshot();

    /// <summary>
    /// Restores saved console bindings after cells and objects have been imported. Bindings that no longer fit the
    /// blocks there (see <see cref="ShipConsoleBindings.LoadSnapshot"/>) are dropped.
    /// </summary>
    /// <returns>How many bindings were dropped.</returns>
    public int ImportConsoles(IReadOnlyList<SavedConsole> saved) =>
        Consoles.LoadSnapshot(saved,
            cell => BlockWithOriginAt(cell) is { } block && _palette.Item(block).Get<ConsoleComponent>() is { } c
                ? (c.Buttons, c.GunsOnly) : null,
            cell => BlockWithOriginAt(cell) is { } block ? TargetKind(_palette.Item(block)) : ConsoleTargetKind.None);

    /// <summary>The chests holding something, for a save.</summary>
    public IReadOnlyList<SavedContainer> ExportContainers() => Containers.ToSnapshot();

    /// <summary>
    /// Restores saved chests after cells and objects have been imported. A chest whose cell no longer holds a container
    /// block, or whose block became smaller, gives back what no longer fits (see <see cref="GridContainers.LoadSnapshot"/>).
    /// </summary>
    public ContainerLoad ImportContainers(IReadOnlyList<SavedContainer> saved) =>
        Containers.LoadSnapshot(saved, cell => ContainerAt(cell) is { } c ? ContainerRules.SlotCount(c) : null, _palette.MaxStackOf);

    /// <summary>The container block at a cell (the origin of a multi-cell one), or null when there is none.</summary>
    public ContainerComponent? ContainerAt(Int3 cell) =>
        BlockWithOriginAt(cell) is { } block ? _palette.Item(block).Get<ContainerComponent>() : null;

    /// <summary>The chest at <paramref name="cell"/>, made empty the first time it is opened.</summary>
    public Inventory OpenContainer(Int3 cell, ContainerComponent container) =>
        Containers.GetOrCreate(cell, ContainerRules.SlotCount(container), _palette.MaxStackOf);

    /// <summary>The grid block at a cell, or the object whose origin it is; null for air and out-of-grid cells.</summary>
    ushort? BlockWithOriginAt(Int3 cell)
    {
        var p = cell.ToGodot();
        if (!InGrid(p)) return null;
        var block = Get(p);
        if (block == BlockPalette.Air && _footprints.TryGetValue(p, out var obj) && obj.Origin == cell)
            block = obj.Block;
        return block == BlockPalette.Air ? null : block;
    }

    /// <summary>What an item can be bound to a console as, by the same rules as the bind tool.</summary>
    static ConsoleTargetKind TargetKind(ItemDef item) =>
        (item.Get<ThrusterComponent>() is not null ? ConsoleTargetKind.Thruster : ConsoleTargetKind.None) |
        (item.Get<GunComponent>() is not null ? ConsoleTargetKind.Gun : ConsoleTargetKind.None) |
        (item.Kind == "camera" ? ConsoleTargetKind.Camera : ConsoleTargetKind.None);

    /// <summary>
    /// Places saved objects after <see cref="Import"/>. Objects whose block this palette lacks (or now treats as a
    /// single-cell grid block), that would reach outside this grid, or that overlap what is already there are dropped;
    /// the return value counts them, to be reported like lost cells.
    /// </summary>
    public int ImportObjects(IReadOnlyList<PlacedObject> saved)
    {
        int lost = 0;
        foreach (var placed in saved)
        {
            if (_palette.IndexOfBlockId(placed.BlockId) is not { } block || _palette.Shape(block) is not { } shape ||
                placed.FootprintProblem(shape, GridSize) is not null ||
                AddObject(block, placed.Origin, Orientation.FromIndex(placed.Orientation), placed.Open) is null)
            {
                lost++;
                GD.PushWarning($"Saved object block {placed.BlockId} at {placed.Origin} could not be restored");
            }
        }
        return lost;
    }

    // ---- saves of the grid ----

    /// <summary>
    /// The cells for a save: a palette of ORIGINAL blockIds (entry 0 the air sentinel) and the grid re-indexed into it.
    /// Only blocks that actually occur get an entry, so the save's palette says exactly which blocks the grid needs.
    /// The grid order is the same as <see cref="WorldSnapshot.CellIndex"/>.
    /// </summary>
    public (List<int> Palette, ushort[] Cells) Export()
    {
        var palette = new List<int> { WorldSnapshot.AirBlockId };
        var toSaved = new ushort?[_palette.Count + 1];
        toSaved[BlockPalette.Air] = WorldSnapshot.Air;
        var cells = new ushort[_voxels.Cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            var block = _voxels[i];
            if (toSaved[block] is not { } saved)
            {
                saved = (ushort)palette.Count;
                palette.Add(_palette.BlockIdOf(block));
                toSaved[block] = saved;
            }
            cells[i] = saved;
        }
        return (palette, cells);
    }

    /// <summary>
    /// Replaces every cell with a saved grid (palette of original blockIds), rebuilds the lights and marks every chunk
    /// for remeshing. The caller imports the objects, turns and consoles next and then calls <see cref="FlushMeshes"/>,
    /// so each chunk is built once, with its turned blocks and the faces hidden by objects already right. BlockIds
    /// this palette lacks (removed from the itemset, no longer placeable here, or now an object block) become air, as do
    /// cells outside this grid's bounds when the save is larger. Returns how many solid cells were lost that way.
    /// </summary>
    public int Import(IReadOnlyList<int> savedPalette, ushort[] savedCells, int savedSize)
    {
        var toRuntime = new ushort[savedPalette.Count];
        for (int i = 0; i < savedPalette.Count; i++)
            toRuntime[i] = savedPalette[i] == WorldSnapshot.AirBlockId ? BlockPalette.Air
                : _palette.IndexOfBlockId(savedPalette[i]) is { } index && !_palette.IsObject(index) ? index : BlockPalette.Air;

        _voxels.ClearBlocks();
        _turned.Clear();
        int lost = 0;
        for (int z = 0; z < savedSize; z++)
        for (int y = 0; y < savedSize; y++)
        for (int x = 0; x < savedSize; x++)
        {
            var saved = savedCells[WorldSnapshot.CellIndex(savedSize, x, y, z)];
            if (saved == WorldSnapshot.Air) continue;
            var block = toRuntime[saved];
            var p = new Vector3I(x, y, z);
            if (block == BlockPalette.Air || !InGrid(p)) lost++;
            else _voxels.SetAt(Index(p), block);
        }
        Revision++;
        CellsReplaced();
        RebuildLights();
        MarkAllChunks();
        return lost;
    }
}
