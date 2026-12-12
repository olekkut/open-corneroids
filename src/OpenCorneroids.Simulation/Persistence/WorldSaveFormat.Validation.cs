using System.Numerics;
using OpenCorneroids.Simulation.Navigation;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

public static partial class WorldSaveFormat
{
    /// <summary>Shared by write and read so a file this build writes is always one it accepts.</summary>
    /// <param name="checkShipCells">False while reading, where the ships' cells are decoded (and checked) afterwards.</param>
    static string? MetadataProblem(WorldSnapshot s, bool checkShipCells = true)
    {
        if (s.Name is null) return "the world has no name";
        if (s.Itemset is null || s.Itemset.Key is null || s.Itemset.Name is null || s.Itemset.PackId is null || s.Itemset.Fingerprint is null)
            return "the itemset binding is incomplete";
        if (s.Size < 1 || s.Size > MaxSize) return $"size {s.Size} is outside 1..{MaxSize}";
        if (PaletteProblem(s.Palette, "the palette", "palette entry") is { } palette) return palette;
        if (s.Player is null) return "the player state is missing";
        if (!IsFinite(s.Player.Position) || !IsFinite(s.Player.Velocity) || !IsFinite(s.Player.Drift) || !float.IsFinite(s.Player.Pitch) || !float.IsFinite(s.Player.Yaw) || !float.IsFinite(s.Player.Roll))
            return "the player state has a non-finite number";
        if (s.Inventory is null) return "the inventory is missing";
        if (s.TexturePacks is null) return "the texture pack list is missing";
        if (s.TexturePacks.Any(id => id is null)) return "a texture pack id is null";
        if (s.Suit is { } suit && (!double.IsFinite(suit.Health) || !double.IsFinite(suit.Power) || suit.Equipment is null || suit.Buffs is null
            || suit.Buffs.Any(b => b is null || !double.IsFinite(b.SecondsLeft))))
            return "the suit state is incomplete or has a non-finite number";
        return ObjectsProblem(s.Objects, s.Size, "object", "world", "the world") ?? ShipsProblem(s, checkShipCells) ?? AllTurnedProblem(s) ?? AllConsolesProblem(s)
            ?? AllContainersProblem(s) ?? BeaconsProblem(s.Beacons);
    }

    static string? BeaconsProblem(IReadOnlyList<Beacon>? beacons)
    {
        if (beacons is null) return "the beacon list is missing";
        if (beacons.Count > MaxBeacons) return $"the world has {beacons.Count} beacons, over the {MaxBeacons} limit";
        for (int i = 0; i < beacons.Count; i++)
        {
            var b = beacons[i];
            if (b is null) return $"beacon {i} is null";
            if (!IsFinite(b.Position)) return $"beacon {i} has a non-finite position";
            if (b.Message is null) return $"beacon {i} has no name";
            if (b.Message.Length > MaxBeaconMessage) return $"beacon {i} has a name of {b.Message.Length} characters, over the {MaxBeaconMessage} limit";
        }
        return null;
    }

    /// <summary>Checked after the ships, so a missing ship list or a bad ship size is reported as that.</summary>
    static string? AllTurnedProblem(WorldSnapshot s)
    {
        if (TurnedProblem(s.Turned, s.Size, "the world") is { } turned) return turned;
        for (int i = 0; i < s.Ships.Count; i++)
            if (TurnedProblem(s.Ships[i].Turned, s.Ships[i].Size, $"ship {i}") is { } shipTurned) return shipTurned;
        return null;
    }

    static string? TurnedProblem(IReadOnlyList<TurnedCell>? turned, int size, string where)
    {
        if (turned is null) return $"{where}'s turned-block list is missing";
        foreach (var t in turned)
        {
            if (t is null) return $"{where} has a null turned block";
            if (!Orientation.IsValidIndex(t.Orientation) || t.Orientation == 0)
                return $"{where} has a turned block with orientation {t.Orientation}, outside 1..{Orientation.Count - 1}";
            if (t.Cell.X < 0 || t.Cell.Y < 0 || t.Cell.Z < 0 || t.Cell.X >= size || t.Cell.Y >= size || t.Cell.Z >= size)
                return $"{where} has a turned block at {t.Cell}, outside its {size}-cell grid";
        }
        return null;
    }

