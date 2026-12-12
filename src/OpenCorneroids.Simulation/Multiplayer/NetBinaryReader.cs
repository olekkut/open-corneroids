// Ours: bounds-checked little-endian binary packet reader hardened against malformed/untrusted input (Godot-free).

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Hardened little-endian binary reader. Every read validates remaining bytes and domain constraints before
/// allocating or advancing, always throwing <see cref="NetProtocolException"/> on malformed input.
/// </summary>
public sealed class NetBinaryReader
{
    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    readonly ReadOnlyMemory<byte> _buffer;
    int _offset;

    public NetBinaryReader(ReadOnlyMemory<byte> buffer)
    {
        _buffer = buffer;
        _offset = 0;
    }

    public NetBinaryReader(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        _buffer = buffer;
        _offset = 0;
    }

    public NetBinaryReader(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        _buffer = new ReadOnlyMemory<byte>(buffer, offset, count);
        _offset = 0;
    }

    /// <summary>Total byte length of the underlying slice.</summary>
    public int Length => _buffer.Length;

    /// <summary>Current cursor offset in bytes.</summary>
    public int Offset => _offset;

    /// <summary>Number of unread bytes remaining.</summary>
    public int Remaining => _buffer.Length - _offset;

    /// <summary>True when all bytes in the buffer have been consumed.</summary>
    public bool IsAtEnd => _offset >= _buffer.Length;

    /// <summary>Throws <see cref="NetProtocolException"/> if unexpected trailing bytes remain.</summary>
    public void ExpectEnd()
    {
        if (Remaining != 0)
            throw new NetProtocolException($"Unexpected trailing payload: {Remaining} unread byte(s).");
    }

    public byte ReadByte()
    {
        EnsureRemaining(1, "byte");
        return _buffer.Span[_offset++];
    }

    public bool ReadBool()
    {
        byte value = ReadByte();
        return value switch
        {
            0 => false,
            1 => true,
            _ => throw new NetProtocolException($"Invalid boolean byte 0x{value:X2} (expected 0 or 1)."),
        };
    }

    public short ReadInt16()
    {
        EnsureRemaining(sizeof(short), "int16");
        short value = BinaryPrimitives.ReadInt16LittleEndian(_buffer.Span.Slice(_offset, sizeof(short)));
        _offset += sizeof(short);
        return value;
    }

