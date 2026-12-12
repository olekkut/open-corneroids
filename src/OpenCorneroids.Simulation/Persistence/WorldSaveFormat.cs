using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Navigation;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

/// <summary>
/// The <c>.ocworld</c> container. Our own format; the original game's saves are not read or imitated.
/// <code>
/// "OCWS"          4 bytes ASCII magic
/// version         u16 little-endian
/// metadataLength  i32 little-endian, then that many bytes of UTF-8 JSON: everything except the cells
/// cells           one zlib stream (RFC 1950) running to the end of the file
/// </code>
/// The zlib data inflates to runs of (u16 little-endian palette index, unsigned LEB128 run length) that cover exactly
/// Size³ cells in index order. Worlds are mostly air, so runs shrink them by orders of magnitude before zlib even starts.
/// The metadata comes first and is length-prefixed so a world list can show names and itemsets without inflating cells.
/// </summary>
/// <remarks>
/// Files are untrusted (shared worlds, half-written files after a crash): <see cref="Read"/> and
/// <see cref="ReadSummary"/> report every malformed input as <see cref="WorldSaveException"/>. The cells have no length
/// prefix, so a truncated or unfinished file is caught by requiring the zlib stream to end in its Adler-32 trailer
/// exactly at the end of the file; .NET's inflater alone treats running out of input as a clean end.
/// </remarks>
public static class WorldSaveFormat
{
    /// <summary>The first format: cells, palette, player, inventory (and the optional fields added while it was current).</summary>
    public const ushort BaseVersion = 1;
    /// <summary>
    /// Version 1 plus <see cref="WorldSnapshot.Objects"/>. A version 1 reader skips unknown JSON members, so it would load
    /// such a file without its objects and erase them on its next save; the newer version makes it refuse the file
    /// ("update the game") instead. Files without objects are still written as <see cref="BaseVersion"/>, so older builds
    /// keep reading every world that has nothing for them to lose.
    /// </summary>
    public const ushort ObjectsVersion = 2;
    /// <summary>
    /// Version 2 plus <see cref="WorldSnapshot.Ships"/>, for the same reason: a version 2 reader would drop the ships.
    /// Files without ships keep the older versions.
    /// </summary>
    public const ushort ShipsVersion = 3;
    /// <summary>
    /// Version 3 plus <see cref="WorldSnapshot.Suit"/>: a version 3 reader would drop the worn equipment, which are items.
    /// Files without a suit (creative worlds) keep the older versions.
    /// </summary>
    public const ushort SuitVersion = 4;
    /// <summary>
    /// Version 4 plus <see cref="WorldSnapshot.Turned"/>, <see cref="ShipSnapshot.Turned"/>, and console bindings: a
    /// version 4 reader would load every turned console, station and cannon facing the default way, and save it so.
    /// </summary>
    public const ushort TurnedVersion = 5;
    /// <summary>
    /// Version 5 plus <see cref="WorldSnapshot.Containers"/> and <see cref="ShipSnapshot.Containers"/>: a version 5
    /// reader would load every chest empty and lose its items on the next save. Worlds without a chest that holds
    /// something keep the older versions.
    /// </summary>
    public const ushort ContainersVersion = 6;
    /// <summary>
    /// Version 6 plus <see cref="WorldSnapshot.Beacons"/>: a version 6 reader would load the world without its beacons
    /// and lose them on the next save. Worlds without beacons keep the older versions.
    /// </summary>
    public const ushort BeaconsVersion = 7;
    /// <summary>The newest version this build reads and writes.</summary>
    public const ushort CurrentVersion = BeaconsVersion;
    /// <summary>Largest accepted edge length; 1024³ cells is already 2 GiB in memory.</summary>
    public const int MaxSize = 1024;
    /// <summary>Metadata is small (names, palette, inventory); the cap stops a hostile length from allocating gigabytes.</summary>
    public const int MaxMetadataBytes = 16 * 1024 * 1024;
    /// <summary>Cells are u16, so the palette can't address more entries than this.</summary>
    public const int MaxPaletteEntries = ushort.MaxValue + 1;
    /// <summary>
    /// The compressed cells are buffered before they are inflated, so this bounds that buffer. Real worlds are mostly
    /// air and compress to kilobytes; tunable.
    /// </summary>
    public const int MaxCellBytes = 1 << 30;
    /// <summary>
    /// Most <see cref="WorldSnapshot.Objects"/> one world may hold. Far beyond any real ship, and small enough that the
    /// JSON stays well within <see cref="MaxMetadataBytes"/>; tunable.
    /// </summary>
    public const int MaxObjects = 65536;
    /// <summary>
    /// Most slots one saved chest may have. The original's largest container has 35; this leaves room for mods while a
    /// hostile file can't declare millions of slots. Tunable.
    /// </summary>
    public const int MaxContainerSlots = 1024;
    /// <summary>Most saved chests one grid may hold; tunable.</summary>
    public const int MaxContainers = 65536;
    /// <summary>Most beacons one world may hold. The original has no limit; this only stops a hostile file. Tunable.</summary>
    public const int MaxBeacons = 65536;
    /// <summary>Longest saved beacon name. Far above any name limit the settings allow; tunable.</summary>
    public const int MaxBeaconMessage = 256;
    /// <summary>Most <see cref="WorldSnapshot.Ships"/> one world may hold; tunable.</summary>
    public const int MaxShips = 64;
    /// <summary>Largest accepted ship grid edge; aligned with structure and legacy-world importers. Tunable.</summary>
    public const int MaxShipSize = 512;
    /// <summary>
    /// Cap on the cells of all ships together (two 512³ grids), checked before any ship grid is allocated, so a
    /// hostile file can't declare dozens of big ships in a few bytes and cost gigabytes. Tunable.
    /// </summary>
    public const long MaxTotalShipCells = 2L * MaxShipSize * MaxShipSize * MaxShipSize;
    /// <summary>How far a saved ship rotation's length may be from 1; float rounding of a normalised quaternion stays
    /// far below it.</summary>
    public const float RotationTolerance = 1e-3f;

