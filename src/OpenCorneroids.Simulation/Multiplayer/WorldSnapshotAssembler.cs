// Ours: hardened client-side chunked WorldSnapshot reassembler with strict bounds and CRC-32 validation (Godot-free).

using OpenCorneroids.Simulation.Persistence;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Reassembles <see cref="SnapshotBeginMessage"/>, <see cref="SnapshotChunkMessage"/>, and
/// <see cref="SnapshotEndMessage"/> packets into a validated <see cref="WorldSnapshot"/>.
/// Handles out-of-order and identical duplicate chunks safely while rejecting corrupt, truncated,
/// conflicting, or oversized transfers with <see cref="NetProtocolException"/>.
/// </summary>
public sealed class WorldSnapshotAssembler
{
    public const int DefaultMaxSnapshotBytes = WorldSnapshotChunker.MaxSnapshotBytes;

    readonly int _maxSnapshotBytes;
    readonly int _maxChunkBytes;

    byte[]?[]? _chunks;
    uint _expectedCrc32;

    public WorldSnapshotAssembler(
        int maxSnapshotBytes = DefaultMaxSnapshotBytes,
        int maxChunkBytes = WorldSnapshotChunker.MaxChunkBytes)
    {
        if (maxSnapshotBytes is < 1 or > WorldSnapshotChunker.MaxSnapshotBytes)
            throw new ArgumentOutOfRangeException(nameof(maxSnapshotBytes));
        if (maxChunkBytes is < 1 or > WorldSnapshotChunker.MaxChunkBytes)
            throw new ArgumentOutOfRangeException(nameof(maxChunkBytes));

        _maxSnapshotBytes = maxSnapshotBytes;
        _maxChunkBytes = maxChunkBytes;
    }

    public bool InProgress => _chunks is not null;

    public uint ActiveTransferId { get; private set; }

    public int ExpectedBytes { get; private set; }

    public int ExpectedChunks { get; private set; }

    public int ReceivedChunks { get; private set; }

    public int ReceivedBytes { get; private set; }

    public float Progress => ExpectedChunks > 0 ? Math.Clamp((float)ReceivedChunks / ExpectedChunks, 0f, 1f) : 0f;

    public void Begin(SnapshotBeginMessage begin)
    {
        ArgumentNullException.ThrowIfNull(begin);
        Reset();

        if (begin.TransferId == 0)
            throw new NetProtocolException("Snapshot transfer id must be non-zero.");
        if (begin.TotalBytes <= 0 || begin.TotalBytes > _maxSnapshotBytes)
            throw new NetProtocolException($"Snapshot total bytes {begin.TotalBytes} exceeds limit {_maxSnapshotBytes}.");
        if (begin.ChunkCount <= 0 || begin.ChunkCount > WorldSnapshotChunker.MaxChunkCount || begin.ChunkCount > begin.TotalBytes)
            throw new NetProtocolException($"Snapshot chunk count {begin.ChunkCount} is invalid for {begin.TotalBytes} bytes.");
        if ((long)begin.ChunkCount * _maxChunkBytes < begin.TotalBytes)
            throw new NetProtocolException($"Snapshot chunk count {begin.ChunkCount} cannot hold {begin.TotalBytes} bytes at {_maxChunkBytes} B/chunk.");

        ActiveTransferId = begin.TransferId;
        ExpectedBytes = begin.TotalBytes;
        ExpectedChunks = begin.ChunkCount;
        _expectedCrc32 = begin.Crc32;
        _chunks = new byte[]?[begin.ChunkCount];
    }

    public void AddChunk(SnapshotChunkMessage chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        if (_chunks is null || chunk.TransferId != ActiveTransferId)
            throw new NetProtocolException($"Received snapshot chunk for unexpected transfer {chunk.TransferId}.");
        if (chunk.ChunkIndex < 0 || chunk.ChunkIndex >= ExpectedChunks)
            throw new NetProtocolException($"Snapshot chunk index {chunk.ChunkIndex} out of range 0..{ExpectedChunks - 1}.");
        if (chunk.Data is null || chunk.Data.Length == 0 || chunk.Data.Length > _maxChunkBytes)
            throw new NetProtocolException($"Snapshot chunk length must be 1..{_maxChunkBytes} bytes.");

        byte[]? existing = _chunks[chunk.ChunkIndex];
        if (existing is not null)
        {
            if (existing.AsSpan().SequenceEqual(chunk.Data))
                return;
            Reset();
            throw new NetProtocolException($"Conflicting duplicate data for snapshot chunk {chunk.ChunkIndex}.");
        }

        if ((long)ReceivedBytes + chunk.Data.Length > ExpectedBytes)
        {
            Reset();
            throw new NetProtocolException($"Snapshot received bytes exceed declared total {ExpectedBytes}.");
        }

        _chunks[chunk.ChunkIndex] = (byte[])chunk.Data.Clone();
        ReceivedChunks++;
        ReceivedBytes += chunk.Data.Length;
    }

    /// <summary>Finalizes the transfer, verifies completeness and CRC-32, and returns the raw serialized bytes.</summary>
    public byte[] CompleteRaw(SnapshotEndMessage end)
    {
        ArgumentNullException.ThrowIfNull(end);

        if (_chunks is null || end.TransferId != ActiveTransferId)
        {
            Reset();
            throw new NetProtocolException($"Received SnapshotEnd for unexpected transfer {end.TransferId}.");
        }

        if (end.Crc32 != _expectedCrc32)
        {
            Reset();
            throw new NetProtocolException("SnapshotEnd CRC-32 does not match SnapshotBegin CRC-32.");
        }

        if (ReceivedChunks != ExpectedChunks || ReceivedBytes != ExpectedBytes)
        {
            int gotChunks = ReceivedChunks;
            int needChunks = ExpectedChunks;
            int gotBytes = ReceivedBytes;
            int needBytes = ExpectedBytes;
            Reset();
            throw new NetProtocolException(
                $"Incomplete snapshot transfer: received {gotChunks}/{needChunks} chunks ({gotBytes}/{needBytes} bytes).");
        }

        byte[] assembled = new byte[ExpectedBytes];
        int offset = 0;
        for (int i = 0; i < ExpectedChunks; i++)
        {
            byte[] part = _chunks[i]!;
            Buffer.BlockCopy(part, 0, assembled, offset, part.Length);
            offset += part.Length;
        }

        uint actualCrc = NetCrc32.Compute(assembled);
        uint expectedCrc = _expectedCrc32;
        Reset();

        if (actualCrc != expectedCrc)
            throw new NetProtocolException($"Snapshot CRC-32 mismatch: expected 0x{expectedCrc:X8}, computed 0x{actualCrc:X8}.");

        return assembled;
    }

    /// <summary>Finalizes the transfer, verifies CRC-32, and parses the <see cref="WorldSnapshot"/>.</summary>
    public WorldSnapshot Complete(SnapshotEndMessage end)
    {
        byte[] raw = CompleteRaw(end);
        return WorldSnapshotChunker.DeserializeSnapshot(raw);
    }

    public void Reset()
    {
        _chunks = null;
        ActiveTransferId = 0;
        ExpectedBytes = 0;
        ExpectedChunks = 0;
        ReceivedChunks = 0;
        ReceivedBytes = 0;
        _expectedCrc32 = 0;
    }
}
