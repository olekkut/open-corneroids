using OpenCorneroids.Simulation.Persistence.Nbt;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

/// <summary>
/// Bidirectional import and export bridge for Spacebox structure files (.sbs).
/// Serializes to and deserializes from GZIP-compressed binary Named Binary Tag (NBT) compounds
/// mapping palettes, chunk grids, orientations, and control consoles into OpenCorneroids snapshots.
/// </summary>
public static partial class SpaceboxStructureBridge
{
    private const int MaxDimension = WorldSaveFormat.MaxShipSize;
    private const int MinDimension = 1;

    /// <summary>
    /// Deserializes a Spacebox .sbs structure stream into an OpenCorneroids <see cref="ShipSnapshot"/>.
    /// </summary>
    /// <param name="sbsStream">A binary stream containing GZIP-compressed (or raw) NBT data.</param>
    /// <param name="name">Default fallback name if missing in structure metadata.</param>
    public static ShipSnapshot Import(Stream sbsStream, string name = "Imported Structure")
    {
        ArgumentNullException.ThrowIfNull(sbsStream);

        NbtCompound root;
        try
        {
            root = NbtReader.ReadRoot(sbsStream);
        }
        catch (Exception ex) when (ex is not WorldSaveException)
        {
            throw new WorldSaveException($"Corrupt or invalid Spacebox structure NBT stream: {ex.Message}", ex);
        }

        int version = -1;
        if (root.TryGet<NbtInt>("format", out var formatTag))
        {
            version = formatTag.Value;
        }
        else if (root.TryGet<NbtInt>("Version", out var versionTag))
        {
            version = versionTag.Value;
        }

        if (version != 1)
        {
            throw new WorldSaveException("Invalid Spacebox structure: missing or unsupported 'Version' tag (expected Version 1).");
        }

        // Branch 1: Native Spacebox Chunked Structure (format with entity.chunks)
        if (root.GetCompound("entity") is { } entityCompound && entityCompound.GetList("chunks") is { } chunksList)
        {
            return ImportChunkedEntity(root, chunksList, name);
        }

        // Branch 2: Flat Structure format
        return ImportFlatStructure(root, name);
    }

    /// <summary>
    /// Serializes an OpenCorneroids <see cref="ShipSnapshot"/> into a Spacebox .sbs GZIP-compressed NBT structure.
    /// Computes the tight bounding box of solid voxels and normalizes coordinates.
    /// </summary>
    /// <param name="ship">The ship snapshot to export.</param>
    /// <param name="destinationStream">Target stream to write GZIP NBT bytes to.</param>
    /// <param name="author">Creator name written to the Author metadata tag.</param>
    public static void Export(ShipSnapshot ship, Stream destinationStream, string author = "OpenCorneroids")
    {
        ArgumentNullException.ThrowIfNull(ship);
        ArgumentNullException.ThrowIfNull(destinationStream);

        ExportStructure(ship, destinationStream, author);
    }

    private static string ExtractBlockNameFromPaletteTag(NbtTag tag)
    {
        if (tag is NbtCompound comp)
        {
            return comp.GetString("Name", string.Empty);
        }
        if (tag is NbtString str)
        {
            return str.Value;
        }
        return string.Empty;
    }

    private static bool InGrid(Int3 p, int size) =>
        p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < size && p.Y < size && p.Z < size;

    private static int GetIntFromTag(NbtTag tag)
    {
        return tag switch
        {
            NbtInt i => i.Value,
            NbtShort s => s.Value,
            NbtByte b => b.Value,
            NbtLong l => (int)l.Value,
            _ => throw new WorldSaveException($"Expected integer tag, got {tag.TagType}.")
        };
    }
}
