using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.Persistence;
using OpenCorneroids.Game.Player;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Game.World;

public partial class WorldView
{
    readonly Random _spillRandom = new();

    /// <summary>Stacks of loaded chests that found no slot, with where they belong; released on the first frame.</summary>
    readonly List<(Vector3 At, ItemStack Stack)> _chestLeftovers = [];

    async Task<Vector3> RestoreSavedGridsAsync(VoxelWorld world, WorldSnapshot saved, ProgressReporter? onProgress)
    {
        if (onProgress != null) await onProgress("Importing voxel world...", 0.50);
        // Objects whose block is gone, or that no longer fit this world, are dropped and counted like lost cells.
        LostCells = world.Import(saved.Palette, saved.Cells, saved.Size) + world.ImportObjects(saved.Objects);
        int unturned = world.ImportTurned(saved.Turned);
        int unbound = world.ImportConsoles(saved.Consoles);
        int unchested = KeepChestLeftovers(world, world.ImportContainers(saved.Containers));
        world.FlushMeshes();

        if (onProgress != null) await onProgress("Importing ships...", 0.60, completed: "World voxels rebuilt");

        int shipCount = saved.Ships.Count;
        for (int i = 0; i < shipCount; i++)
        {
            var savedShip = saved.Ships[i];
            if (onProgress != null && (shipCount <= 10 || (i + 1) % 5 == 0 || i == shipCount - 1))
            {
                double frac = 0.60 + 0.25 * ((double)(i + 1) / shipCount);
                string kind = savedShip.IsAsteroid ? "asteroid" : "ship";
                await onProgress($"Loading {kind}s ({i + 1} of {shipCount})...", frac, detail: $"Size {savedShip.Size}³ {kind}");
            }
            var ship = savedShip.IsAsteroid
                ? Grids.AddAsteroid(ShipGrid.SizeFor(savedShip.Size))
                : Grids.AddShip(ShipGrid.SizeFor(savedShip.Size));
            ship.RestoreMotion(savedShip);
            if (!savedShip.IsAsteroid && !string.IsNullOrEmpty(savedShip.Name))
                ship.Name = savedShip.Name;

            LostCells += ship.Import(savedShip.Palette, savedShip.Cells, savedShip.Size) + ship.ImportObjects(savedShip.Objects);
            unturned += ship.ImportTurned(savedShip.Turned);
            unbound += ship.ImportConsoles(savedShip.Consoles);
            unchested += KeepChestLeftovers(ship, ship.ImportContainers(savedShip.Containers));
            ship.FlushMeshes();
            // Everything it had is gone (counted above): an empty ship is not kept.
            if (ship.IsEmpty) Grids.RemoveShip(ship);
            else GD.Print(FormattableString.Invariant(
                $"Loaded {ship.Name}: {ship.BlockCount} blocks, moving at {ship.LinearVelocity.Length():0.##} m/s, turning at {ship.AngularVelocity.Length():0.###} rad/s"));
        }
        if (unturned > 0)
            AddLoadNote($"{unturned} turned block(s) could not be turned again and face the default way.");
        if (unbound > 0)
            AddLoadNote($"{unbound} console binding(s) no longer matched their blocks and were dropped.");
        int beaconsDropped = Simulation.Navigation.Beacons.Restore(saved.Beacons, Beacons, Cvars.Int(Simulation.Settings.Cvars.BeaconNameMax));
        if (beaconsDropped > 0)
            AddLoadNote($"{beaconsDropped} beacon(s) had no name or no valid position and were dropped.");
        if (unchested > 0 || _chestLeftovers.Count > 0)
            AddLoadNote(FormattableString.Invariant($"{unchested} chest(s) no longer matched their blocks; {_chestLeftovers.Count} stack(s) that no longer fit a chest go into the inventory, and what does not fit there floats where the chest was for {Cvars.Get(Simulation.Settings.Cvars.ItemLifetime):0.#} s."));
        return saved.Player.Position.ToGodot();
    }

    /// <summary>
    /// Puts the saved inventory and suit back (see <see cref="InventoryRestore"/>), in either mode. The suit is only
    /// created when the save has one, so a creative world that never had a survival player still has none.
    /// </summary>
    void RestorePlayerItems(WorldSnapshot saved)
    {
        var name = Itemset.Header.Name;
        var inventory = InventoryRestore.Restore(Inventory, saved.Inventory, Itemset);
        LostItems = inventory.LostItems;
        if (inventory.Describe(name) is { } inventoryNote) AddLoadNote(inventoryNote);
        if (saved.Suit is not { } suitState) return;
        Suit = new Suit(Itemset);
        var suit = InventoryRestore.RestoreSuit(Suit, suitState, Inventory);
        LostItems += suit.LostItems;
        if (suit.Describe(name) is { } suitNote) AddLoadNote(suitNote + ".");
    }

    void AddLoadNote(string note)
    {
        _loadNotes.Add(note);
        GD.PushWarning(note);
    }

