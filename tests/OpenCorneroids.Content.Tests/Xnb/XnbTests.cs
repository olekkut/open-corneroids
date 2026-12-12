using OpenCorneroids.Content.Tests.Byoa;
using OpenCorneroids.Content.Xnb;

namespace OpenCorneroids.Content.Tests.Xnb;

public class XnbTests
{
    const string Vanilla = "Corneroids-Alpha-1.2.0";

    static string ContentDir => Path.Combine(ByoaRoot.Root!, Vanilla, "Corneroids", "Content");

    static XnbFile Open(string relative) =>
        XnbFile.Read(File.ReadAllBytes(Path.Combine(ContentDir, relative.Replace('\\', Path.DirectorySeparatorChar))));

    [ByoaFact(Vanilla)]
    public void Every_bundled_xnb_decompresses_to_its_stated_size()
    {
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(ContentDir, "*.xnb", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            var xnb = XnbFile.Read(bytes);   // throws on a size mismatch
            Assert.NotEmpty(xnb.TypeReaders);
            count++;
        }
        Assert.True(count >= 60, $"only {count} xnb files");
    }

    [ByoaTheory(Vanilla)]
    [InlineData(@"Models\needle.xnb", 13, 16)]
    [InlineData(@"Models\egg.xnb", 74, 120)]
    [InlineData(@"Models\mineralParasite.xnb", 194, 236)]
    [InlineData(@"Models\scavenger.xnb", 268, 404)]
    [InlineData(@"Models\astronaut_final.xnb", 178, 132)]
    public void Creature_models_read_with_their_triangles(string path, int vertices, int triangles)
    {
        var model = XnbModel.Read(Open(path));
        Assert.Equal(vertices, model.Parts.Sum(p => p.Positions.Length));
        Assert.Equal(triangles, model.Parts.Sum(p => p.Indices.Length) / 3);
        foreach (var part in model.Parts)
        {
            Assert.All(part.Indices, i => Assert.InRange(i, 0, part.Positions.Length - 1));
            Assert.All(part.Normals, n => Assert.InRange(n.Length(), 0.9f, 1.1f));
            Assert.All(part.Uvs, uv => Assert.True(uv.X is >= -0.01f and <= 1.01f && uv.Y is >= -0.01f and <= 1.01f));
        }
        var (min, max) = model.Bounds;
        Assert.InRange((max - min).Length(), 0.3f, 6f);   // creature-sized, in blocks
    }

    [ByoaTheory(Vanilla)]
    [InlineData(@"Textures\mineralParasite.xnb", 64, 64)]
    [InlineData(@"Textures\needle.xnb", 16, 16)]
    [InlineData(@"Textures\swarmEgg.xnb", 32, 32)]
    [InlineData(@"Textures\scavenger.xnb", 64, 64)]
    [InlineData(@"Textures\Sprites\damageIndicator.xnb", 8, 32)]
    public void Creature_textures_read_as_rgba(string path, int width, int height)
    {
        var texture = XnbTexture.Read(Open(path));
        Assert.Equal((width, height), (texture.Width, texture.Height));
        Assert.Equal(width * height * 4, texture.Rgba.Length);
        Assert.Contains(texture.Rgba.Where((_, i) => i % 4 == 3), a => a > 0);   // not all transparent
    }

