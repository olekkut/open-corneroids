using System.IO.Compression;
using OpenCorneroids.Simulation.Persistence.Nbt;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

public static partial class SpaceboxStructureBridge
{
    private static void ExportStructure(ShipSnapshot ship, Stream destinationStream, string author)
    {
        // 1. Measure tight bounding box of non-air cells
        var (min, max) = MeasureNonAirBounds(ship);
        int sizeX = max.X - min.X + 1;
        int sizeY = max.Y - min.Y + 1;
        int sizeZ = max.Z - min.Z + 1;

        // 2. Build SBS Palette
        var (sbsPalette, blockIdToSbsIdx) = BuildSbsPalette(ship, min, max);

        // 3. Build Blocks and Orientations arrays
        var (blocks, orientations) = PackBlocksAndOrientations(ship, min, sizeX, sizeY, sizeZ, blockIdToSbsIdx);

        // 4. Build Root Compound
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.SetInt("format", 1);
        root.SetString("Name", string.IsNullOrWhiteSpace(ship.Name) ? "Ship" : ship.Name);
        root.SetString("Author", author ?? "OpenCorneroids");

        var sizeTag = new NbtList("Size", NbtTagType.Int)
        {
            new NbtInt(sizeX),
            new NbtInt(sizeY),
            new NbtInt(sizeZ)
        };
        root.Add(sizeTag);

        var paletteTag = new NbtList("Palette", NbtTagType.Compound);
        foreach (var blockName in sbsPalette)
        {
            var entry = new NbtCompound();
            entry.SetString("Name", blockName);
            paletteTag.Add(entry);
        }
        root.Add(paletteTag);

        root.SetIntArray("Blocks", blocks);
        root.SetByteArray("Orientations", orientations);

        // 5. Consoles
        if (ship.Consoles.Count > 0)
        {
            root.Add(BuildConsolesTag(ship.Consoles, min));
        }

        // 6. Serialize to GZip stream
        NbtWriter.WriteRootToGzip(destinationStream, root, string.Empty, CompressionLevel.Optimal);
    }

    private static (Int3 Min, Int3 Max) MeasureNonAirBounds(ShipSnapshot ship)
    {
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        bool hasNonAir = false;

        for (int z = 0; z < ship.Size; z++)
        {
            for (int y = 0; y < ship.Size; y++)
            {
                for (int x = 0; x < ship.Size; x++)
                {
                    ushort palIdx = ship.Cells[WorldSnapshot.CellIndex(ship.Size, x, y, z)];
                    int blockId = (palIdx < ship.Palette.Count) ? ship.Palette[palIdx] : WorldSnapshot.AirBlockId;
                    if (blockId != WorldSnapshot.AirBlockId)
                    {
                        hasNonAir = true;
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (z < minZ) minZ = z;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                        if (z > maxZ) maxZ = z;
                    }
                }
            }
        }

        if (!hasNonAir)
        {
            return (new Int3(0, 0, 0), new Int3(0, 0, 0));
        }

        return (new Int3(minX, minY, minZ), new Int3(maxX, maxY, maxZ));
    }

    private static (List<string> Palette, Dictionary<int, int> BlockIdToSbsIdx) BuildSbsPalette(
        ShipSnapshot ship,
        Int3 min,
        Int3 max)
    {
        var sbsPalette = new List<string> { "default:air" };
        var blockIdToSbsIdx = new Dictionary<int, int> { { WorldSnapshot.AirBlockId, 0 } };

        for (int z = min.Z; z <= max.Z; z++)
        {
            for (int y = min.Y; y <= max.Y; y++)
            {
                for (int x = min.X; x <= max.X; x++)
                {
                    ushort palIdx = ship.Cells[WorldSnapshot.CellIndex(ship.Size, x, y, z)];
                    int blockId = (palIdx < ship.Palette.Count) ? ship.Palette[palIdx] : WorldSnapshot.AirBlockId;
                    if (blockId != WorldSnapshot.AirBlockId && !blockIdToSbsIdx.ContainsKey(blockId))
                    {
                        int newIdx = sbsPalette.Count;
                        sbsPalette.Add(SpaceboxBlockMap.ResolveBlockIdToName(blockId));
                        blockIdToSbsIdx[blockId] = newIdx;
                    }
                }
            }
        }

        return (sbsPalette, blockIdToSbsIdx);
    }