    /// <summary>The world as it is right now, ready for <see cref="WorldStore.Save"/>.</summary>
    public WorldSnapshot ToSnapshot()
    {
        var (palette, cells) = Voxels.Export();
        var (eye, velocity) = Player.StandingSpot();
        var rotation = Player.Rotation;
        if (Player.PilotShip is { } piloted)
        {
            var toShip = piloted.ToGlobal(piloted.Mass.CenterOfMass.ToGodot()) - eye;
            rotation = FlyCamera.LevelRotation(toShip.LengthSquared() > 0.01f ? toShip : -Player.GlobalTransform.Basis.Z);
        }
        var player = new PlayerState(eye.ToNumerics(), velocity.ToNumerics(), rotation.X, rotation.Y) { Roll = rotation.Z };
        // Whatever the mode: a survival world saved while in creative must not lose its survival items. A stack held on
        // the cursor (saving with an item window open, or quitting from one) is saved with them.
        var slots = InventoryRestore.SlotsToSave(Inventory, Suit, _windows?.Hand.Held);
        return new WorldSnapshot(Info.Name, DateTimeOffset.Now, Binding, Info.Seed, VoxelWorld.Size, palette, cells, player, slots)
        {
            Creative = Creative,
            TexturePacks = Info.TexturePackIds,
            Objects = Voxels.ExportObjects(),
            Turned = Voxels.ExportTurned(),
            Consoles = Voxels.ExportConsoles(),
            Containers = Voxels.ExportContainers(),
            Beacons = [.. Beacons],
            Ships = [.. Grids.Ships.Where(s => !s.IsEmpty).Select(s => s.ToSnapshot())],
            Suit = Suit?.Save(),
            Rules = InventorySize.RulesToSave(Cvars.Export(CvarFlags.World), Cvars.Int(Simulation.Settings.Cvars.InventorySlots), slots.Count),
            CheatsUsed = Cvars.CheatsUsed,
        };
    }

    public string? Save()
    {
        if (IsRemoteClient)
        {
            GD.Print($"Not saving '{Info.Name}': world saves are owned by the multiplayer server");
            _hud.Flash("World save is owned by the server");
            return null;
        }
        if (HoldSaves)
        {
            GD.Print($"Not saving '{Info.Name}': the load has not been confirmed yet, so the file keeps what it had");
            return null;
        }
        try
        {
            WorldStore.SaveFile(Info.FilePath, ToSnapshot());
            GD.Print($"Saved world '{Info.Name}' to {Info.FilePath}");
            _hud.Flash("Saved");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            var error = $"Could not save '{Info.Name}': {e.Message}";
            GD.PushError(error);
            _hud.Flash(error, warning: true, seconds: 6);
            return error;
        }
    }

    /// <summary>
    /// A broken chest throws out what it held, as in the original (<c>sv_container_spill</c>): every stack floats away
    /// from the block's centre in a random direction at <c>sv_container_spill_speed_min</c>..<c>_max</c>, out of reach
    /// of pickup for <c>sv_container_spill_pickup_delay</c>. In creative mode too (ours): the contents float there to
    /// be picked up into the survival inventory rather than being lost with the block.
    /// </summary>
    void SpillContainer(Vector3 at, IReadOnlyList<ItemStack> stacks)
    {
        if (!Cvars.Bool(Simulation.Settings.Cvars.ContainerSpill)) return;
        var drops = EnsureDrops();
        float min = Cvars.Float(Simulation.Settings.Cvars.ContainerSpillSpeedMin);
        float max = Cvars.Float(Simulation.Settings.Cvars.ContainerSpillSpeedMax);
        double delay = Cvars.Get(Simulation.Settings.Cvars.ContainerSpillPickupDelay);
        foreach (var stack in stacks)
            drops.Drop(stack.ItemId, stack.Quantity, at, ContainerSpill.Velocity(_spillRandom, min, max).ToGodot(), delay);
    }

    /// <summary>
    /// Keeps what a grid's saved chests gave back on load (a chest that became smaller, or one whose block is gone), with
    /// the chest's position, for <see cref="ReleaseChestLeftovers"/>. Positions are taken now: an emptied ship is removed
    /// right after.
    /// </summary>
    /// <returns>How many saved chests were not restored.</returns>
    int KeepChestLeftovers(BlockGrid grid, ContainerLoad load)
    {
        foreach (var (cell, stack) in load.Leftovers)
            _chestLeftovers.Add((grid.Transform * ((Vector3)cell.ToGodot() + new Vector3(0.5f, 0.5f, 0.5f)), stack));
        return load.Dropped;
    }

    /// <summary>
    /// Ours: the leftovers of loaded chests go into the survival inventory (in either mode), and only what does not fit
    /// there floats where the chest was, like any floating item for <c>sv_item_lifetime</c>; the original empties a
    /// chest whose size changed.
    /// </summary>
    void ReleaseChestLeftovers()
    {
        foreach (var (at, stack) in _chestLeftovers)
        {
            int left = Inventory.Add(stack.ItemId, stack.Quantity);
            if (left > 0) EnsureDrops().Drop(stack.ItemId, left, at);
        }
        _chestLeftovers.Clear();
    }
}
