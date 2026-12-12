using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenCorneroids.Simulation.Persistence;

public static partial class WorldSaveFormat
{
    const int ZlibHeaderBytes = 2;
    const int ZlibTrailerBytes = 4;
    const int MaxRunBytes = 2 + 5;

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
}