    private static (int[] Blocks, byte[] Orientations) PackBlocksAndOrientations(
        ShipSnapshot ship,
        Int3 min,
        int sizeX,
        int sizeY,
        int sizeZ,
        Dictionary<int, int> blockIdToSbsIdx)
    {
        int totalCells = sizeX * sizeY * sizeZ;
        var blocks = new int[totalCells];
        var orientations = new byte[totalCells];

        var turnedMap = new Dictionary<Int3, byte>();
        foreach (var tc in ship.Turned)
        {
            turnedMap[tc.Cell] = (byte)tc.Orientation;
        }

        for (int y = 0; y < sizeY; y++)
        {
            for (int z = 0; z < sizeZ; z++)
            {
                for (int x = 0; x < sizeX; x++)
                {
                    int shipX = min.X + x;
                    int shipY = min.Y + y;
                    int shipZ = min.Z + z;
                    int sbsIndex = (y * sizeZ + z) * sizeX + x;

                    ushort palIdx = ship.Cells[WorldSnapshot.CellIndex(ship.Size, shipX, shipY, shipZ)];
                    int blockId = (palIdx < ship.Palette.Count) ? ship.Palette[palIdx] : WorldSnapshot.AirBlockId;
                    blocks[sbsIndex] = blockIdToSbsIdx.TryGetValue(blockId, out int sbsIdx) ? sbsIdx : 0;

                    if (turnedMap.TryGetValue(new Int3(shipX, shipY, shipZ), out byte orientByte))
                    {
                        orientations[sbsIndex] = orientByte;
                    }
                }
            }
        }

        return (blocks, orientations);
    }

    private static NbtList BuildConsolesTag(IReadOnlyList<SavedConsole> consoles, Int3 shift)
    {
        var consolesTag = new NbtList("Consoles", NbtTagType.Compound);

        foreach (var console in consoles)
        {
            var relCell = console.Cell - shift;
            var consoleCompound = new NbtCompound();

            var cellList = new NbtList("Cell", NbtTagType.Int)
            {
                new NbtInt(relCell.X),
                new NbtInt(relCell.Y),
                new NbtInt(relCell.Z)
            };
            consoleCompound.Add(cellList);

            var groupsList = new NbtList("Groups", NbtTagType.Compound);
            foreach (var g in console.Groups)
            {
                var groupCompound = new NbtCompound();
                groupCompound.SetInt("Index", g.Index);
                groupCompound.SetString("Key", g.Key ?? "Space");

                var targetsList = new NbtList("Targets", NbtTagType.List);
                foreach (var target in g.Targets)
                {
                    var relTarget = target - shift;
                    var targetCoords = new NbtList(NbtTagType.Int)
                    {
                        new NbtInt(relTarget.X),
                        new NbtInt(relTarget.Y),
                        new NbtInt(relTarget.Z)
                    };
                    targetsList.Add(targetCoords);
                }
                groupCompound.Add(targetsList);
                groupsList.Add(groupCompound);
            }
            consoleCompound.Add(groupsList);

            if (console.Camera.HasValue)
            {
                var relCam = console.Camera.Value - shift;
                var camList = new NbtList("Camera", NbtTagType.Int)
                {
                    new NbtInt(relCam.X),
                    new NbtInt(relCam.Y),
                    new NbtInt(relCam.Z)
                };
                consoleCompound.Add(camList);
            }

            consolesTag.Add(consoleCompound);
        }

        return consolesTag;
    }
}