    const int HeaderBytes = 10;
    const int ZlibHeaderBytes = 2;
    const int ZlibTrailerBytes = 4;
    const int MaxRunBytes = 2 + 5;
    static ReadOnlySpan<byte> Magic => "OCWS"u8;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 16,
    };

    public static void Write(Stream stream, WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(snapshot);
        if ((MetadataProblem(snapshot) ?? CellsProblem(snapshot)) is { } problem)
            throw new ArgumentException($"Cannot save world: {problem}.", nameof(snapshot));

        var metadata = JsonSerializer.SerializeToUtf8Bytes(MetadataDto.From(snapshot), Json);
        if (metadata.Length > MaxMetadataBytes)
            throw new ArgumentException($"Cannot save world: metadata is {metadata.Length} bytes, over the {MaxMetadataBytes} byte limit.", nameof(snapshot));
        using var cells = CompressCells(snapshot.Cells);
        if (cells.Length > MaxCellBytes)
            throw new ArgumentException($"Cannot save world: the compressed cells are {cells.Length} bytes, over the {MaxCellBytes} byte limit.", nameof(snapshot));

        Span<byte> header = stackalloc byte[HeaderBytes];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], VersionFor(snapshot));
        BinaryPrimitives.WriteInt32LittleEndian(header[6..], metadata.Length);
        stream.Write(header);
        stream.Write(metadata);
        stream.Write(cells.GetBuffer(), 0, (int)cells.Length);
    }

    /// <summary>The oldest version that can hold everything in <paramref name="snapshot"/>; see <see cref="ObjectsVersion"/>.</summary>
    public static ushort VersionFor(WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.Beacons is { Count: > 0 } ? BeaconsVersion
            : snapshot.Containers is { Count: > 0 } || snapshot.Ships is { } withChests && withChests.Any(s => s.Containers is { Count: > 0 }) ? ContainersVersion
            : snapshot.Turned is { Count: > 0 } || snapshot.Consoles is { Count: > 0 }
            || snapshot.Ships is { } ships && ships.Any(s => s.Turned is { Count: > 0 } || s.Consoles is { Count: > 0 }) ? TurnedVersion
            : snapshot.Suit is not null ? SuitVersion
            : snapshot.Ships is { Count: > 0 } ? ShipsVersion
            : snapshot.Objects is { Count: > 0 } ? ObjectsVersion
            : BaseVersion;
    }

    /// <summary>Reads the stream to its end; anything after the cells is damage, not a place for future data.</summary>
    public static WorldSnapshot Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Guard(() =>
        {
            var meta = ReadMetadata(stream, ShipCells.Fill);
            return meta with { Cells = ReadCells(stream, meta.Size, meta.Palette.Count) };
        });
    }

    /// <summary>
    /// Every check <see cref="Read"/> makes, cells and checksum included, without allocating the cell grid. Lets a world
    /// list tell a save whose header reads but whose body is cut off from a healthy one before the player picks it.
    /// </summary>
    /// <exception cref="WorldSaveException">The stream is not a readable world save.</exception>
    public static void Verify(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Guard(() =>
        {
            var meta = ReadMetadata(stream, ShipCells.Verify);
            ReadCells(stream, meta.Size, meta.Palette.Count, fill: false);
            return true;
        });
    }

    /// <summary>Header and metadata only; the cell block is not touched, so listing many worlds stays cheap.</summary>
    public static WorldSummary ReadSummary(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var meta = Guard(() => ReadMetadata(stream, ShipCells.Skip));
        return new WorldSummary(meta.Name, meta.SavedAt, meta.Itemset, stream is FileStream file ? file.Name : "") { Creative = meta.Creative };
    }

    /// <summary>Turns every way a hostile file can break the decoders into one exception type callers can catch.</summary>
    static T Guard<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (EndOfStreamException e)
        {
            throw new WorldSaveException("World save is truncated.", e);
        }
        catch (InvalidDataException e)
        {
            throw new WorldSaveException("World save is damaged: the compressed cell data is corrupt.", e);
        }
        catch (JsonException e)
        {
            throw new WorldSaveException($"World save is damaged: the metadata is not valid JSON ({e.Message}).", e);
        }
        catch (InvalidOperationException e)
        {
            // System.Text.Json reports some malformed UTF-8 this way rather than as JsonException.
            throw new WorldSaveException("World save is damaged: the metadata is not valid UTF-8 JSON.", e);
        }
    }

    static WorldSaveException Damaged(string detail) => new($"World save is damaged: {detail}.");

    // ---- metadata ----

    /// <summary>What <see cref="ReadMetadata"/> does with the ships' cells, which live in the metadata.</summary>
    enum ShipCells
    {
        /// <summary>Not decoded; the ships come back with empty cells (world lists).</summary>
        Skip,
        /// <summary>Decoded and checked like the world's, without allocating the grids.</summary>
        Verify,
        /// <summary>Decoded into the snapshot.</summary>
        Fill,
    }

    /// <summary>Returns the snapshot with empty <see cref="WorldSnapshot.Cells"/>; the caller fills them in.</summary>
    static WorldSnapshot ReadMetadata(Stream stream, ShipCells shipCells)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        stream.ReadExactly(header[..4]);
        if (!header[..4].SequenceEqual(Magic))
            throw new WorldSaveException("Not an Open Corneroids world save (wrong file signature).");
        stream.ReadExactly(header[4..]);

        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        if (version > CurrentVersion)
            throw new WorldSaveException($"World save is format version {version}, but this build reads up to version {CurrentVersion}. Update the game to load it.");
        if (version == 0) throw Damaged("format version 0 does not exist");

        var length = BinaryPrimitives.ReadInt32LittleEndian(header[6..]);
        if (length < 0 || length > MaxMetadataBytes)
            throw Damaged($"metadata length {length} is outside 0..{MaxMetadataBytes}");
        var json = new byte[length];
        stream.ReadExactly(json);

        var dto = JsonSerializer.Deserialize<MetadataDto>(json, Json) ?? throw Damaged("the metadata is null");
        var (snapshot, encodedShipCells) = dto.ToSnapshot();
        if (MetadataProblem(snapshot, checkShipCells: false) is { } problem) throw Damaged(problem);
        if (shipCells == ShipCells.Skip || snapshot.Ships.Count == 0) return snapshot;

        var ships = new List<ShipSnapshot>(snapshot.Ships.Count);
        for (int i = 0; i < snapshot.Ships.Count; i++)
        {
            var ship = snapshot.Ships[i];
            byte[] block;
            try
            {
                block = Convert.FromBase64String(encodedShipCells[i]);
            }
            catch (FormatException e)
            {
                throw new WorldSaveException($"World save is damaged: the cells of ship {i} are not valid base64.", e);
            }
            try
            {
                var cells = ReadCells(new MemoryStream(block, writable: false), ship.Size, ship.Palette.Count, shipCells == ShipCells.Fill);
                ships.Add(ship with { Cells = cells });
            }
            catch (WorldSaveException e)
            {
                // The same checks as the world's cells; the message says which ship.
                const string prefix = "World save is damaged: ";
                var detail = e.Message.StartsWith(prefix, StringComparison.Ordinal) ? e.Message[prefix.Length..] : e.Message;
                throw new WorldSaveException($"{prefix}ship {i}: {detail}", e);
            }
        }
        return snapshot with { Ships = ships };
    }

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

    // ---- cells ----

    static MemoryStream CompressCells(ushort[] cells)
    {
        var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            var buffer = new byte[64 * 1024];
            int used = 0;
            for (int start = 0; start < cells.Length;)
            {
                var value = cells[start];
                int end = start + 1;
                while (end < cells.Length && cells[end] == value) end++;

                if (used > buffer.Length - MaxRunBytes) { zlib.Write(buffer, 0, used); used = 0; }
                BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(used), value);
                used += 2;
                for (uint run = (uint)(end - start); ; run >>= 7)
                {
                    if (run < 0x80) { buffer[used++] = (byte)run; break; }
                    buffer[used++] = (byte)(run | 0x80);
                }
                start = end;
            }
            zlib.Write(buffer, 0, used);
        }
        return output;
    }

    /// <summary>
    /// Inflates the cells twice: once to validate every run and the checksum, then into the array. A file can declare
    /// Size 1024 in a few hundred bytes, so allocating the 2 GiB grid before the data has proven itself would let any
    /// garbage file cost that much memory. Inflating is cheap next to that, and real cell blocks are small.
    /// </summary>
    /// <param name="fill">False only validates (see <see cref="Verify"/>) and returns an empty array.</param>
    static ushort[] ReadCells(Stream stream, int size, int paletteCount, bool fill = true)
    {
        var block = ReadCellBlock(stream);
        if (block.Count < ZlibHeaderBytes) throw Damaged("the cell data is missing");
        int cmf = block[0], flg = block[1];
        if ((cmf & 0x0F) != 8 || cmf >> 4 > 7 || (cmf << 8 | flg) % 31 != 0)
            throw Damaged("the cell data is not a zlib stream");
        if ((flg & 0x20) != 0) throw Damaged("the cell data asks for a zlib preset dictionary, which this format never uses");

        long count = (long)size * size * size;
        DecodeRuns(block, count, paletteCount, cells: null);
        if (!fill) return [];
        var cells = AllocateCells(count, size);
        DecodeRuns(block, count, paletteCount, cells);
        return cells;
    }

    /// <summary>Everything left in the stream, growing with the bytes actually present rather than a declared length.</summary>
    static ArraySegment<byte> ReadCellBlock(Stream stream)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        for (int read; (read = stream.Read(chunk)) > 0;)
        {
            if (buffer.Length + read > MaxCellBytes) throw Damaged($"the cell data is over the {MaxCellBytes} byte limit");
            buffer.Write(chunk, 0, read);
        }
        return new ArraySegment<byte>(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Validates the runs and the zlib trailer, filling <paramref name="cells"/> when it is given.</summary>
    static void DecodeRuns(ArraySegment<byte> block, long count, int paletteCount, ushort[]? cells)
    {
        var body = new TailStream(block[ZlibHeaderBytes..]);
        using var inflater = new DeflateStream(body, CompressionMode.Decompress);
        var input = new ByteReader(inflater);
        try
        {
            long filled = 0;
            while (filled < count)
            {
                int low = input.Next(), high = input.Next();
                if (high < 0) throw Damaged($"the cell data ends after {filled} of {count} cells");
                int value = low | high << 8;
                if (value >= paletteCount)
                    throw Damaged($"cell {filled} uses palette index {value}, but the palette has {paletteCount} entries");

                var run = input.NextVarint();
                if (run == 0) throw Damaged($"zero-length cell run at cell {filled}");
                if (run > count - filled) throw Damaged($"cell runs cover more than the {count} cells of the world");
                cells?.AsSpan((int)filled, (int)run).Fill((ushort)value);
                filled += run;
            }
            if (input.Next() >= 0) throw Damaged("extra data after the last cell run");
        }
        catch (IOException e)
        {
            // The input is in memory, so this is the inflater rejecting the data (ZLibException is an IOException).
            throw new WorldSaveException("World save is damaged: the compressed cell data is corrupt.", e);
        }

        // The inflater stops asking for input only once the deflate data is complete, so exactly the trailer must be
        // left: less means a cut-off or never-finished stream, more means junk after it.
        if (body.Remaining < ZlibTrailerBytes) throw Damaged("the compressed cell data is incomplete");
        if (body.Remaining > ZlibTrailerBytes) throw Damaged("unexpected bytes after the compressed cells");
        if (cells is null && BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(block.Count - ZlibTrailerBytes)) != input.Adler32)
            throw Damaged("the cell data fails its zlib checksum");
    }

    static ushort[] AllocateCells(long count, int size)
    {
        try
        {
            return new ushort[count];
        }
        catch (OutOfMemoryException e)
        {
            throw new WorldSaveException($"Not enough memory to load a world of size {size}.", e);
        }
    }

    /// <summary>Buffered byte access over the inflater, plus the Adler-32 of everything it produced.</summary>
    /// <remarks>Per-byte reads on <see cref="DeflateStream"/> are slow.</remarks>
    sealed class ByteReader(Stream source)
    {
        const uint AdlerModulus = 65521;
        /// <summary>Most bytes that can be summed before the 32-bit sums must be reduced (zlib calls it NMAX).</summary>
        const int AdlerBlock = 5552;

        readonly byte[] _buffer = new byte[64 * 1024];
        int _position, _count;
        uint _a = 1, _b;

        public uint Adler32 => _b << 16 | _a;

        /// <summary>The next byte, or -1 at the end of the data.</summary>
        public int Next()
        {
            if (_position == _count)
            {
                _count = source.Read(_buffer, 0, _buffer.Length);
                _position = 0;
                if (_count == 0) return -1;
                AddToChecksum(_buffer.AsSpan(0, _count));
            }
            return _buffer[_position++];
        }

        /// <summary>Unsigned LEB128, at most 5 bytes / 32 bits.</summary>
        public uint NextVarint()
        {
            uint value = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                int b = Next();
                if (b < 0) throw Damaged("the cell data ends inside a run length");
                if (shift == 28 && b > 0x0F) throw Damaged("a run length does not fit in 32 bits");
                value |= (uint)(b & 0x7F) << shift;
                if (b < 0x80) return value;
            }
            throw Damaged("a run length does not fit in 32 bits");
        }

        void AddToChecksum(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var part = data[..Math.Min(data.Length, AdlerBlock)];
                foreach (var b in part) { _a += b; _b += _a; }
                _a %= AdlerModulus;
                _b %= AdlerModulus;
                data = data[part.Length..];
            }
        }
    }

    /// <summary>
    /// Feeds the deflate data to the inflater so that <see cref="Remaining"/> afterwards says exactly what it left unread.
    /// </summary>
    /// <remarks>
    /// The inflater reads ahead and silently drops whatever follows the end of the deflate data. Handing out the last
    /// <see cref="Tail"/> bytes one at a time means it never holds bytes past that end, so a finished stream leaves
    /// exactly its 4-byte trailer unread; junk after it either was never requested or kept the tail from being reached.
    /// </remarks>
    sealed class TailStream(ArraySegment<byte> data) : Stream
    {
        const int Tail = 64;
        int _position;

        public int Remaining => data.Count - _position;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (Remaining == 0 || buffer.IsEmpty) return 0;
            int take = Remaining > Tail ? Math.Min(buffer.Length, Remaining - Tail) : 1;
            data.AsSpan(_position, take).CopyTo(buffer);
            _position += take;
            return take;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- JSON shape ----
    // DTOs rather than the public records: the file format must not change when a record gains a member, and every
    // field is nullable so a missing one is reported by name instead of silently defaulting to zero.

    sealed class MetadataDto
    {
        public string? Name { get; set; }
        public DateTimeOffset? SavedAt { get; set; }
        public BindingDto? Itemset { get; set; }
        public int? Seed { get; set; }
        public int? Size { get; set; }
        public int[]? Palette { get; set; }
        public PlayerDto? Player { get; set; }
        public StackDto?[]? Inventory { get; set; }
        // Added after version 1 shipped. Optional, so older files (which lack them) still read; a missing value means
        // survival and no texture packs, which is what those files were.
        public bool? Creative { get; set; }
        public string?[]? TexturePacks { get; set; }
        // Added later still, optional for the same reason: a file without it has no objects.
        public ObjectDto?[]? Objects { get; set; }
        // And ships, the same way: a file without them has none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ShipDto?[]? Ships { get; set; }
        // And the suit: a file without it starts a fresh one.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SuitDto? Suit { get; set; }
        // And turned grid blocks, each [x, y, z, orientation]; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Turned { get; set; }
        // And console bindings; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleDto?[]? Consoles { get; set; }
        // And chests holding something; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContainerDto?[]? Containers { get; set; }
        // And beacons; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BeaconDto?[]? Beacons { get; set; }
        // And game rules that differ from the defaults, name → value text; left out when all are defaults.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string?>? Rules { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CheatsUsed { get; set; }

        public static MetadataDto From(WorldSnapshot s) => new()
        {
            Name = s.Name,
            SavedAt = s.SavedAt,
            Itemset = new() { Key = s.Itemset.Key, Name = s.Itemset.Name, PackId = s.Itemset.PackId, Fingerprint = s.Itemset.Fingerprint },
            Seed = s.Seed,
            Size = s.Size,
            Palette = [.. s.Palette],
            Player = new()
            {
                Position = [s.Player.Position.X, s.Player.Position.Y, s.Player.Position.Z],
                Velocity = [s.Player.Velocity.X, s.Player.Velocity.Y, s.Player.Velocity.Z],
                Pitch = s.Player.Pitch,
                Yaw = s.Player.Yaw,
                Drift = s.Player.Drift == Vector3.Zero ? null : [s.Player.Drift.X, s.Player.Drift.Y, s.Player.Drift.Z],
                Roll = s.Player.Roll == 0 ? null : s.Player.Roll,
            },
            Inventory = [.. s.Inventory.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
            Creative = s.Creative,
            TexturePacks = [.. s.TexturePacks],
            Objects = [.. s.Objects.Select(ObjectDto.From)],
            // Left out when there are none, so a world without ships is written exactly as older builds wrote it.
            Ships = s.Ships.Count == 0 ? null : [.. s.Ships.Select(ShipDto.From)],
            Suit = s.Suit is null ? null : SuitDto.From(s.Suit),
            Turned = TurnedDto(s.Turned),
            Consoles = ConsolesDto(s.Consoles),
            Containers = ContainersDto(s.Containers),
            Beacons = s.Beacons.Count == 0 ? null : [.. s.Beacons.Select(BeaconDto.From)],
            Rules = s.Rules.Count == 0 ? null : s.Rules.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal),
            CheatsUsed = s.CheatsUsed ? true : null,
        };

        public static int[]?[]? TurnedDto(IReadOnlyList<TurnedCell> turned) =>
            turned.Count == 0 ? null : [.. turned.Select(t => new[] { t.Cell.X, t.Cell.Y, t.Cell.Z, t.Orientation })];

        public static List<TurnedCell> TurnedCells(int[]?[]? turned, string field) =>
            [.. (turned ?? []).Select((t, i) => t is [var x, var y, var z, var o]
                ? new TurnedCell(new Int3(x, y, z), o)
                : throw Damaged($"metadata field '{field}[{i}]' is not four integers"))];

        public static ConsoleDto?[]? ConsolesDto(IReadOnlyList<SavedConsole> consoles) =>
            consoles.Count == 0 ? null : [.. consoles.Select(ConsoleDto.From)];

        public static List<SavedConsole> SavedConsoles(ConsoleDto?[]? consoles, string field) =>
            [.. (consoles ?? []).Select((c, i) => c is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new SavedConsole(
                    Int3Cell(c.Cell, $"{field}[{i}].cell"),
                    [.. (c.Groups ?? []).Select((g, j) => g is null
                        ? throw Damaged($"metadata field '{field}[{i}].groups[{j}]' is null")
                        : new SavedConsoleGroup(
                            g.Index ?? throw Missing($"{field}[{i}].groups[{j}].index"),
                            g.Key ?? throw Missing($"{field}[{i}].groups[{j}].key"),
                            [.. (g.Targets ?? []).Select((t, k) => Int3Cell(t, $"{field}[{i}].groups[{j}].targets[{k}]"))]))],
                    c.Camera is null ? null : Int3Cell(c.Camera, $"{field}[{i}].camera")))];

        public static ContainerDto?[]? ContainersDto(IReadOnlyList<SavedContainer> containers) =>
            containers.Count == 0 ? null : [.. containers.Select(ContainerDto.From)];

        public static List<SavedContainer> SavedContainers(ContainerDto?[]? containers, string field)
        {
            if (containers is { Length: > MaxContainers })
                throw Damaged($"metadata field '{field}' has {containers.Length} chests, over the {MaxContainers} limit");
            return [.. (containers ?? []).Select((c, i) => c is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new SavedContainer(Int3Cell(c.Cell, $"{field}[{i}].cell"), ContainerSlots(c.Slots, $"{field}[{i}].slots")))];
        }

        static List<ItemStack?> ContainerSlots(StackDto?[]? slots, string field)
        {
            if (slots is null) throw Missing(field);
            if (slots.Length > MaxContainerSlots)
                throw Damaged($"metadata field '{field}' has {slots.Length} slots, over the {MaxContainerSlots} limit");
            return [.. slots.Select((slot, j) => slot is null ? null : new ItemStack(
                slot.ItemId ?? throw Missing($"{field}[{j}].itemId"),
                slot.Quantity ?? throw Missing($"{field}[{j}].quantity")))];
        }

        public static List<Beacon> SavedBeacons(BeaconDto?[]? beacons, string field)
        {
            if (beacons is { Length: > MaxBeacons })
                throw Damaged($"metadata field '{field}' has {beacons.Length} beacons, over the {MaxBeacons} limit");
            return [.. (beacons ?? []).Select((b, i) => b is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new Beacon(Vector(b.Position, $"{field}[{i}].position"), b.Message ?? throw Missing($"{field}[{i}].message")))];
        }

        public static Int3 Int3Cell(int[]? xyz, string field) =>
            xyz is [var x, var y, var z] ? new Int3(x, y, z) : throw Damaged($"metadata field '{field}' is not three integers");

        /// <summary>The snapshot without any cells (the world's and the ships' are decoded separately), plus each ship's
        /// still encoded cells, in ship order.</summary>
        public (WorldSnapshot Snapshot, string[] ShipCells) ToSnapshot()
        {
            var itemset = Itemset ?? throw Missing("itemset");
            var player = Player ?? throw Missing("player");
            var ships = Ships ?? [];
            var snapshot = new WorldSnapshot(
                Name ?? throw Missing("name"),
                SavedAt ?? throw Missing("savedAt"),
                new ItemsetBinding(
                    itemset.Key ?? throw Missing("itemset.key"),
                    itemset.Name ?? throw Missing("itemset.name"),
                    itemset.PackId ?? throw Missing("itemset.packId"),
                    itemset.Fingerprint ?? throw Missing("itemset.fingerprint")),
                Seed ?? throw Missing("seed"),
                Size ?? throw Missing("size"),
                Palette ?? throw Missing("palette"),
                [],
                new PlayerState(
                    Vector(player.Position, "player.position"),
                    Vector(player.Velocity, "player.velocity"),
                    player.Pitch ?? throw Missing("player.pitch"),
                    player.Yaw ?? throw Missing("player.yaw"))
                {
                    Drift = player.Drift is null ? Vector3.Zero : Vector(player.Drift, "player.drift"),
                    Roll = player.Roll ?? 0,
                },
                [.. (Inventory ?? throw Missing("inventory")).Select((slot, i) => slot is null ? null : new ItemStack(
                    slot.ItemId ?? throw Missing($"inventory[{i}].itemId"),
                    slot.Quantity ?? throw Missing($"inventory[{i}].quantity")))])
            {
                Creative = Creative ?? false,
                TexturePacks = [.. (TexturePacks ?? []).Select((id, i) => id ?? throw Damaged($"metadata field 'texturePacks[{i}]' is null"))],
                Objects = PlacedObjects(Objects, "objects"),
                Ships = [.. ships.Select((ship, i) => ship is null ? throw Damaged($"metadata field 'ships[{i}]' is null") : ship.ToSnapshot(i))],
                Suit = Suit?.ToState(),
                Turned = TurnedCells(Turned, "turned"),
                Consoles = SavedConsoles(Consoles, "consoles"),
                Containers = SavedContainers(Containers, "containers"),
                Beacons = SavedBeacons(Beacons, "beacons"),
                Rules = (Rules ?? []).ToDictionary(
                    p => p.Key,
                    p => p.Value ?? throw Damaged($"metadata field 'rules.{p.Key}' is null"),
                    StringComparer.Ordinal),
                CheatsUsed = CheatsUsed ?? false,
            };
            return (snapshot, [.. ships.Select((ship, i) => ship!.Cells ?? throw Missing($"ships[{i}].cells"))]);
        }

        public static List<PlacedObject> PlacedObjects(ObjectDto?[]? objects, string field) =>
            [.. (objects ?? []).Select((o, i) => o is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new PlacedObject(
                    o.BlockId ?? throw Missing($"{field}[{i}].blockId"),
                    o.Origin is [var x, var y, var z] ? new Int3(x, y, z) : throw Damaged($"metadata field '{field}[{i}].origin' is not three integers"),
                    o.Orientation ?? throw Missing($"{field}[{i}].orientation"),
                    o.Open ?? 0))];

        public static Vector3 Vector(float[]? xyz, string field) =>
            xyz is [var x, var y, var z] ? new Vector3(x, y, z) : throw Damaged($"metadata field '{field}' is not three numbers");

        public static WorldSaveException Missing(string field) => Damaged($"metadata field '{field}' is missing");
    }

    /// <remarks>
    /// <c>cells</c> holds the ship's grid in exactly the encoding of the world's cell block (zlib over runs, see the class
    /// summary) as base64, so the same decoder and the same checks apply. Ships are small next to the world, and keeping
    /// them in the metadata leaves the container layout as it was. Velocities may be left out (at rest).
    /// </remarks>
    sealed class ShipDto
    {
        public float[]? Position { get; set; }
        /// <summary>x, y, z, w.</summary>
        public float[]? Rotation { get; set; }
        public float[]? LinearVelocity { get; set; }
        public float[]? AngularVelocity { get; set; }
        public int? Size { get; set; }
        public int[]? Palette { get; set; }
        public string? Cells { get; set; }
        public ObjectDto?[]? Objects { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Turned { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleDto?[]? Consoles { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContainerDto?[]? Containers { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsAsteroid { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }

        public static ShipDto From(ShipSnapshot ship)
        {
            using var cells = CompressCells(ship.Cells);
            return new()
            {
                Position = [ship.Position.X, ship.Position.Y, ship.Position.Z],
                Rotation = [ship.Rotation.X, ship.Rotation.Y, ship.Rotation.Z, ship.Rotation.W],
                LinearVelocity = [ship.LinearVelocity.X, ship.LinearVelocity.Y, ship.LinearVelocity.Z],
                AngularVelocity = [ship.AngularVelocity.X, ship.AngularVelocity.Y, ship.AngularVelocity.Z],
                Size = ship.Size,
                Palette = [.. ship.Palette],
                Cells = Convert.ToBase64String(cells.GetBuffer(), 0, (int)cells.Length),
                Objects = [.. ship.Objects.Select(ObjectDto.From)],
                Turned = MetadataDto.TurnedDto(ship.Turned),
                Consoles = MetadataDto.ConsolesDto(ship.Consoles),
                Containers = MetadataDto.ContainersDto(ship.Containers),
                IsAsteroid = ship.IsAsteroid,
                Name = ship.Name,
            };
        }

        /// <summary>Without cells; see <see cref="MetadataDto.ToSnapshot"/>.</summary>
        public ShipSnapshot ToSnapshot(int index)
        {
            string field = $"ships[{index}]";
            return new ShipSnapshot(
                MetadataDto.Vector(Position, $"{field}.position"),
                Rotation is [var x, var y, var z, var w] ? new Quaternion(x, y, z, w) : throw Damaged($"metadata field '{field}.rotation' is not four numbers"),
                LinearVelocity is null ? Vector3.Zero : MetadataDto.Vector(LinearVelocity, $"{field}.linearVelocity"),
                AngularVelocity is null ? Vector3.Zero : MetadataDto.Vector(AngularVelocity, $"{field}.angularVelocity"),
                Size ?? throw MetadataDto.Missing($"{field}.size"),
                Palette ?? throw MetadataDto.Missing($"{field}.palette"),
                [])
            {
                Objects = MetadataDto.PlacedObjects(Objects, $"{field}.objects"),
                Turned = MetadataDto.TurnedCells(Turned, $"{field}.turned"),
                Consoles = MetadataDto.SavedConsoles(Consoles, $"{field}.consoles"),
                Containers = MetadataDto.SavedContainers(Containers, $"{field}.containers"),
                IsAsteroid = IsAsteroid,
                Name = Name,
            };
        }
    }

    sealed class ConsoleDto
    {
        public int[]? Cell { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleGroupDto?[]? Groups { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]? Camera { get; set; }

        public static ConsoleDto From(SavedConsole c) => new()
        {
            Cell = [c.Cell.X, c.Cell.Y, c.Cell.Z],
            Groups = c.Groups.Count == 0 ? null : [.. c.Groups.Select(ConsoleGroupDto.From)],
            Camera = c.Camera is { } cam ? [cam.X, cam.Y, cam.Z] : null,
        };
    }

    /// <remarks>A chest's slots in its row-by-row order; null is an empty slot.</remarks>
    sealed class ContainerDto
    {
        public int[]? Cell { get; set; }
        public StackDto?[]? Slots { get; set; }

        public static ContainerDto From(SavedContainer c) => new()
        {
            Cell = [c.Cell.X, c.Cell.Y, c.Cell.Z],
            Slots = [.. c.Slots.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
        };
    }

    /// <remarks>A beacon's world position and name.</remarks>
    sealed class BeaconDto
    {
        public float[]? Position { get; set; }
        public string? Message { get; set; }

        public static BeaconDto From(Beacon b) => new()
        {
            Position = [b.Position.X, b.Position.Y, b.Position.Z],
            Message = b.Message,
        };
    }

    sealed class ConsoleGroupDto
    {
        public int? Index { get; set; }
        public string? Key { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Targets { get; set; }

        public static ConsoleGroupDto From(SavedConsoleGroup g) => new()
        {
            Index = g.Index,
            Key = g.Key,
            Targets = g.Targets.Count == 0 ? null : [.. g.Targets.Select(t => new[] { t.X, t.Y, t.Z })],
        };
    }

    sealed class BindingDto
    {
        public string? Key { get; set; }
        public string? Name { get; set; }
        public string? PackId { get; set; }
        public string? Fingerprint { get; set; }
    }

    sealed class PlayerDto
    {
        public float[]? Position { get; set; }
        public float[]? Velocity { get; set; }
        public float? Pitch { get; set; }
        public float? Yaw { get; set; }
        // Added with ships; optional (zero when missing) and left out when zero.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float[]? Drift { get; set; }
        // Added with free turning; optional (0 when missing) and left out when 0.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? Roll { get; set; }
    }

    /// <remarks><c>open</c> may be left out; it is 0 for anything that isn't a door.</remarks>
    sealed class ObjectDto
    {
        public int? BlockId { get; set; }
        public int[]? Origin { get; set; }
        public int? Orientation { get; set; }
        public float? Open { get; set; }

        public static ObjectDto From(PlacedObject o) => new()
        {
            BlockId = o.BlockId,
            Origin = [o.Origin.X, o.Origin.Y, o.Origin.Z],
            Orientation = o.Orientation,
            Open = o.Open,
        };
    }

    sealed class SuitDto
    {
        public double? Health { get; set; }
        public double? Power { get; set; }
        public StackDto?[]? Equipment { get; set; }
        public BuffDto?[]? Buffs { get; set; }

        public static SuitDto From(SuitState s) => new()
        {
            Health = s.Health,
            Power = s.Power,
            Equipment = [.. s.Equipment.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
            Buffs = [.. s.Buffs.Select(b => new BuffDto
            {
                ItemId = b.ItemId, SecondsLeft = b.SecondsLeft, Armor = b.Armor, Power = b.Power, Health = b.Health == 0 ? null : b.Health,
            })],
        };

        public SuitState ToState() => new(
            Health ?? throw MetadataDto.Missing("suit.health"),
            Power ?? throw MetadataDto.Missing("suit.power"),
            [.. (Equipment ?? []).Select((slot, i) => slot is null ? null : new ItemStack(
                slot.ItemId ?? throw MetadataDto.Missing($"suit.equipment[{i}].itemId"),
                slot.Quantity ?? throw MetadataDto.Missing($"suit.equipment[{i}].quantity")))],
            [.. (Buffs ?? []).Select((b, i) => b is null ? throw Damaged($"metadata field 'suit.buffs[{i}]' is null") : new SuitBuff(
                b.ItemId ?? throw MetadataDto.Missing($"suit.buffs[{i}].itemId"),
                b.SecondsLeft ?? throw MetadataDto.Missing($"suit.buffs[{i}].secondsLeft"),
                b.Armor ?? 0, b.Power ?? 0) { Health = b.Health ?? 0 })]);
    }

    sealed class BuffDto
    {
        public int? ItemId { get; set; }
        public double? SecondsLeft { get; set; }
        public int? Armor { get; set; }
        public int? Power { get; set; }
        // Added later: a timed consumable's bonus to maximum health. Left out when 0, so older files read the same.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Health { get; set; }
    }

    sealed class StackDto
    {
        public int? ItemId { get; set; }
        public int? Quantity { get; set; }
    }
}