    public ushort ReadUInt16()
    {
        EnsureRemaining(sizeof(ushort), "uint16");
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.Span.Slice(_offset, sizeof(ushort)));
        _offset += sizeof(ushort);
        return value;
    }

    public int ReadInt32()
    {
        EnsureRemaining(sizeof(int), "int32");
        int value = BinaryPrimitives.ReadInt32LittleEndian(_buffer.Span.Slice(_offset, sizeof(int)));
        _offset += sizeof(int);
        return value;
    }

    public uint ReadUInt32()
    {
        EnsureRemaining(sizeof(uint), "uint32");
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_buffer.Span.Slice(_offset, sizeof(uint)));
        _offset += sizeof(uint);
        return value;
    }

    public long ReadInt64()
    {
        EnsureRemaining(sizeof(long), "int64");
        long value = BinaryPrimitives.ReadInt64LittleEndian(_buffer.Span.Slice(_offset, sizeof(long)));
        _offset += sizeof(long);
        return value;
    }

    public float ReadFloat()
    {
        EnsureRemaining(sizeof(float), "float");
        float value = BinaryPrimitives.ReadSingleLittleEndian(_buffer.Span.Slice(_offset, sizeof(float)));
        _offset += sizeof(float);
        if (!float.IsFinite(value))
            throw new NetProtocolException($"Non-finite float value: {value}.");
        return value;
    }

    public double ReadDouble()
    {
        EnsureRemaining(sizeof(double), "double");
        double value = BinaryPrimitives.ReadDoubleLittleEndian(_buffer.Span.Slice(_offset, sizeof(double)));
        _offset += sizeof(double);
        if (!double.IsFinite(value))
            throw new NetProtocolException($"Non-finite double value: {value}.");
        return value;
    }

    public Vector3 ReadVector3()
    {
        EnsureRemaining(sizeof(float) * 3, "Vector3");
        float x = ReadFloat();
        float y = ReadFloat();
        float z = ReadFloat();
        return new Vector3(x, y, z);
    }

    public Quaternion ReadQuaternion()
    {
        EnsureRemaining(sizeof(float) * 4, "Quaternion");
        float x = ReadFloat();
        float y = ReadFloat();
        float z = ReadFloat();
        float w = ReadFloat();
        return new Quaternion(x, y, z, w);
    }

    public Int3 ReadInt3()
    {
        EnsureRemaining(sizeof(int) * 3, "Int3");
        int x = ReadInt32();
        int y = ReadInt32();
        int z = ReadInt32();
        return new Int3(x, y, z);
    }

    /// <summary>
    /// Reads a length-prefixed UTF-8 string, checking negative length, byte cap, remaining buffer,
    /// strict UTF-8 validity, and decoded character cap before returning.
    /// </summary>
    public string ReadString(int maxChars, int? maxUtf8Bytes = null)
    {
        if (maxChars < 0)
            throw new ArgumentOutOfRangeException(nameof(maxChars), maxChars, "Maximum character count cannot be negative.");

        int byteCap = maxUtf8Bytes ?? (int)Math.Min((long)maxChars * 4L, NetProtocol.MaxPacketBytes);
        if (byteCap < 0)
            throw new ArgumentOutOfRangeException(nameof(maxUtf8Bytes), maxUtf8Bytes, "Maximum UTF-8 byte count cannot be negative.");

        int byteLength = ReadInt32();
        if (byteLength < 0)
            throw new NetProtocolException($"Negative string byte length: {byteLength}.");
        if (byteLength > byteCap)
            throw new NetProtocolException($"String byte length {byteLength} exceeds cap {byteCap}.");
        if (byteLength > Remaining)
            throw new NetProtocolException($"Truncated string: declared {byteLength} byte(s) with only {Remaining} remaining.");

        if (byteLength == 0)
            return string.Empty;

        ReadOnlySpan<byte> slice = _buffer.Span.Slice(_offset, byteLength);
        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(slice);
        }
        catch (DecoderFallbackException ex)
        {
            throw new NetProtocolException("Invalid UTF-8 byte sequence in string payload.", ex);
        }

        if (decoded.Length > maxChars)
            throw new NetProtocolException($"Decoded string length {decoded.Length} exceeds character cap {maxChars}.");

        _offset += byteLength;
        return decoded;
    }

    /// <summary>
    /// Reads a length-prefixed byte array, checking negative length, <paramref name="maxLength"/>,
    /// and remaining bytes before allocating.
    /// </summary>
    public byte[] ReadBytes(int maxLength = NetProtocol.MaxPacketBytes)
    {
        if (maxLength < 0)
            throw new ArgumentOutOfRangeException(nameof(maxLength), maxLength, "Maximum byte array length cannot be negative.");

        int byteLength = ReadInt32();
        if (byteLength < 0)
            throw new NetProtocolException($"Negative byte array length: {byteLength}.");
        if (byteLength > maxLength)
            throw new NetProtocolException($"Byte array length {byteLength} exceeds cap {maxLength}.");
        if (byteLength > Remaining)
            throw new NetProtocolException($"Truncated byte array: declared {byteLength} byte(s) with only {Remaining} remaining.");

        if (byteLength == 0)
            return [];

        byte[] result = _buffer.Span.Slice(_offset, byteLength).ToArray();
        _offset += byteLength;
        return result;
    }

    /// <summary>Slices <paramref name="count"/> raw bytes without copying.</summary>
    public ReadOnlyMemory<byte> ReadRawBytes(int count)
    {
        if (count < 0)
            throw new NetProtocolException($"Negative raw byte count: {count}.");
        EnsureRemaining(count, "raw bytes");

        ReadOnlyMemory<byte> slice = _buffer.Slice(_offset, count);
        _offset += count;
        return slice;
    }

    void EnsureRemaining(int required, string fieldName)
    {
        if (required < 0 || required > Remaining)
            throw new NetProtocolException($"Truncated {fieldName}: need {required} byte(s), only {Remaining} remaining.");
    }
}