    static string? AllConsolesProblem(WorldSnapshot s)
    {
        if (ConsolesProblem(s.Consoles, s.Size, "the world") is { } consoles) return consoles;
        for (int i = 0; i < s.Ships.Count; i++)
            if (ConsolesProblem(s.Ships[i].Consoles, s.Ships[i].Size, $"ship {i}") is { } shipConsoles) return shipConsoles;
        return null;
    }

    static string? ConsolesProblem(IReadOnlyList<SavedConsole>? consoles, int size, string where)
    {
        if (consoles is null) return $"{where}'s console list is missing";
        foreach (var c in consoles)
        {
            if (c is null) return $"{where} has a null console";
            if (!InGrid(c.Cell, size)) return $"{where} has a console at {c.Cell}, outside its {size}-cell grid";
            if (c.Camera is { } cam && !InGrid(cam, size)) return $"{where} has a console camera at {cam}, outside its {size}-cell grid";
            if (c.Groups is null) return $"{where} has a console with a null group list";
            foreach (var g in c.Groups)
            {
                if (g is null) return $"{where} has a console with a null group";
                if (g.Index < 0 || g.Index >= 10) return $"{where} has a console group with index {g.Index}, outside 0..9";
                if (g.Key is null) return $"{where} has a console group with a null key";
                if (g.Targets is null) return $"{where} has a console group with a null target list";
                foreach (var t in g.Targets)
                    if (!InGrid(t, size)) return $"{where} has a console target at {t}, outside its {size}-cell grid";
            }
        }
        return null;
    }

    static string? AllContainersProblem(WorldSnapshot s)
    {
        if (ContainersProblem(s.Containers, s.Size, "the world") is { } containers) return containers;
        for (int i = 0; i < s.Ships.Count; i++)
            if (ContainersProblem(s.Ships[i].Containers, s.Ships[i].Size, $"ship {i}") is { } shipContainers) return shipContainers;
        return null;
    }

    /// <remarks>Unknown item ids are kept, as in the player's inventory: the itemset decides what they are on load.</remarks>
    static string? ContainersProblem(IReadOnlyList<SavedContainer>? containers, int size, string where)
    {
        if (containers is null) return $"{where}'s chest list is missing";
        if (containers.Count > MaxContainers) return $"{where} has {containers.Count} chests, over the {MaxContainers} limit";
        var cells = new HashSet<Int3>();
        foreach (var c in containers)
        {
            if (c is null) return $"{where} has a null chest";
            if (!InGrid(c.Cell, size)) return $"{where} has a chest at {c.Cell}, outside its {size}-cell grid";
            if (!cells.Add(c.Cell)) return $"{where} has two chests at {c.Cell}";
            if (c.Slots is null) return $"{where} has a chest at {c.Cell} with no slot list";
            if (c.Slots.Count > MaxContainerSlots) return $"{where} has a chest at {c.Cell} with {c.Slots.Count} slots, over the {MaxContainerSlots} limit";
            foreach (var stack in c.Slots)
                if (stack is { Quantity: < 1 }) return $"{where} has a chest at {c.Cell} holding a stack of {stack.Quantity}";
        }
        return null;
    }

    static bool InGrid(Int3 p, int size) => p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < size && p.Y < size && p.Z < size;

    /// <param name="what">"the palette" or "ship 3's palette", for the whole-palette messages.</param>
    /// <param name="entry">"palette entry" or "ship 3 palette entry", for the per-entry messages.</param>
    static string? PaletteProblem(IReadOnlyList<int>? palette, string what, string entry)
    {
        if (palette is null || palette.Count == 0) return $"{what} is empty";
        if (palette.Count > MaxPaletteEntries) return $"{what} has {palette.Count} entries, over the {MaxPaletteEntries} limit";
        if (palette[0] != WorldSnapshot.AirBlockId) return $"{entry} 0 is {palette[0]}, not the air sentinel {WorldSnapshot.AirBlockId}";
        for (int i = 1; i < palette.Count; i++)
            if (palette[i] < 0) return $"{entry} {i} is the negative blockId {palette[i]}";
        return null;
    }

