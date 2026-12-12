using System.Buffers.Binary;
using System.Text.Json;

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
public static partial class WorldSaveFormat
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
}
