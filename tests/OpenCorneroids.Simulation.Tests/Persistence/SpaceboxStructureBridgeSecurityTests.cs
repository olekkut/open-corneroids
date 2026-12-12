using System.IO.Compression;
using System.Numerics;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Persistence.Nbt;
using OpenCorneroids.Simulation.Shapes;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Persistence;

/// <summary>
/// Adversarial security, corruption, fuzzing, and boundary test suite for
/// Spacebox structure bridge (.sbs) and pure C# BCL NBT parser.
/// Tests ensure robust failure modes, DoS/OOM resistance, and schema conformance.
/// Uses exclusively programmatic in-memory fixtures.
/// </summary>
public class SpaceboxStructureBridgeSecurityTests
{
    // =========================================================================
    // Category 1: Stream Corruption & Truncation
    // =========================================================================

    [Fact]
    public void Import_ZeroByteStream_ThrowsWorldSaveException()
    {
        using var stream = new MemoryStream([]);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
        Assert.Contains("Corrupt or invalid Spacebox structure NBT stream", ex.Message);
    }

    [Fact]
    public void Import_SingleByteStream_ThrowsWorldSaveException()
    {
        using var stream = new MemoryStream([0x1F]);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    [InlineData(1337)]
    [InlineData(99999)]
    public void Import_RandomJunkBytes_ThrowsWorldSaveException(int seed)
    {
        var random = new Random(seed);
        byte[] junk = new byte[128];
        random.NextBytes(junk);

        using var stream = new MemoryStream(junk);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedGzipHeader_TwoBytesOnly_ThrowsWorldSaveException()
    {
        // Only GZIP magic bytes [0x1F, 0x8B], missing compression method, flags, etc.
        using var stream = new MemoryStream([0x1F, 0x8B]);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedGzipHeader_ThreeBytesOnly_ThrowsWorldSaveException()
    {
        // GZIP magic + DEFLATE method (0x08), missing remaining 7 header bytes
        using var stream = new MemoryStream([0x1F, 0x8B, 0x08]);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_CorruptedGzipPayload_ThrowsWorldSaveException()
    {
        byte[] validSbs = CreateMinimalValidSbsGzip(1, 1, 1);
        Assert.True(validSbs.Length > 20);

        // Corrupt bytes in the middle of the compressed DEFLATE block
        byte[] corrupted = (byte[])validSbs.Clone();
        for (int i = 10; i < Math.Min(corrupted.Length - 8, 25); i++)
        {
            corrupted[i] ^= 0xFF;
        }

        using var stream = new MemoryStream(corrupted);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_CorruptedGzipCrc32Footer_ThrowsWorldSaveException()
    {
        byte[] validSbs = CreateMinimalValidSbsGzip(1, 1, 1);
        Assert.True(validSbs.Length >= 18);

        // The last 8 bytes of a GZIP stream are CRC32 (4 bytes) and ISIZE (4 bytes)
        byte[] corruptedFooter = (byte[])validSbs.Clone();
        corruptedFooter[^4] ^= 0xAA;
        corruptedFooter[^3] ^= 0x55;
        corruptedFooter[^2] ^= 0xCC;
        corruptedFooter[^1] ^= 0x33;

        using var stream = new MemoryStream(corruptedFooter);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedNbtPayload_RootNameCutOff_ThrowsWorldSaveException()
    {
        // Uncompressed root compound header (TAG_Compound = 10), string length = 10, but payload truncated
        byte[] truncated = [10, 0, 10, (byte)'H', (byte)'e', (byte)'l']; // only 3 of 10 chars
        using var stream = new MemoryStream(truncated);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedNbtPayload_TagNameCutOff_ThrowsWorldSaveException()
    {
        // Root compound header with tag type TAG_Int (3), name length = 8, but only 3 name bytes provided
        byte[] truncated =
        [
            10, 0, 0, // Root TAG_Compound("")
            3,        // TAG_Int
            0, 8,     // Name length = 8
            (byte)'V', (byte)'e', (byte)'r' // Only 3 of 8 bytes
        ];
        using var stream = new MemoryStream(truncated);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedNbtPayload_PayloadLengthCutOff_ThrowsWorldSaveException()
    {
        // Root compound with TAG_List (9), name "List" (4 bytes), item type TAG_Int (3), but count integer cut off after 2 bytes
        byte[] truncated =
        [
            10, 0, 0, // Root TAG_Compound("")
            9,        // TAG_List
            0, 4, (byte)'L', (byte)'i', (byte)'s', (byte)'t',
            3,        // ItemType = TAG_Int
            0, 0      // Only 2 of 4 bytes for count integer
        ];
        using var stream = new MemoryStream(truncated);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedNbtPayload_ArrayElementsCutOff_ThrowsWorldSaveException()
    {
        // Root compound with TAG_Int_Array (11), name "Arr" (3 bytes), length = 5 (20 payload bytes expected), but stream ends after 6 bytes
        byte[] truncated =
        [
            10, 0, 0, // Root TAG_Compound("")
            11,       // TAG_Int_Array
            0, 3, (byte)'A', (byte)'r', (byte)'r',
            0, 0, 0, 5, // Length = 5 ints (20 bytes)
            0, 0, 0, 1, // 1st int
            0, 0        // 2nd int cut off after 2 bytes
        ];
        using var stream = new MemoryStream(truncated);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(stream));
    }

    [Fact]
    public void Import_TruncatedNbtPayload_BlocksArrayCutOff_ThrowsWorldSaveException()
    {
        // Build valid root uncompressed, then truncate the stream in the middle of Blocks array
        using var ms = new MemoryStream();
        var root = CreateMinimalValidRootCompound(2, 2, 2);
        NbtWriter.WriteRoot(ms, root);
        byte[] fullBytes = ms.ToArray();

        // Truncate stream by 10 bytes from end
        byte[] cutBytes = fullBytes[..^10];
        using var truncatedStream = new MemoryStream(cutBytes);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(truncatedStream));
    }

    // =========================================================================
    // Category 2: Malformed NBT Schemas
    // =========================================================================

    [Fact]
    public void Import_MissingSizeTag_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Size", ex.Message);
    }

    [Fact]
    public void Import_MissingPaletteTag_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Palette", ex.Message);
    }

    [Fact]
    public void Import_EmptyPaletteTag_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(new NbtList("Palette", NbtTagType.Compound)); // Empty palette list
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Palette", ex.Message);
    }

    [Fact]
    public void Import_MissingBlocksTag_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Blocks", ex.Message);
    }

    [Fact]
    public void Import_MissingVersionTag_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        // Omit "Version" tag entirely
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Version", ex.Message);
    }

    [Fact]
    public void Import_VersionTagWrongType_String_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetString("Version", "1.0"); // TAG_String instead of TAG_Int
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Version", ex.Message);
    }

    [Fact]
    public void Import_UnsupportedVersionNumber_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 999); // Unsupported future version
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Version", ex.Message);
    }

    [Fact]
    public void Import_SizeTagWrongType_String_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.SetString("Size", "1x1x1"); // Wrong tag type: String instead of List
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Size", ex.Message);
    }

    [Fact]
    public void Import_SizeTagWrongType_ListOfStrings_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        var sizeList = new NbtList("Size", NbtTagType.String) { "1", "1", "1" };
        root.Add(sizeList);
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Expected integer tag", ex.Message);
    }

    [Fact]
    public void Import_SizeTagWrongCount_TwoElements_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 10, 20 }); // 2 elements instead of 3
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Size", ex.Message);
    }

    [Fact]
    public void Import_SizeTagWrongCount_FourElements_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 10, 20, 30, 40 }); // 4 elements instead of 3
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Size", ex.Message);
    }

    [Fact]
    public void Import_PaletteTagWrongType_IntArray_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.SetIntArray("Palette", [0, 11, 23]); // IntArray instead of List of Compounds
        root.SetIntArray("Blocks", [0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Palette", ex.Message);
    }

    [Fact]
    public void Import_BlocksTagWrongType_String_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetString("Blocks", "0,0,0"); // String instead of IntArray/ByteArray

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Blocks", ex.Message);
    }

    [Fact]
    public void Import_BlocksArrayShorterThanDimensions_ThrowsWorldSaveException()
    {
        // 2x2x2 = 8 cells, but Blocks array has only 4 elements
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 2, 2, 2 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", [0, 0, 0, 0]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Blocks array length", ex.Message);
    }

    [Fact]
    public void Import_BlocksArrayLongerThanDimensions_ThrowsWorldSaveException()
    {
        // 1x1x1 = 1 cell, but Blocks array has 10 elements
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 1, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", new int[10]);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Blocks array length", ex.Message);
    }

    // =========================================================================
    // Category 3: Extreme Dimension Boundaries & DoS Prevention
    // =========================================================================

    [Theory]
    [InlineData(-1, 10, 10)]
    [InlineData(10, -5, 10)]
    [InlineData(10, 10, -100)]
    public void Import_NegativeDimensions_ThrowsWorldSaveException(int sx, int sy, int sz)
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { sx, sy, sz });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", []);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Invalid structure dimensions", ex.Message);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 10, 10)]
    [InlineData(10, 0, 10)]
    [InlineData(10, 10, 0)]
    public void Import_ZeroDimensions_ThrowsWorldSaveException(int sx, int sy, int sz)
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { sx, sy, sz });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", []);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("Invalid structure dimensions", ex.Message);
    }

    [Fact]
    public void Import_GiantDimensions_10000Cube_RejectsWithoutOom()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 10000, 10000, 10000 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", []);

        using var ms = CompressRoot(root);
        long memBefore = GC.GetTotalMemory(true);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        long memAfter = GC.GetTotalMemory(false);

        Assert.Contains("exceed maximum supported size", ex.Message);
        // Verify no massive allocation took place (must be < 10 MB delta)
        Assert.True(Math.Abs(memAfter - memBefore) < 10 * 1024 * 1024);
    }

    [Fact]
    public void Import_GiantDimensions_Exceeding512Boundary_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { 513, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", []);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("exceed maximum supported size", ex.Message);
    }

    [Fact]
    public void Import_ExtremeDimensions_IntMaxValue_ThrowsWorldSaveException()
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.Add(new NbtList("Size", NbtTagType.Int) { int.MaxValue, 1, 1 });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", []);

        using var ms = CompressRoot(root);
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.Contains("exceed maximum supported size", ex.Message);
    }

    // =========================================================================
    // Category 4: Uncompressed vs GZIP Streams
    // =========================================================================

    [Fact]
    public void Import_UncompressedNbtStream_SuccessfullyImportsStructure()
    {
        var root = CreateMinimalValidRootCompound(2, 2, 2);
        // Mark voxel (1, 1, 1) as solid steel hull (palette index 1)
        var blocks = new int[8];
        blocks[(1 * 2 + 1) * 2 + 1] = 1;
        root.SetIntArray("Blocks", blocks);

        using var rawMs = new MemoryStream();
        NbtWriter.WriteRoot(rawMs, root);
        rawMs.Position = 0;

        var ship = SpaceboxStructureBridge.Import(rawMs, "UncompressedProbe");

        Assert.NotNull(ship);
        Assert.Equal(16, ship.Size);
        ushort solidCell = ship.Cells[WorldSnapshot.CellIndex(ship.Size, 1, 1, 1)];
        Assert.True(solidCell > 0);
    }

    [Fact]
    public void Import_UncompressedNbtStream_WithTurnedOrientationsAndConsoles_Preserved()
    {
        var root = CreateMinimalValidRootCompound(2, 2, 2);
        var blocks = new int[8];
        blocks[0] = 1; // cockpit
        blocks[1] = 2; // thruster
        root.SetIntArray("Blocks", blocks);

        var orientations = new byte[8];
        orientations[0] = 5; // Turned orientation 5
        root.SetByteArray("Orientations", orientations);

        var consolesList = new NbtList("Consoles", NbtTagType.Compound);
        var consoleCompound = new NbtCompound();
        consoleCompound.Add(new NbtList("Cell", NbtTagType.Int) { 0, 0, 0 });
        consolesList.Add(consoleCompound);
        root.Add(consolesList);

        using var rawMs = new MemoryStream();
        NbtWriter.WriteRoot(rawMs, root);
        rawMs.Position = 0;

        var ship = SpaceboxStructureBridge.Import(rawMs);

        Assert.NotNull(ship);
        Assert.Single(ship.Turned);
        Assert.Equal(5, ship.Turned[0].Orientation);
        Assert.Single(ship.Consoles);
        Assert.Equal(new Int3(0, 0, 0), ship.Consoles[0].Cell);
    }

    // =========================================================================
    // Category 5: Fuzzing & Mutation Havoc Test
    // =========================================================================

    [Fact]
    public void Import_FuzzedBitFlips_NeverThrowsUnhandledException()
    {
        byte[] validSbs = CreateMinimalValidSbsGzip(2, 2, 2);
        var rng = new Random(1337);

        for (int iteration = 0; iteration < 50; iteration++)
        {
            byte[] mutated = (byte[])validSbs.Clone();
            int mutations = rng.Next(1, 5);

            for (int m = 0; m < mutations; m++)
            {
                int offset = rng.Next(mutated.Length);
                mutated[offset] ^= (byte)(1 << rng.Next(8));
            }

            using var stream = new MemoryStream(mutated);
            try
            {
                var ship = SpaceboxStructureBridge.Import(stream);
                // If it miraculously survived mutation, ship snapshot must be non-null and valid
                Assert.NotNull(ship);
                Assert.True(ship.Size >= 16);
            }
            catch (WorldSaveException)
            {
                // Expected, clean rejection of corrupt stream
            }
            catch (Exception ex)
            {
                Assert.Fail($"Unhandled exception of type {ex.GetType().FullName} during fuzz iteration {iteration}: {ex.Message}");
            }
        }
    }

    [Fact]
    public void Bridge_NullStreamAndNullShip_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SpaceboxStructureBridge.Import(null!));

        var validShip = Persistence.SaveFixtures.Ship(size: 16);
        using var validStream = new MemoryStream();

        Assert.Throws<ArgumentNullException>(() => SpaceboxStructureBridge.Export(null!, validStream));
        Assert.Throws<ArgumentNullException>(() => SpaceboxStructureBridge.Export(validShip, null!));
    }

    [Fact]
    public void Import_DeeplyNestedNbtCompounds_ThrowsWorldSaveException()
    {
        // 1. Valid SBS payload with an extra 256-level nested compound (properly closed)
        var root = CreateMinimalValidRootCompound(1, 1, 1);
        var current = root;
        for (int i = 0; i < 256; i++)
        {
            var child = new NbtCompound($"level_{i}");
            current.Add(child);
            current = child;
        }

        using var closedMs = new MemoryStream();
        NbtWriter.WriteRoot(closedMs, root);
        closedMs.Position = 0;

        var closedEx = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(closedMs));
        Assert.IsType<InvalidDataException>(closedEx.InnerException);

        // 2. 1,024 unclosed nested TAG_Compound headers (would recurse to EOF or overflow stack)
        using var unclosedMs = new MemoryStream();
        unclosedMs.WriteByte((byte)NbtTagType.Compound);
        unclosedMs.WriteByte(0);
        unclosedMs.WriteByte(0);
        for (int i = 0; i < 1024; i++)
        {
            unclosedMs.WriteByte((byte)NbtTagType.Compound);
            unclosedMs.WriteByte(0);
            unclosedMs.WriteByte(1);
            unclosedMs.WriteByte((byte)'a');
        }
        unclosedMs.Position = 0;

        var unclosedEx = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(unclosedMs));
        Assert.IsType<InvalidDataException>(unclosedEx.InnerException);
    }

    [Fact]
    public void Import_DeeplyNestedNbtLists_ThrowsWorldSaveException()
    {
        // Build a 256-level nested TAG_List of TAG_List ending in an empty list
        using var ms = new MemoryStream();
        ms.WriteByte((byte)NbtTagType.Compound);
        ms.WriteByte(0);
        ms.WriteByte(0);

        ms.WriteByte((byte)NbtTagType.List);
        ms.WriteByte(0);
        ms.WriteByte(1);
        ms.WriteByte((byte)'L');
        for (int i = 0; i < 256; i++)
        {
            ms.WriteByte((byte)NbtTagType.List);
            ms.WriteByte(0);
            ms.WriteByte(0);
            ms.WriteByte(0);
            ms.WriteByte(1);
        }
        ms.WriteByte((byte)NbtTagType.End);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.WriteByte(0);
        ms.WriteByte((byte)NbtTagType.End);

        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRootUncompressed(ms));

        ms.Position = 0;
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
        Assert.IsType<InvalidDataException>(ex.InnerException);
    }

    [Fact]
    public void Import_TruncatedNbtWithHugeDeclaredArrayLength_ThrowsWorldSaveExceptionWithoutAllocating()
    {
        // Truncated 15-byte streams declaring huge arrays must reject without allocating the declared buffer
        static byte[] BuildTruncatedArrayStream(NbtTagType arrayType, int declaredLength)
        {
            using var ms = new MemoryStream();
            ms.WriteByte((byte)NbtTagType.Compound);
            ms.WriteByte(0);
            ms.WriteByte(0);
            ms.WriteByte((byte)arrayType);
            ms.WriteByte(0);
            ms.WriteByte(1);
            ms.WriteByte((byte)'A');
            Span<byte> lenBuf = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lenBuf, declaredLength);
            ms.Write(lenBuf);
            return ms.ToArray();
        }

        // Cover both huge lengths above MaxDecompressedBytes (int.MaxValue / 0x3FFFFFFF) and
        // moderately large lengths within the cap on a truncated stream (must not pre-allocate).
        var cases = new (NbtTagType Type, int Length)[]
        {
            (NbtTagType.ByteArray, 32 * 1024 * 1024),
            (NbtTagType.IntArray, 8 * 1024 * 1024),
            (NbtTagType.LongArray, 4 * 1024 * 1024),
            (NbtTagType.ByteArray, int.MaxValue),
            (NbtTagType.IntArray, 0x3FFFFFFF),
            (NbtTagType.LongArray, 0x3FFFFFFF),
        };

        foreach (var (arrayType, length) in cases)
        {
            byte[] data = BuildTruncatedArrayStream(arrayType, length);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            using var ms = new MemoryStream(data);
            Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.True(allocDelta < 1024 * 1024,
                $"Allocated {allocDelta} bytes for truncated {arrayType} claiming length {length}.");
        }
    }

    [Fact]
    public void Import_GzipBomb_ThrowsWorldSaveExceptionWithoutOom()
    {
        // Build a valid minimal SBS root plus a 65 MiB zero-filled byte array, streamed through GZip
        var baseRoot = CreateMinimalValidRootCompound(1, 1, 1);
        using var baseMs = new MemoryStream();
        NbtWriter.WriteRoot(baseMs, baseRoot);
        byte[] baseBytes = baseMs.ToArray();
        // Strip trailing TAG_End from root compound so we can append a huge TAG_ByteArray
        Assert.Equal((byte)NbtTagType.End, baseBytes[^1]);

        const int bombBytes = 65 * 1024 * 1024;
        using var compressed = new MemoryStream();
        using (var gz = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(baseBytes, 0, baseBytes.Length - 1);
            gz.WriteByte((byte)NbtTagType.ByteArray);
            gz.WriteByte(0);
            gz.WriteByte(4);
            gz.Write("Bomb"u8);
            Span<byte> lenBuf = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lenBuf, bombBytes);
            gz.Write(lenBuf);

            byte[] zeros = new byte[65536];
            int remaining = bombBytes;
            while (remaining > 0)
            {
                int chunk = Math.Min(remaining, zeros.Length);
                gz.Write(zeros, 0, chunk);
                remaining -= chunk;
            }
            gz.WriteByte((byte)NbtTagType.End);
        }

        compressed.Position = 0;
        var ex = Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(compressed));
        Assert.IsType<InvalidDataException>(ex.InnerException);
    }

    [Fact]
    public void ImportChunked_NegativeDirection_WrapsToValidOrientation()
    {
        var chunk = new NbtCompound();
        chunk.SetByte("index_x", 0);
        chunk.SetByte("index_y", 0);
        chunk.SetByte("index_z", 0);
        chunk.SetByteArray("blocks", [1]);
        chunk.Add(new NbtList("palette_blocks", NbtTagType.String)
        {
            new NbtString("default:air"),
            new NbtString("default:steel_hull"),
        });
        chunk.SetIntArray("directions", [0, -1]);
        chunk.SetIntArray("rotations", [0, 0]);

        var entity = new NbtCompound("entity");
        entity.Add(new NbtList("chunks", NbtTagType.Compound) { chunk });

        var root = new NbtCompound();
        root.SetInt("format", 1);
        root.SetString("name", "NegDirShip");
        root.Add(entity);

        using var ms = CompressRoot(root);
        var ship = SpaceboxStructureBridge.Import(ms);

        var turned = Assert.Single(ship.Turned);
        Assert.InRange(turned.Orientation, 1, Orientation.Count - 1);
        _ = Orientation.FromIndex(turned.Orientation);

        // Oversized chunk blocks array (> 32768) must be rejected cleanly
        chunk.SetByteArray("blocks", new byte[32769]);
        using var badChunkMs = CompressRoot(root);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(badChunkMs));
    }

    [Fact]
    public void ImportChunked_SpanExceedingMaxDimension_ThrowsWorldSaveException()
    {
        static NbtCompound SingleBlockChunk(sbyte cx)
        {
            var c = new NbtCompound();
            c.SetByte("index_x", unchecked((byte)cx));
            c.SetByte("index_y", 0);
            c.SetByte("index_z", 0);
            c.SetByteArray("blocks", [1]);
            c.Add(new NbtList("palette_blocks", NbtTagType.String)
            {
                new NbtString("default:air"),
                new NbtString("default:steel_hull"),
            });
            return c;
        }

        // Chunks at x = 0 and x = 17 span 17*32 + 1 = 545 blocks (> MaxDimension 512)
        var entity = new NbtCompound("entity");
        entity.Add(new NbtList("chunks", NbtTagType.Compound)
        {
            SingleBlockChunk(0),
            SingleBlockChunk(17),
        });
        var root = new NbtCompound();
        root.SetInt("format", 1);
        root.Add(entity);

        using var ms = CompressRoot(root);
        Assert.Throws<WorldSaveException>(() => SpaceboxStructureBridge.Import(ms));
    }

    [Fact]
    public void Import_OutOfRangeConsoleCoordsAndGroupIndex_FilteredOrRejected()
    {
        var root = CreateMinimalValidRootCompound(2, 2, 2);
        var consoles = new NbtList("Consoles", NbtTagType.Compound);

        // Out-of-bounds console cell (must be dropped)
        var badConsole = new NbtCompound();
        badConsole.Add(new NbtList("Cell", NbtTagType.Int) { 99, 0, 0 });
        consoles.Add(badConsole);

        // Valid console cell with out-of-bounds camera, invalid group indices, and an out-of-bounds target
        var goodConsole = new NbtCompound();
        goodConsole.Add(new NbtList("Cell", NbtTagType.Int) { 0, 0, 0 });
        goodConsole.Add(new NbtList("Camera", NbtTagType.Int) { -1, 0, 0 });

        var groups = new NbtList("Groups", NbtTagType.Compound);
        var validGroup = new NbtCompound();
        validGroup.SetInt("Index", 0);
        validGroup.SetString("Key", "Space");
        validGroup.Add(new NbtList("Targets", NbtTagType.List)
        {
            new NbtList(NbtTagType.Int) { 1, 0, 0 },
            new NbtList(NbtTagType.Int) { 20, 0, 0 },
        });
        groups.Add(validGroup);

        var highGroup = new NbtCompound();
        highGroup.SetInt("Index", 12);
        highGroup.SetString("Key", "W");
        groups.Add(highGroup);

        var negGroup = new NbtCompound();
        negGroup.SetInt("Index", -1);
        negGroup.SetString("Key", "S");
        groups.Add(negGroup);

        goodConsole.Add(groups);
        consoles.Add(goodConsole);
        root.Add(consoles);

        using var ms = CompressRoot(root);
        var ship = SpaceboxStructureBridge.Import(ms);

        var console = Assert.Single(ship.Consoles);
        Assert.Equal(new Int3(0, 0, 0), console.Cell);
        Assert.Null(console.Camera);
        var group = Assert.Single(console.Groups);
        Assert.Equal(0, group.Index);
        Assert.Equal([new Int3(1, 0, 0)], group.Targets);

        // Must serialize cleanly via WorldSaveFormat.Write without validation errors
        var world = SaveFixtures.SmallWorld() with { Ships = [ship] };
        using var outMs = new MemoryStream();
        WorldSaveFormat.Write(outMs, world);
        Assert.True(outMs.Length > 0);
    }

    [Fact]
    public void Import_NegativeBlockIdPaletteEntry_DoesNotEmitNegativeBlockId()
    {
        var palette = new NbtList("Palette", NbtTagType.Compound);
        static NbtCompound Entry(string name)
        {
            var c = new NbtCompound();
            c.SetString("Name", name);
            return c;
        }
        palette.Add(Entry("default:air"));
        palette.Add(Entry("default:block_-5"));
        palette.Add(Entry("default:block_+7"));
        palette.Add(Entry("default:block_ 9"));
        palette.Add(Entry("default:block_42"));

        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.SetString("Name", "NegativeBlockIdShip");
        root.SetString("Author", "TestArchitect");
        root.Add(new NbtList("Size", NbtTagType.Int) { 4, 1, 1 });
        root.Add(palette);
        root.SetIntArray("Blocks", [1, 2, 3, 4]);
        root.SetByteArray("Orientations", [0, 0, 0, 0]);

        using var ms = CompressRoot(root);
        var ship = SpaceboxStructureBridge.Import(ms);

        Assert.Equal(WorldSnapshot.AirBlockId, ship.Palette[0]);
        Assert.All(ship.Palette.Skip(1), id => Assert.True(id >= 0, $"Unexpected negative block ID {id} in ship palette."));
        Assert.DoesNotContain(-5, ship.Palette);
        Assert.DoesNotContain(7, ship.Palette);
        Assert.DoesNotContain(9, ship.Palette);
        Assert.Contains(42, ship.Palette);

        // Must serialize cleanly via WorldSaveFormat.Write without rejecting negative palette IDs
        var world = SaveFixtures.SmallWorld() with { Ships = [ship] };
        using var outMs = new MemoryStream();
        WorldSaveFormat.Write(outMs, world);
        Assert.True(outMs.Length > 0);
    }

    // =========================================================================
    // Helper Methods
    // =========================================================================

    private static NbtCompound CreateMinimalValidRootCompound(int sx, int sy, int sz)
    {
        var root = new NbtCompound();
        root.SetInt("Version", 1);
        root.SetString("Name", "MinimalStructure");
        root.SetString("Author", "TestArchitect");
        root.Add(new NbtList("Size", NbtTagType.Int) { sx, sy, sz });
        root.Add(CreateValidPaletteList());
        root.SetIntArray("Blocks", new int[sx * sy * sz]);
        root.SetByteArray("Orientations", new byte[sx * sy * sz]);
        return root;
    }

    private static NbtList CreateValidPaletteList()
    {
        var palette = new NbtList("Palette", NbtTagType.Compound);
        var air = new NbtCompound();
        air.SetString("Name", "default:air");
        palette.Add(air);

        var hull = new NbtCompound();
        hull.SetString("Name", "default:steel_hull");
        palette.Add(hull);

        var thruster = new NbtCompound();
        thruster.SetString("Name", "default:thruster");
        palette.Add(thruster);

        return palette;
    }

    private static MemoryStream CompressRoot(NbtCompound root)
    {
        var ms = new MemoryStream();
        NbtWriter.WriteRootToGzip(ms, root);
        ms.Position = 0;
        return ms;
    }

    private static byte[] CreateMinimalValidSbsGzip(int sx, int sy, int sz)
    {
        var root = CreateMinimalValidRootCompound(sx, sy, sz);
        using var ms = CompressRoot(root);
        return ms.ToArray();
    }
}
