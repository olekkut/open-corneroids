// Ours: compact little-endian binary packet writer with strict size and finiteness enforcement (Godot-free).

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Compact little-endian binary writer bounded by a configurable maximum byte size.
/// Rejects non-finite floating-point values, invalid UTF-16 surrogates, and payloads exceeding configured caps.
/// </summary>
public sealed class NetBinaryWriter
{
    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    byte[] _buffer;
    int _length;
    readonly int _maxBytes;

    public NetBinaryWriter(int initialCapacity = 256, int maxBytes = NetProtocol.MaxPacketBytes)
    {
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, "Maximum byte capacity must be positive.");
        if (initialCapacity < 0)
            throw new ArgumentOutOfRangeException(nameof(initialCapacity), initialCapacity, "Initial capacity cannot be negative.");

        _maxBytes = maxBytes;
        _buffer = initialCapacity == 0 ? [] : new byte[Math.Min(initialCapacity, maxBytes)];
        _length = 0;
    }

    /// <summary>Number of bytes written so far.</summary>
    public int Length => _length;

    /// <summary>Maximum allowed byte length of this writer's buffer.</summary>
    public int MaxBytes => _maxBytes;

    /// <summary>Read-only span over the bytes written so far.</summary>
    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

    /// <summary>Read-only memory slice over the bytes written so far.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _length);

    /// <summary>Resets the write cursor to zero while retaining the allocated backing buffer.</summary>
    public void Reset() => _length = 0;

    /// <summary>Copies the written bytes into a freshly allocated array.</summary>
    public byte[] ToArray() => _length == 0 ? [] : _buffer.AsSpan(0, _length).ToArray();

    public void WriteByte(byte value)
    {
        EnsureAdditional(1);
        _buffer[_length++] = value;
    }

    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteInt16(short value)
    {
        EnsureAdditional(sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_length, sizeof(short)), value);
        _length += sizeof(short);
    }

    public void WriteUInt16(ushort value)
    {
        EnsureAdditional(sizeof(ushort));
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_length, sizeof(ushort)), value);
        _length += sizeof(ushort);
    }

    public void WriteInt32(int value)
    {
        EnsureAdditional(sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, sizeof(int)), value);
        _length += sizeof(int);
    }

    public void WriteUInt32(uint value)
    {
        EnsureAdditional(sizeof(uint));
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_length, sizeof(uint)), value);
        _length += sizeof(uint);
    }

    public void WriteInt64(long value)
    {
        EnsureAdditional(sizeof(long));
        BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_length, sizeof(long)), value);
        _length += sizeof(long);
    }

    public void WriteFloat(float value)
    {
        if (!float.IsFinite(value))
            throw new NetProtocolException($"Refusing to serialize non-finite float value: {value}.");

        EnsureAdditional(sizeof(float));
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length, sizeof(float)), value);
        _length += sizeof(float);
    }

    public void WriteDouble(double value)
    {
        if (!double.IsFinite(value))
            throw new NetProtocolException($"Refusing to serialize non-finite double value: {value}.");

        EnsureAdditional(sizeof(double));
        BinaryPrimitives.WriteDoubleLittleEndian(_buffer.AsSpan(_length, sizeof(double)), value);
        _length += sizeof(double);
    }

    public void WriteVector3(Vector3 value)
    {
        if (!VectorMath.IsFinite(value))
            throw new NetProtocolException($"Refusing to serialize non-finite Vector3 value: {value}.");

        EnsureAdditional(sizeof(float) * 3);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length, sizeof(float)), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length + sizeof(float), sizeof(float)), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length + sizeof(float) * 2, sizeof(float)), value.Z);
        _length += sizeof(float) * 3;
    }

    public void WriteQuaternion(Quaternion value)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z) || !float.IsFinite(value.W))
            throw new NetProtocolException($"Refusing to serialize non-finite Quaternion value: {value}.");

        EnsureAdditional(sizeof(float) * 4);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length, sizeof(float)), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length + sizeof(float), sizeof(float)), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length + sizeof(float) * 2, sizeof(float)), value.Z);
        BinaryPrimitives.WriteSingleLittleEndian(_buffer.AsSpan(_length + sizeof(float) * 3, sizeof(float)), value.W);
        _length += sizeof(float) * 4;
    }

    public void WriteInt3(Int3 value)
    {
        EnsureAdditional(sizeof(int) * 3);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, sizeof(int)), value.X);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length + sizeof(int), sizeof(int)), value.Y);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length + sizeof(int) * 2, sizeof(int)), value.Z);
        _length += sizeof(int) * 3;
    }

    /// <summary>
    /// Writes a length-prefixed UTF-8 string (4-byte little-endian byte length followed by UTF-8 bytes),
    /// enforcing both character and encoded byte caps.
    /// </summary>
    public void WriteString(string value, int maxChars, int? maxUtf8Bytes = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (maxChars < 0)
            throw new ArgumentOutOfRangeException(nameof(maxChars), maxChars, "Maximum character count cannot be negative.");

        int byteCap = maxUtf8Bytes ?? (int)Math.Min((long)maxChars * 4L, _maxBytes);
        if (byteCap < 0)
            throw new ArgumentOutOfRangeException(nameof(maxUtf8Bytes), maxUtf8Bytes, "Maximum UTF-8 byte count cannot be negative.");

        if (value.Length > maxChars)
            throw new NetProtocolException($"String character length {value.Length} exceeds cap {maxChars}.");

        int byteCount;
        try
        {
            byteCount = value.Length == 0 ? 0 : StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException ex)
        {
            throw new NetProtocolException("String contains invalid UTF-16 surrogate data.", ex);
        }

        if (byteCount > byteCap)
            throw new NetProtocolException($"String UTF-8 byte length {byteCount} exceeds cap {byteCap}.");

        EnsureAdditional(sizeof(int) + byteCount);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, sizeof(int)), byteCount);
        _length += sizeof(int);

        if (byteCount > 0)
        {
            int written = StrictUtf8.GetBytes(value, _buffer.AsSpan(_length, byteCount));
            if (written != byteCount)
                throw new NetProtocolException("UTF-8 encoding byte count mismatch.");
            _length += written;
        }
    }

    /// <summary>
    /// Writes a length-prefixed byte array (4-byte little-endian length followed by payload bytes).
    /// </summary>
    public void WriteBytes(ReadOnlySpan<byte> data, int maxLength = NetProtocol.MaxPacketBytes)
    {
        if (maxLength < 0)
            throw new ArgumentOutOfRangeException(nameof(maxLength), maxLength, "Maximum byte array length cannot be negative.");
        if (data.Length > maxLength)
            throw new NetProtocolException($"Byte array length {data.Length} exceeds cap {maxLength}.");

        EnsureAdditional(sizeof(int) + data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length, sizeof(int)), data.Length);
        _length += sizeof(int);

        if (!data.IsEmpty)
        {
            data.CopyTo(_buffer.AsSpan(_length, data.Length));
            _length += data.Length;
        }
    }

    /// <summary>Writes raw bytes without a length prefix.</summary>
    public void WriteRawBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;

        EnsureAdditional(data.Length);
        data.CopyTo(_buffer.AsSpan(_length, data.Length));
        _length += data.Length;
    }

    void EnsureAdditional(int additionalBytes)
    {
        long required = (long)_length + additionalBytes;
        if (required > _maxBytes)
            throw new NetProtocolException($"Packet size {required} exceeds maximum allowed {_maxBytes} bytes.");

        if (required <= _buffer.Length) return;

        int nextSize = _buffer.Length == 0 ? 64 : _buffer.Length * 2;
        while (nextSize < required && nextSize < _maxBytes)
        {
            long doubled = (long)nextSize * 2L;
            nextSize = doubled >= _maxBytes ? _maxBytes : (int)doubled;
        }

        if (nextSize < required)
            nextSize = (int)required;

        Array.Resize(ref _buffer, Math.Min(nextSize, _maxBytes));
    }
}
