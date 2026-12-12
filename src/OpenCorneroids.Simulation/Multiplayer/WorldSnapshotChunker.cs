// Ours: chunked WorldSnapshot serialization (over WorldSaveFormat) and authoritative sv_ cvar sync messages (Godot-free).

using OpenCorneroids.Simulation.Persistence;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Standard IEEE 802.3 CRC-32 checksum helper used to validate chunked world snapshot transfers.</summary>
public static class NetCrc32
{
    static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFF_FFFFu;
    }

    static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
                c = (c & 1u) != 0 ? 0xEDB8_8320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}

/// <summary>Begins a chunked world snapshot transfer from server to joining client.</summary>
public sealed record SnapshotBeginMessage(uint TransferId, int TotalBytes, int ChunkCount, uint Crc32)
{
    public void Write(NetBinaryWriter writer)
    {
        if (TransferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");
        if (TotalBytes <= 0 || TotalBytes > WorldSnapshotChunker.MaxSnapshotBytes)
            throw new NetProtocolException($"Snapshot total bytes {TotalBytes} out of range 1..{WorldSnapshotChunker.MaxSnapshotBytes}.");
        if (ChunkCount <= 0 || ChunkCount > WorldSnapshotChunker.MaxChunkCount)
            throw new NetProtocolException($"Snapshot chunk count {ChunkCount} out of range 1..{WorldSnapshotChunker.MaxChunkCount}.");

        writer.WriteUInt32(TransferId);
        writer.WriteInt32(TotalBytes);
        writer.WriteInt32(ChunkCount);
        writer.WriteUInt32(Crc32);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.SnapshotBegin, Write);

    public static SnapshotBeginMessage Read(NetBinaryReader reader)
    {
        uint transferId = reader.ReadUInt32();
        if (transferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");

        int totalBytes = reader.ReadInt32();
        if (totalBytes <= 0 || totalBytes > WorldSnapshotChunker.MaxSnapshotBytes)
            throw new NetProtocolException($"Snapshot total bytes {totalBytes} out of range 1..{WorldSnapshotChunker.MaxSnapshotBytes}.");

        int chunkCount = reader.ReadInt32();
        if (chunkCount <= 0 || chunkCount > WorldSnapshotChunker.MaxChunkCount || chunkCount > totalBytes)
            throw new NetProtocolException($"Snapshot chunk count {chunkCount} is invalid for {totalBytes} total byte(s).");

        uint crc32 = reader.ReadUInt32();
        reader.ExpectEnd();
        return new SnapshotBeginMessage(transferId, totalBytes, chunkCount, crc32);
    }
}

/// <summary>Carries one bounded payload chunk (&lt;= 16 KiB) of an active snapshot transfer.</summary>
public sealed record SnapshotChunkMessage(uint TransferId, int ChunkIndex, byte[] Data)
{
    public void Write(NetBinaryWriter writer)
    {
        if (TransferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");
        if (ChunkIndex < 0)
            throw new NetProtocolException($"Snapshot chunk index cannot be negative: {ChunkIndex}.");
        if (Data is null || Data.Length == 0 || Data.Length > WorldSnapshotChunker.MaxChunkBytes)
            throw new NetProtocolException($"Snapshot chunk length must be 1..{WorldSnapshotChunker.MaxChunkBytes} bytes.");

        writer.WriteUInt32(TransferId);
        writer.WriteInt32(ChunkIndex);
        writer.WriteBytes(Data, WorldSnapshotChunker.MaxChunkBytes);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.SnapshotChunk, Write);

    public static SnapshotChunkMessage Read(NetBinaryReader reader)
    {
        uint transferId = reader.ReadUInt32();
        if (transferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");

        int chunkIndex = reader.ReadInt32();
        if (chunkIndex < 0)
            throw new NetProtocolException($"Snapshot chunk index cannot be negative: {chunkIndex}.");

        byte[] data = reader.ReadBytes(WorldSnapshotChunker.MaxChunkBytes);
        if (data.Length == 0)
            throw new NetProtocolException("Snapshot chunk payload must not be empty.");

        reader.ExpectEnd();
        return new SnapshotChunkMessage(transferId, chunkIndex, data);
    }
}

/// <summary>Signals completion of a chunked world snapshot transfer with its expected CRC-32 checksum.</summary>
public sealed record SnapshotEndMessage(uint TransferId, uint Crc32)
{
    public void Write(NetBinaryWriter writer)
    {
        if (TransferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");
        writer.WriteUInt32(TransferId);
        writer.WriteUInt32(Crc32);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.SnapshotEnd, Write);

    public static SnapshotEndMessage Read(NetBinaryReader reader)
    {
        uint transferId = reader.ReadUInt32();
        if (transferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");
        uint crc32 = reader.ReadUInt32();
        reader.ExpectEnd();
        return new SnapshotEndMessage(transferId, crc32);
    }
}

/// <summary>
/// Pushes the server's authoritative <c>sv_</c> world rule values to clients on join and on live server changes.
/// </summary>
public sealed record CvarSyncMessage(IReadOnlyDictionary<string, string> ServerCvars)
{
    public const int MaxEntries = 512;
    public const int MaxNameLength = 64;
    public const int MaxValueLength = 128;

    public void Write(NetBinaryWriter writer)
    {
        if (ServerCvars.Count > MaxEntries)
            throw new NetProtocolException($"Cvar sync count {ServerCvars.Count} exceeds cap {MaxEntries}.");

        writer.WriteInt32(ServerCvars.Count);
        foreach (var (name, value) in ServerCvars.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new NetProtocolException("Synced cvar name must not be empty.");
            writer.WriteString(name, MaxNameLength);
            writer.WriteString(value ?? string.Empty, MaxValueLength);
        }
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.CvarSync, Write);

    public static CvarSyncMessage Read(NetBinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > MaxEntries)
            throw new NetProtocolException($"Cvar sync count {count} out of range 0..{MaxEntries}.");

        var map = new Dictionary<string, string>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string name = reader.ReadString(MaxNameLength);
            if (string.IsNullOrWhiteSpace(name))
                throw new NetProtocolException("Synced cvar name must not be empty.");
            string value = reader.ReadString(MaxValueLength);
            map[name] = value;
        }

        reader.ExpectEnd();
        return new CvarSyncMessage(map);
    }
}

/// <summary>Bundle of framed snapshot transfer messages produced by <see cref="WorldSnapshotChunker"/>.</summary>
public sealed record SnapshotTransfer(
    SnapshotBeginMessage Begin,
    IReadOnlyList<SnapshotChunkMessage> Chunks,
    SnapshotEndMessage End);

/// <summary>
/// Serializes a <see cref="WorldSnapshot"/> via <see cref="WorldSaveFormat"/> into bounded (&lt;= 16 KiB)
/// chunks with CRC-32 verification metadata so joining clients receive the complete world faithfully.
/// </summary>
public static class WorldSnapshotChunker
{
    /// <summary>Default maximum payload size per <see cref="SnapshotChunkMessage"/> (16 KiB).</summary>
    public const int DefaultChunkBytes = 16 * 1024;

    /// <summary>Hard upper limit for any single snapshot chunk payload (16 KiB).</summary>
    public const int MaxChunkBytes = 16 * 1024;

    /// <summary>Hard upper limit on a reassembled compressed world snapshot transfer (32 MiB).</summary>
    public const int MaxSnapshotBytes = 32 * 1024 * 1024;

    /// <summary>Maximum allowed number of chunks in a single snapshot transfer.</summary>
    public const int MaxChunkCount = 65536;

    /// <summary>Serializes <paramref name="snapshot"/> using <see cref="WorldSaveFormat.Write"/>.</summary>
    public static byte[] SerializeSnapshot(WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        using var ms = new MemoryStream();
        WorldSaveFormat.Write(ms, snapshot);
        byte[] bytes = ms.ToArray();
        if (bytes.Length == 0 || bytes.Length > MaxSnapshotBytes)
            throw new NetProtocolException($"Serialized world snapshot size {bytes.Length} exceeds limit {MaxSnapshotBytes}.");
        return bytes;
    }

    /// <summary>Deserializes a snapshot payload using <see cref="WorldSaveFormat.Read"/>, mapping save errors to <see cref="NetProtocolException"/>.</summary>
    public static WorldSnapshot DeserializeSnapshot(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0 || bytes.Length > MaxSnapshotBytes)
            throw new NetProtocolException($"Snapshot payload size {bytes.Length} out of range 1..{MaxSnapshotBytes}.");

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            return WorldSaveFormat.Read(ms);
        }
        catch (WorldSaveException ex)
        {
            throw new NetProtocolException($"Corrupt world snapshot payload: {ex.Message}", ex);
        }
    }

    /// <summary>Serializes <paramref name="snapshot"/> and slices it into bounded chunks.</summary>
    public static SnapshotTransfer CreateTransfer(
        uint transferId,
        WorldSnapshot snapshot,
        int chunkSizeBytes = DefaultChunkBytes)
    {
        byte[] serialized = SerializeSnapshot(snapshot);
        return CreateTransferFromBytes(transferId, serialized, chunkSizeBytes);
    }

    /// <summary>Slices already-serialized snapshot bytes into bounded chunks with CRC-32 header and trailer.</summary>
    public static SnapshotTransfer CreateTransferFromBytes(
        uint transferId,
        byte[] serializedBytes,
        int chunkSizeBytes = DefaultChunkBytes)
    {
        ArgumentNullException.ThrowIfNull(serializedBytes);
        if (transferId == 0)
            throw new ArgumentOutOfRangeException(nameof(transferId), "Transfer id must be non-zero.");
        if (chunkSizeBytes is < 1 or > MaxChunkBytes)
            throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes), chunkSizeBytes, $"Chunk size must be 1..{MaxChunkBytes} bytes.");
        if (serializedBytes.Length == 0 || serializedBytes.Length > MaxSnapshotBytes)
            throw new NetProtocolException($"Snapshot size {serializedBytes.Length} out of range 1..{MaxSnapshotBytes}.");

        int chunkCount = (serializedBytes.Length + chunkSizeBytes - 1) / chunkSizeBytes;
        if (chunkCount > MaxChunkCount)
            throw new NetProtocolException($"Snapshot requires {chunkCount} chunks, exceeding cap {MaxChunkCount}.");

        uint crc32 = NetCrc32.Compute(serializedBytes);
        var chunks = new SnapshotChunkMessage[chunkCount];
        for (int i = 0; i < chunkCount; i++)
        {
            int offset = i * chunkSizeBytes;
            int len = Math.Min(chunkSizeBytes, serializedBytes.Length - offset);
            byte[] slice = new byte[len];
            Buffer.BlockCopy(serializedBytes, offset, slice, 0, len);
            chunks[i] = new SnapshotChunkMessage(transferId, i, slice);
        }

        var begin = new SnapshotBeginMessage(transferId, serializedBytes.Length, chunkCount, crc32);
        var end = new SnapshotEndMessage(transferId, crc32);
        return new SnapshotTransfer(begin, chunks, end);
    }
}