    [Fact]
    public void Damaged_files_are_refused_cleanly()
    {
        Assert.Throws<InvalidDataException>(() => XnbFile.Read([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => XnbFile.Read("XNBw\u0004\u0000\u0010\u0000\u0000\u0000"u8.ToArray()));
        // A compressed file whose frames are garbage.
        var garbage = new byte[64];
        "XNBw"u8.CopyTo(garbage);
        garbage[4] = 4;
        garbage[5] = 0x80;
        BitConverter.GetBytes(64).CopyTo(garbage, 6);
        BitConverter.GetBytes(1000).CopyTo(garbage, 10);
        for (int i = 14; i < 64; i++) garbage[i] = (byte)(i * 37);
        garbage[14] = 0;
        garbage[15] = 40;
        Assert.ThrowsAny<Exception>(() => XnbFile.Read(garbage));
    }

    [Fact]
    public void An_uncompressed_xnb_is_read_as_is()
    {
        // One type reader ("R", version 0), no shared resources, a null primary object.
        byte[] content = [1, 1, (byte)'R', 0, 0, 0, 0, 0, 0];
        var file = new byte[10 + content.Length];
        "XNBw"u8.CopyTo(file);
        file[4] = 5;
        BitConverter.GetBytes(file.Length).CopyTo(file, 6);
        content.CopyTo(file, 10);
        var xnb = XnbFile.Read(file);
        Assert.Equal(["R"], xnb.TypeReaders);
        Assert.Null(xnb.PrimaryReader);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    public void Lzx_MalformedPreTreeRepeatDelta_ThrowsInvalidDataException(int badDeltaSymbol)
    {
        // Build a Verbatim LZX block whose pre-tree assigns codes:
        //   19 -> 0 (1 bit), 17 -> 10 (2 bits), 18 -> 11 (2 bits).
        // Emit z = 19, run = 0 (+4), then an invalid repeat delta symbol >= 17,
        // and finish both main-tree pre-tree runs so Huffman construction runs if unguarded.
        var bits = new LzxBitWriter();
        bits.Write(0, 1);   // no intel header
        bits.Write(1, 3);   // BlockType.Verbatim
        bits.Write(1, 24);  // blockLength = 1

        // Main lengths 0..255 pre-tree: sym 17 = len 2, sym 18 = len 2, sym 19 = len 1
        for (int i = 0; i < 20; i++)
            bits.Write(i switch { 17 => 2, 18 => 2, 19 => 1, _ => 0 }, 4);

        bits.Write(0, 1);   // z = 19
        bits.Write(0, 1);   // run = 0 + 4 = 4
        if (badDeltaSymbol == 17) bits.Write(0b10, 2);
        else if (badDeltaSymbol == 18) bits.Write(0b11, 2);
        else bits.Write(0, 1); // 19

        // Fill remaining 252 entries (4..255) with zeros: 4 * 51 + 48 = 252
        for (int i = 0; i < 4; i++)
        {
            bits.Write(0b11, 2); // z = 18
            bits.Write(31, 5);   // run = 51
        }
        bits.Write(0b11, 2);     // z = 18
        bits.Write(28, 5);       // run = 48

        // Main lengths 256..511 pre-tree: sym 0 = len 1 (code 0), sym 18 = len 1 (code 1)
        for (int i = 0; i < 20; i++)
            bits.Write(i is 0 or 18 ? 1 : 0, 4);
        for (int i = 0; i < 5; i++)
        {
            bits.Write(1, 1);    // z = 18
            bits.Write(31, 5);   // run = 51 (5 * 51 = 255)
        }
        bits.Write(0, 1);        // z = 0 (1 zero -> total 256)

        // Length tree pre-tree: sym 0 = len 1 (code 0), sym 18 = len 1 (code 1), fill 249 zeros
        for (int i = 0; i < 20; i++)
            bits.Write(i is 0 or 18 ? 1 : 0, 4);
        for (int i = 0; i < 4; i++)
        {
            bits.Write(1, 1);    // z = 18
            bits.Write(31, 5);   // 4 * 51 = 204
        }
        bits.Write(1, 1);        // z = 18
        bits.Write(25, 5);       // run = 45 (204 + 45 = 249)

        var frame = bits.ToArray();
        var decoder = new LzxDecoder(16);
        var output = new byte[1];
        var ex = Assert.Throws<InvalidDataException>(() => decoder.Decompress(frame, output));
        Assert.Contains("repeat delta", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void XnbModel_MalformedPartBoundsAndBones_ThrowsInvalidDataException()
    {
        // 1. Index count overflow: primitives * 3 wraps signed int32 (-1 -> OverflowException, +2 -> silent truncation)
        var overflowNeg = BuildModelXnb(primitives: 0x55555555u, indexBytes: new byte[6]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(overflowNeg)));

        var overflowPos = BuildModelXnb(primitives: 0x55555556u, indexBytes: new byte[6]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(overflowPos)));

        // 2. Negative vertex element offset alongside a positive element so stride > 0
        var negElemOffset = BuildModelXnb(elements: [(-12, 2, 0, 0), (12, 2, 3, 0)], vertexBytes: new byte[24]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(negElemOffset)));

        // 3. Negative streamOffset / baseVertex and int32 overflow in baseVertex * stride
        var negStreamOffset = BuildModelXnb(streamOffset: unchecked((uint)-12), baseVertex: 1, vertexBytes: new byte[24]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(negStreamOffset)));

        var negBaseVertex = BuildModelXnb(streamOffset: 12, baseVertex: unchecked((uint)-1), vertexBytes: new byte[24]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(negBaseVertex)));

        var baseVertexOverflow = BuildModelXnb(streamOffset: 0, baseVertex: 0x15555556u, vertexBytes: new byte[24]);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(baseVertexOverflow)));

        // 4. Bone reference sign wrap when boneCount >= 255 (uint32 reference with bit 31 set)
        var boneWrap = BuildModelXnb(boneCount: 255, firstBoneParentRef: 0xFFFFFFFFu, includeMesh: false);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(XnbFile.Read(boneWrap)));
    }

    [Fact]
    public void XnbFile_Malformed7BitEncodedInt_ThrowsInvalidDataException()
    {
        static byte[] WrapUncompressedXnb(byte[] content)
        {
            var file = new byte[10 + content.Length];
            "XNBw"u8.CopyTo(file);
            file[4] = 4;
            file[5] = 0;
            BitConverter.GetBytes(file.Length).CopyTo(file, 6);
            content.CopyTo(file, 10);
            return file;
        }

        // 1. Malformed 7-bit-encoded readerCount in XnbFile.Read
        Assert.Throws<InvalidDataException>(() => XnbFile.Read(WrapUncompressedXnb([0x80, 0x80, 0x80, 0x80, 0x80])));

        // 2. Truncated XNB header (EndOfStreamException -> InvalidDataException in XnbFile.Read)
        Assert.Throws<InvalidDataException>(() => XnbFile.Read(WrapUncompressedXnb([])));

        // 3. Valid header followed by malformed 7-bit primary reader index (PrimaryReader, XnbModel.Read, XnbTexture.Read)
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write7BitEncodedInt(1);
            w.Write("Microsoft.Xna.Framework.Content.ModelReader");
            w.Write(0);
            w.Write7BitEncodedInt(0); // shared resources
            w.Write([0x80, 0x80, 0x80, 0x80, 0x80]); // malformed primary reader index
        }
        var xnb = XnbFile.Read(WrapUncompressedXnb(body.ToArray()));
        Assert.Throws<InvalidDataException>(() => _ = xnb.PrimaryReader);
        Assert.Throws<InvalidDataException>(() => XnbModel.Read(xnb));
        Assert.Throws<InvalidDataException>(() => XnbTexture.Read(xnb));
    }

    static byte[] BuildModelXnb(
        int boneCount = 1,
        uint firstBoneParentRef = 0,
        bool includeMesh = true,
        (short Offset, byte Format, byte Usage, byte UsageIndex)[]? elements = null,
        byte[]? vertexBytes = null,
        byte[]? indexBytes = null,
        uint streamOffset = 0,
        uint baseVertex = 0,
        uint numVertices = 1,
        uint startIndex = 0,
        uint primitives = 0)
    {
        elements ??= [(0, 2, 0, 0)]; // Position Vector3 at offset 0 (stride 12)
        vertexBytes ??= new byte[12];
        indexBytes ??= new byte[6];

        using var content = new MemoryStream();
        using (var w = new BinaryWriter(content, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            // Type readers (1-based: 1=ModelReader, 2=VertexDeclarationReader, 3=VertexBufferReader, 4=IndexBufferReader)
            w.Write7BitEncodedInt(4);
            string[] readers =
            [
                "Microsoft.Xna.Framework.Content.ModelReader",
                "Microsoft.Xna.Framework.Content.VertexDeclarationReader",
                "Microsoft.Xna.Framework.Content.VertexBufferReader",
                "Microsoft.Xna.Framework.Content.IndexBufferReader",
            ];
            foreach (var r in readers)
            {
                w.Write(r);
                w.Write(0);
            }
            w.Write7BitEncodedInt(0); // shared resources
            w.Write7BitEncodedInt(1); // primary object: ModelReader

            // Bones
            w.Write((uint)boneCount);
            for (int i = 0; i < boneCount; i++)
            {
                w.Write7BitEncodedInt(0); // null name
                for (int f = 0; f < 16; f++) w.Write(f % 5 == 0 ? 1f : 0f);
            }
            for (int i = 0; i < boneCount; i++)
            {
                uint parent = i == 0 ? firstBoneParentRef : 0u;
                WriteBoneRef(w, boneCount, parent);
                w.Write(0u); // 0 children
            }

            // Vertex declarations
            w.Write(1u);
            w.Write7BitEncodedInt(2); // VertexDeclarationReader
            w.Write((uint)elements.Length);
            foreach (var (offset, format, usage, usageIndex) in elements)
            {
                w.Write((short)0);      // stream
                w.Write(offset);        // offset
                w.Write(format);        // format
                w.Write((byte)0);       // method
                w.Write(usage);         // usage
                w.Write(usageIndex);    // usageIndex
            }

            // Meshes
            if (includeMesh)
            {
                w.Write(1u);
                w.Write7BitEncodedInt(0); // null mesh name
                WriteBoneRef(w, boneCount, 0u);
                for (int i = 0; i < 4; i++) w.Write(0f); // bounding sphere
                w.Write7BitEncodedInt(3); // VertexBufferReader
                w.Write((uint)vertexBytes.Length);
                w.Write(vertexBytes);
                w.Write7BitEncodedInt(4); // IndexBufferReader
                w.Write(true); // 16-bit indices
                w.Write((uint)indexBytes.Length);
                w.Write(indexBytes);
                w.Write7BitEncodedInt(0); // mesh tag = null
                w.Write(1u); // 1 part
                w.Write(streamOffset);
                w.Write(baseVertex);
                w.Write(numVertices);
                w.Write(startIndex);
                w.Write(primitives);
                w.Write(0u); // declaration 0
                w.Write7BitEncodedInt(0); // part tag = null
                w.Write7BitEncodedInt(0); // effect shared resource index
            }
            else
            {
                w.Write(0u);
            }

            WriteBoneRef(w, boneCount, 0u); // root bone
            w.Write7BitEncodedInt(0);       // model tag = null
        }

        byte[] payload = content.ToArray();
        byte[] file = new byte[10 + payload.Length];
        "XNBw"u8.CopyTo(file);
        file[4] = 4;
        file[5] = 0;
        BitConverter.GetBytes(file.Length).CopyTo(file, 6);
        payload.CopyTo(file, 10);
        return file;

        static void WriteBoneRef(BinaryWriter w, int count, uint value)
        {
            if (count < 255) w.Write((byte)value);
            else w.Write(value);
        }
    }

    sealed class LzxBitWriter
    {
        readonly List<byte> _bytes = new();
        int _word;
        int _bits;

        public void Write(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _word = (_word << 1) | ((value >> i) & 1);
                if (++_bits == 16)
                {
                    _bytes.Add((byte)(_word & 0xFF));
                    _bytes.Add((byte)((_word >> 8) & 0xFF));
                    _word = 0;
                    _bits = 0;
                }
            }
        }

        public byte[] ToArray()
        {
            if (_bits > 0)
            {
                _word <<= 16 - _bits;
                _bytes.Add((byte)(_word & 0xFF));
                _bytes.Add((byte)((_word >> 8) & 0xFF));
                _word = 0;
                _bits = 0;
            }
            return _bytes.ToArray();
        }
    }
}
