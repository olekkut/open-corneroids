using System.Numerics;
using OpenCorneroids.Simulation.Persistence.Nbt;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

public static partial class SpaceboxStructureBridge
{
    private static ShipSnapshot ImportFlatStructure(NbtCompound root, string name)
    {
        // 1. Dimensions
        var sizeList = root.GetList("Size");
        if (sizeList == null || sizeList.Count != 3)
        {
            throw new WorldSaveException("Invalid Spacebox structure: missing or invalid 'Size' tag (expected list of 3 integers).");
        }

        int sx = GetIntFromTag(sizeList[0]);
        int sy = GetIntFromTag(sizeList[1]);
        int sz = GetIntFromTag(sizeList[2]);

        if (sx < MinDimension || sy < MinDimension || sz < MinDimension)
        {
            throw new WorldSaveException($"Invalid structure dimensions [{sx}, {sy}, {sz}]: all dimensions must be positive integers.");
        }
        if (sx > MaxDimension || sy > MaxDimension || sz > MaxDimension)
        {
            throw new WorldSaveException($"Structure dimensions [{sx}, {sy}, {sz}] exceed maximum supported size of {MaxDimension}.");
        }

        int maxDim = Math.Max(sx, Math.Max(sy, sz));
        int S = 16;
        while (S < maxDim && S < 1024)
        {
            S *= 2;
        }
        if (S > MaxDimension)
        {
            throw new WorldSaveException($"Enclosing cubic size {S} exceeds maximum supported size of {MaxDimension}.");
        }

        // 2. Palette
        var paletteList = root.GetList("Palette");
        if (paletteList == null || paletteList.Count == 0)
        {
            throw new WorldSaveException("Invalid Spacebox structure: missing or empty 'Palette' tag.");
        }

        var shipPalette = new List<int> { WorldSnapshot.AirBlockId };
        var blockIdToShipPal = new Dictionary<int, ushort> { { WorldSnapshot.AirBlockId, 0 } };
        var sbsIdxToShipPal = new int[paletteList.Count];

        for (int i = 0; i < paletteList.Count; i++)
        {
            string blockName = ExtractBlockNameFromPaletteTag(paletteList[i]);
            int blockId = SpaceboxBlockMap.ResolveBlockNameToId(blockName);

            if (blockId == WorldSnapshot.AirBlockId)
            {
                sbsIdxToShipPal[i] = 0;
            }
            else
            {
                if (!blockIdToShipPal.TryGetValue(blockId, out ushort palIdx))
                {
                    palIdx = (ushort)shipPalette.Count;
                    shipPalette.Add(blockId);
                    blockIdToShipPal[blockId] = palIdx;
                }
                sbsIdxToShipPal[i] = palIdx;
            }
        }

        // 3. Blocks array
        int[] rawBlocks;
        if (root.TryGet<NbtIntArray>("Blocks", out var intArrayTag) && intArrayTag != null)
        {
            rawBlocks = intArrayTag.Value;
        }
        else if (root.TryGet<NbtByteArray>("Blocks", out var byteArrayTag) && byteArrayTag != null)
        {
            rawBlocks = new int[byteArrayTag.Value.Length];
            for (int i = 0; i < byteArrayTag.Value.Length; i++) rawBlocks[i] = byteArrayTag.Value[i];
        }
        else
        {
            throw new WorldSaveException("Invalid Spacebox structure: missing 'Blocks' tag.");
        }

        int expectedCellCount = sx * sy * sz;
        if (rawBlocks.Length != expectedCellCount)
        {
            throw new WorldSaveException($"Blocks array length {rawBlocks.Length} does not match dimensions {sx}x{sy}x{sz} ({expectedCellCount}).");
        }

        // 4. Orientations array
        byte[]? rawOrientations = null;
        if (root.TryGet<NbtByteArray>("Orientations", out var orientTag) && orientTag != null)
        {
            rawOrientations = orientTag.Value;
        }

        // 5. Stride accommodation
        bool useZMajor = DetectZMajorStride(root, rawBlocks, sx, sy, sz);

        // 6. Unpack cells and turned orientations
        var cells = new ushort[S * S * S];
        var turned = new List<TurnedCell>();

        for (int y = 0; y < sy; y++)
        {
            for (int z = 0; z < sz; z++)
            {
                for (int x = 0; x < sx; x++)
                {
                    int sbsIdx = useZMajor ? ((z * sy + y) * sx + x) : ((y * sz + z) * sx + x);
                    int sbsPalIndex = rawBlocks[sbsIdx];

                    ushort cellPalIdx = 0;
                    if (sbsPalIndex >= 0 && sbsPalIndex < sbsIdxToShipPal.Length)
                    {
                        cellPalIdx = (ushort)sbsIdxToShipPal[sbsPalIndex];
                    }

                    int cellIndex = WorldSnapshot.CellIndex(S, x, y, z);
                    cells[cellIndex] = cellPalIdx;

                    byte orientByte = 0;
                    if (rawOrientations != null && sbsIdx < rawOrientations.Length)
                    {
                        orientByte = rawOrientations[sbsIdx];
                    }

                    if (orientByte != 0)
                    {
                        int orientIndex = orientByte;
                        if (orientIndex >= 24)
                        {
                            orientIndex = CorneroidsOrientation.FromByte(orientByte);
                        }
                        if (orientIndex > 0 && orientIndex < 24)
                        {
                            turned.Add(new TurnedCell(new Int3(x, y, z), orientIndex));
                        }
                    }
                }
            }
        }

        // 7. Consoles
        var consoles = ReadFlatConsoles(root, S);

        string shipName = root.TryGet<NbtString>("Name", out var flatNameTag) && !string.IsNullOrWhiteSpace(flatNameTag.Value)
            ? flatNameTag.Value
            : name;

        return new ShipSnapshot(
            Position: Vector3.Zero,
            Rotation: Quaternion.Identity,
            LinearVelocity: Vector3.Zero,
            AngularVelocity: Vector3.Zero,
            Size: S,
            Palette: shipPalette,
            Cells: cells)
        {
            Turned = turned,
            Consoles = consoles,
            Name = shipName,
        };
    }