    /// <summary>
    /// What can be checked without the itemset. The origin is the footprint's minimum cell, so it must lie inside the
    /// grid; whether the whole footprint fits needs the block's shape (<see cref="PlacedObject.FootprintProblem"/>).
    /// </summary>
    /// <param name="label">How each object is named in a message: "object" or "ship 2 object".</param>
    /// <param name="grid">"world" or "ship grid", as in "outside the 128-cell world".</param>
    /// <param name="owner">"the world" or "ship 2", as in "the world has 70000 objects".</param>
    static string? ObjectsProblem(IReadOnlyList<PlacedObject>? objects, int size, string label, string grid, string owner)
    {
        if (objects is null) return $"the {label} list is missing";
        if (objects.Count > MaxObjects) return $"{owner} has {objects.Count} objects, over the {MaxObjects} limit";
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            if (o is null) return $"{label} {i} is null";
            if (o.BlockId < 0) return $"{label} {i} has the negative blockId {o.BlockId}";
            if (!Orientation.IsValidIndex(o.Orientation)) return $"{label} {i} has orientation {o.Orientation}, outside 0..{Orientation.Count - 1}";
            var p = o.Origin;
            if (p.X < 0 || p.Y < 0 || p.Z < 0 || p.X >= size || p.Y >= size || p.Z >= size)
                return $"{label} {i} has origin {p}, outside the {size}-cell {grid}";
            if (!float.IsFinite(o.Open) || o.Open < 0 || o.Open > 1) return FormattableString.Invariant($"{label} {i} has open fraction {o.Open}, outside 0..1");
        }
        return null;
    }

    /// <summary>
    /// Every ship check that needs no itemset: a finite transform with a unit rotation (within
    /// <see cref="RotationTolerance"/>), a size in 1..<see cref="MaxShipSize"/>, the count and total-cell caps, a palette
    /// and objects under the world's rules and, when <paramref name="checkCells"/>, the cells themselves.
    /// </summary>
    static string? ShipsProblem(WorldSnapshot s, bool checkCells)
    {
        if (s.Ships is null) return "the ship list is missing";
        if (s.Ships.Count > MaxShips) return $"the world has {s.Ships.Count} ships, over the {MaxShips} limit";
        long total = 0;
        for (int i = 0; i < s.Ships.Count; i++)
        {
            var ship = s.Ships[i];
            if (ship is null) return $"ship {i} is null";
            if (!IsFinite(ship.Position) || !IsFinite(ship.LinearVelocity) || !IsFinite(ship.AngularVelocity))
                return $"ship {i} has a non-finite position or velocity";
            var q = ship.Rotation;
            if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W) ||
                Math.Abs(q.Length() - 1) > RotationTolerance)
                return $"ship {i} has a rotation that is not a unit quaternion";
            if (ship.Size < 1 || ship.Size > MaxShipSize) return $"ship {i} has size {ship.Size}, outside 1..{MaxShipSize}";
            total += (long)ship.Size * ship.Size * ship.Size;
            if (total > MaxTotalShipCells) return $"the ships have more than {MaxTotalShipCells} cells together, over the limit";
            if (PaletteProblem(ship.Palette, $"ship {i}'s palette", $"ship {i} palette entry") is { } palette) return palette;
            if (ObjectsProblem(ship.Objects, ship.Size, $"ship {i} object", "ship grid", $"ship {i}") is { } objects) return objects;
            if (checkCells && CellsProblem(ship.Cells, ship.Size, ship.Palette) is { } cells) return $"ship {i}: {cells}";
        }
        return null;
    }

    static string? CellsProblem(WorldSnapshot s) => CellsProblem(s.Cells, s.Size, s.Palette);

    static string? CellsProblem(ushort[]? cells, int size, IReadOnlyList<int> palette)
    {
        long expected = (long)size * size * size;
        if (cells is null || cells.Length != expected) return $"expected {expected} cells for size {size}, got {cells?.Length ?? 0}";
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] >= palette.Count) return $"cell {i} uses palette index {cells[i]}, but the palette has {palette.Count} entries";
        return null;
    }

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