    private static bool DetectZMajorStride(NbtCompound root, int[] rawBlocks, int sx, int sy, int sz)
    {
        if (sy == sz || !root.Contains("Consoles"))
            return false;

        var consolesTag = root.GetList("Consoles");
        if (consolesTag == null)
            return false;

        foreach (var cTag in consolesTag.OfType<NbtCompound>())
        {
            var cellList = cTag.GetList("Cell");
            if (cellList == null || cellList.Count != 3) continue;

            int cx = GetIntFromTag(cellList[0]);
            int cy = GetIntFromTag(cellList[1]);
            int cz = GetIntFromTag(cellList[2]);
            if (cx >= 0 && cx < sx && cy >= 0 && cy < sy && cz >= 0 && cz < sz)
            {
                int idxY = (cy * sz + cz) * sx + cx;
                int idxZ = (cz * sy + cy) * sx + cx;
                if (idxY < rawBlocks.Length && idxZ < rawBlocks.Length && rawBlocks[idxY] == 0 && rawBlocks[idxZ] != 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static List<SavedConsole> ReadFlatConsoles(NbtCompound root, int size)
    {
        var consoles = new List<SavedConsole>();
        if (!root.Contains("Consoles"))
            return consoles;

        var consolesTag = root.GetList("Consoles");
        if (consolesTag == null)
            return consoles;

        foreach (var cTag in consolesTag.OfType<NbtCompound>())
        {
            var cellTag = cTag.GetList("Cell");
            if (cellTag == null || cellTag.Count != 3) continue;

            var consoleCell = new Int3(
                GetIntFromTag(cellTag[0]),
                GetIntFromTag(cellTag[1]),
                GetIntFromTag(cellTag[2]));
            if (!WorldSnapshot.InGrid(consoleCell, size)) continue;

            Int3? cameraCell = null;
            if (cTag.Contains("Camera"))
            {
                var camTag = cTag.GetList("Camera");
                if (camTag != null && camTag.Count == 3)
                {
                    var cam = new Int3(
                        GetIntFromTag(camTag[0]),
                        GetIntFromTag(camTag[1]),
                        GetIntFromTag(camTag[2]));
                    if (WorldSnapshot.InGrid(cam, size)) cameraCell = cam;
                }
            }

            var groups = new List<SavedConsoleGroup>();
            if (cTag.Contains("Groups"))
            {
                var groupsTag = cTag.GetList("Groups");
                if (groupsTag != null)
                {
                    foreach (var gTag in groupsTag.OfType<NbtCompound>())
                    {
                        int gIndex = gTag.GetInt("Index", 0);
                        if (gIndex < 0 || gIndex >= 10) continue;
                        string gKey = gTag.GetString("Key", "Space");
                        var targets = new List<Int3>();

                        if (gTag.Contains("Targets"))
                        {
                            var targetsTag = gTag.GetList("Targets");
                            if (targetsTag != null)
                            {
                                foreach (var tItem in targetsTag)
                                {
                                    if (tItem is NbtList tList && tList.Count == 3)
                                    {
                                        var t = new Int3(
                                            GetIntFromTag(tList[0]),
                                            GetIntFromTag(tList[1]),
                                            GetIntFromTag(tList[2]));
                                        if (WorldSnapshot.InGrid(t, size)) targets.Add(t);
                                    }
                                    else if (tItem is NbtIntArray tArr && tArr.Value.Length == 3)
                                    {
                                        var t = new Int3(tArr.Value[0], tArr.Value[1], tArr.Value[2]);
                                        if (WorldSnapshot.InGrid(t, size)) targets.Add(t);
                                    }
                                }
                            }
                        }

                        groups.Add(new SavedConsoleGroup(gIndex, gKey, targets));
                    }
                }
            }

            consoles.Add(new SavedConsole(consoleCell, groups, cameraCell));
        }

        return consoles;
    }

    private static ShipSnapshot ImportChunkedEntity(NbtCompound root, NbtList chunksList, string fallbackName)
    {
        string shipName = root.TryGet<NbtString>("name", out var nameTag) && !string.IsNullOrWhiteSpace(nameTag.Value)
            ? nameTag.Value
            : fallbackName;

        var placedBlocks = new List<(int wx, int wy, int wz, string name, byte orientation)>();
        var consoles = new List<SavedConsole>();

        foreach (var chunkTag in chunksList.OfType<NbtCompound>())
        {
            sbyte cx = (sbyte)chunkTag.GetByte("index_x");
            sbyte cy = (sbyte)chunkTag.GetByte("index_y");
            sbyte cz = (sbyte)chunkTag.GetByte("index_z");

            var blocks = chunkTag.GetByteArray("blocks");
            var paletteList = chunkTag.GetList("palette_blocks");
            if (blocks == null || paletteList == null) continue;
            if (blocks.Length > 32768)
                throw new WorldSaveException($"Chunk blocks array length {blocks.Length} exceeds maximum 32x32x32 chunk size (32768).");

            var paletteNames = new string[paletteList.Count];
            for (int i = 0; i < paletteList.Count; i++)
                paletteNames[i] = ExtractBlockNameFromPaletteTag(paletteList[i]);

            var directions = chunkTag.GetIntArray("directions");
            var rotations = chunkTag.GetIntArray("rotations");
            var orients = new Dictionary<int, byte>();
            if (directions != null)
            {
                var rotMap = new Dictionary<int, int>();
                if (rotations != null)
                {
                    for (int r = 0; r + 1 < rotations.Length; r += 2)
                        rotMap[rotations[r]] = rotations[r + 1];
                }
                for (int d = 0; d + 1 < directions.Length; d += 2)
                {
                    int flatIdx = directions[d];
                    int dir = directions[d + 1];
                    int rot = rotMap.TryGetValue(flatIdx, out var rVal) ? rVal : 0;
                    long rawOrient = (long)dir * 4 + rot;
                    orients[flatIdx] = (byte)(((rawOrient % 24) + 24) % 24);
                }
            }

            for (int idx = 0; idx < blocks.Length; idx++)
            {
                byte val = blocks[idx];
                if (val == 0 || val >= paletteNames.Length) continue;

                string blockName = paletteNames[val];
                if (SpaceboxBlockMap.IsChunkAirOrVoid(blockName))
                {
                    continue;
                }

                int lx = idx / 1024;
                int ly = (idx / 32) % 32;
                int lz = idx % 32;

                int wx = cx * 32 + lx;
                int wy = cy * 32 + ly;
                int wz = cz * 32 + lz;

                byte orientation = orients.TryGetValue(idx, out var o) ? o : (byte)0;
                placedBlocks.Add((wx, wy, wz, blockName, orientation));
            }
        }

        if (placedBlocks.Count == 0)
        {
            return new ShipSnapshot(
                Position: Vector3.Zero,
                Rotation: Quaternion.Identity,
                LinearVelocity: Vector3.Zero,
                AngularVelocity: Vector3.Zero,
                Size: 16,
                Palette: [WorldSnapshot.AirBlockId],
                Cells: new ushort[16 * 16 * 16]
            )
            {
                Objects = [],
                Turned = [],
                Consoles = [],
                Name = shipName,
            };
        }

        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var b in placedBlocks)
        {
            minX = Math.Min(minX, b.wx);
            minY = Math.Min(minY, b.wy);
            minZ = Math.Min(minZ, b.wz);
            maxX = Math.Max(maxX, b.wx);
            maxY = Math.Max(maxY, b.wy);
            maxZ = Math.Max(maxZ, b.wz);
        }

        long sx = (long)maxX - minX + 1;
        long sy = (long)maxY - minY + 1;
        long sz = (long)maxZ - minZ + 1;

        long maxDim = Math.Max(sx, Math.Max(sy, sz));
        if (maxDim > MaxDimension)
        {
            throw new WorldSaveException($"Structure dimensions [{sx}, {sy}, {sz}] exceed maximum supported size of {MaxDimension}.");
        }

        int S = 16;
        while (S < maxDim) S *= 2;

        var shipPalette = new List<int> { WorldSnapshot.AirBlockId };
        var blockIdToPalIdx = new Dictionary<int, ushort> { { WorldSnapshot.AirBlockId, 0 } };
        var cells = new ushort[S * S * S];
        var turnedList = new List<TurnedCell>();

        foreach (var b in placedBlocks)
        {
            int blockId = SpaceboxBlockMap.ResolveBlockNameToId(b.name);
            if (blockId == WorldSnapshot.AirBlockId) continue;

            if (!blockIdToPalIdx.TryGetValue(blockId, out ushort palIdx))
            {
                palIdx = (ushort)shipPalette.Count;
                shipPalette.Add(blockId);
                blockIdToPalIdx[blockId] = palIdx;
            }

            int lx = b.wx - minX;
            int ly = b.wy - minY;
            int lz = b.wz - minZ;

            if (lx >= 0 && lx < S && ly >= 0 && ly < S && lz >= 0 && lz < S)
            {
                int cellIndex = (lz * S + ly) * S + lx;
                cells[cellIndex] = palIdx;

                if (b.orientation > 0 && b.orientation < 24)
                {
                    turnedList.Add(new TurnedCell(new Int3(lx, ly, lz), b.orientation));
                }

                if (blockId == 23)
                {
                    consoles.Add(new SavedConsole(new Int3(lx, ly, lz), [], null));
                }
            }
        }

        return new ShipSnapshot(
            Position: Vector3.Zero,
            Rotation: Quaternion.Identity,
            LinearVelocity: Vector3.Zero,
            AngularVelocity: Vector3.Zero,
            Size: S,
            Palette: shipPalette,
            Cells: cells
        )
        {
            Objects = [],
            Turned = turnedList,
            Consoles = consoles,
            Name = shipName,
        };
    }
}
