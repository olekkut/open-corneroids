// Ours: Godot-free multiplayer wire protocol constants, channels, message IDs, and framing helpers.

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Delivery reliability channel for multiplayer packets.</summary>
public enum NetChannel : byte
{
    /// <summary>Guaranteed in-order delivery (handshake, chat, block edits, snapshots, containers).</summary>
    Reliable = 0,

    /// <summary>Best-effort low-latency delivery (pings, high-rate movement/motion updates).</summary>
    Unreliable = 1,
}

/// <summary>
/// Wire message identifiers placed in the 1-byte packet envelope header.
/// Session/control messages occupy 0x01..0x1F; world-sync ranges are reserved starting at 0x20.
/// </summary>
public enum MessageType : byte
{
    // ---- Session, handshake, and control (0x01..0x1F) ----

    ClientHello = 0x01,
    ServerWelcome = 0x02,
    ServerReject = 0x03,
    PlayerJoined = 0x04,
    PlayerLeft = 0x05,
    ChatMessage = 0x06,
    KickNotice = 0x07,
    Ping = 0x08,
    Pong = 0x09,
    ScoreboardSync = 0x0A,

    // ---- World snapshot and server rules (0x20..0x2F, reserved for world sync) ----

    SnapshotBegin = 0x20,
    SnapshotChunk = 0x21,
    SnapshotEnd = 0x22,
    CvarSync = 0x23,

    // ---- Blocks and ships (0x30..0x3F, reserved for world sync) ----

    BlockPlaceRequest = 0x30,
    BlockRemoveRequest = 0x31,
    BlockDelta = 0x32,
    ShipMotion = 0x33,

    // ---- Players and combat state (0x40..0x4F, reserved for world sync) ----

    PlayerInput = 0x40,
    PlayerStateBatch = 0x41,
    PlayerDamage = 0x42,
    PlayerDeath = 0x43,
    PlayerRespawn = 0x44,

    // ---- Dynamic entities (0x50..0x5F, reserved for world sync) ----

    FloatingItemSync = 0x50,
    ProjectileSpawn = 0x51,
    ProjectileHit = 0x52,
    CreatureSync = 0x53,

    // ---- Containers and ship consoles (0x60..0x6F, reserved for world sync) ----

    ContainerOpenRequest = 0x60,
    /// <summary>Container full-contents push on open and on change with last-write-wins semantics, as in the original.</summary>
    ContainerSync = 0x61,
    ContainerClose = 0x62,
    ConsoleSeatRequest = 0x63,
    ConsoleSeatState = 0x64,
}

/// <summary>Reason why a server rejected a client's handshake or connection.</summary>
public enum RejectReason : byte
{
    ProtocolMismatch = 1,
    ItemsetMismatch = 2,
    ServerFull = 3,
    InvalidName = 4,
    Kicked = 5,
    MalformedPacket = 6,
    ServerShuttingDown = 7,
    Other = 255,
}

/// <summary>Thrown when encoding or decoding encounters a malformed, truncated, non-finite, or oversized packet.</summary>
public sealed class NetProtocolException : Exception
{
    public NetProtocolException(string message) : base(message) { }

    public NetProtocolException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>Protocol version, standardized limits, message classification, and packet envelope helpers.</summary>
public static class NetProtocol
{
    /// <summary>Current wire protocol version validated during the handshake.</summary>
    public const ushort ProtocolVersion = 1;

    /// <summary>Standardized default UDP port for hosting and joining.</summary>
    public const int DefaultPort = 25712;

    /// <summary>Lowest valid non-privileged listen port.</summary>
    public const int MinPort = 1024;

    /// <summary>Highest valid UDP port.</summary>
    public const int MaxPort = 65535;

    /// <summary>Maximum allowed byte length of a single encoded packet including the 1-byte header.</summary>
    public const int MaxPacketBytes = 65536;

    /// <summary>Size of the leading packet envelope header ([MessageType (1 B)]).</summary>
    public const int HeaderBytes = 1;

    /// <summary>Maximum character length of a player display name.</summary>
    public const int MaxPlayerNameLength = 24;

    /// <summary>Maximum character length of a single chat message.</summary>
    public const int MaxChatLength = 240;

    /// <summary>Maximum character length of an itemset fingerprint/hash string.</summary>
    public const int MaxItemsetHashLength = 128;

    /// <summary>Maximum character length of a disconnect, reject, or kick reason.</summary>
    public const int MaxReasonLength = 200;

    /// <summary>Default maximum player capacity for a hosted session.</summary>
    public const int DefaultMaxPlayers = 8;

    /// <summary>Minimum allowed max-players setting.</summary>
    public const int MinMaxPlayers = 1;

    /// <summary>Upper bound on concurrent players supported by protocol arrays.</summary>
    public const int MaxSupportedPlayers = 32;

    /// <summary>Fallback player name used when a requested name is empty after sanitization.</summary>
    public const string DefaultPlayerName = "Astronaut";

    /// <summary>Returns true if <paramref name="type"/> is a defined <see cref="MessageType"/> value.</summary>
    public static bool IsKnownMessageType(MessageType type) => type switch
    {
        MessageType.ClientHello or
        MessageType.ServerWelcome or
        MessageType.ServerReject or
        MessageType.PlayerJoined or
        MessageType.PlayerLeft or
        MessageType.ChatMessage or
        MessageType.KickNotice or
        MessageType.Ping or
        MessageType.Pong or
        MessageType.ScoreboardSync or
        MessageType.SnapshotBegin or
        MessageType.SnapshotChunk or
        MessageType.SnapshotEnd or
        MessageType.CvarSync or
        MessageType.BlockPlaceRequest or
        MessageType.BlockRemoveRequest or
        MessageType.BlockDelta or
        MessageType.ShipMotion or
        MessageType.PlayerInput or
        MessageType.PlayerStateBatch or
        MessageType.PlayerDamage or
        MessageType.PlayerDeath or
        MessageType.PlayerRespawn or
        MessageType.FloatingItemSync or
        MessageType.ProjectileSpawn or
        MessageType.ProjectileHit or
        MessageType.CreatureSync or
        MessageType.ContainerOpenRequest or
        MessageType.ContainerSync or
        MessageType.ContainerClose or
        MessageType.ConsoleSeatRequest or
        MessageType.ConsoleSeatState => true,
        _ => false,
    };

    /// <summary>Returns true if <paramref name="type"/> belongs to the session/control layer (0x01..0x1F).</summary>
    public static bool IsSessionMessage(MessageType type) => type switch
    {
        MessageType.ClientHello or
        MessageType.ServerWelcome or
        MessageType.ServerReject or
        MessageType.PlayerJoined or
        MessageType.PlayerLeft or
        MessageType.ChatMessage or
        MessageType.KickNotice or
        MessageType.Ping or
        MessageType.Pong or
        MessageType.ScoreboardSync => true,
        _ => false,
    };

    /// <summary>Returns true if <paramref name="reason"/> is a defined <see cref="RejectReason"/> value.</summary>
    public static bool IsKnownRejectReason(RejectReason reason) => reason switch
    {
        RejectReason.ProtocolMismatch or
        RejectReason.ItemsetMismatch or
        RejectReason.ServerFull or
        RejectReason.InvalidName or
        RejectReason.Kicked or
        RejectReason.MalformedPacket or
        RejectReason.ServerShuttingDown or
        RejectReason.Other => true,
        _ => false,
    };

    /// <summary>
    /// Encodes a framed packet <c>[MessageType (1 B)][Payload...]</c>, enforcing <see cref="MaxPacketBytes"/>.
    /// </summary>
    public static byte[] EncodePacket(MessageType type, Action<NetBinaryWriter>? writePayload = null)
    {
        if (!IsKnownMessageType(type))
            throw new NetProtocolException($"Unknown message type 0x{(byte)type:X2}.");

        var writer = new NetBinaryWriter(initialCapacity: 64, maxBytes: MaxPacketBytes);
        writer.WriteByte((byte)type);
        writePayload?.Invoke(writer);
        return writer.ToArray();
    }

    /// <summary>
    /// Validates a packet envelope and returns its <see cref="MessageType"/>.
    /// Throws <see cref="NetProtocolException"/> for empty, oversized, or unknown-type packets.
    /// </summary>
    public static MessageType DecodeHeader(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < HeaderBytes)
            throw new NetProtocolException("Packet is empty.");

        if (packet.Length > MaxPacketBytes)
            throw new NetProtocolException($"Packet length {packet.Length} exceeds maximum {MaxPacketBytes} bytes.");

        var type = (MessageType)packet[0];
        if (!IsKnownMessageType(type))
            throw new NetProtocolException($"Unknown message type 0x{packet[0]:X2}.");

        return type;
    }

    /// <summary>
    /// Validates a packet envelope, returns its <see cref="MessageType"/>, and slices the remaining payload bytes.
    /// </summary>
    public static MessageType DecodeHeader(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> payload)
    {
        var type = DecodeHeader(packet);
        payload = packet[HeaderBytes..];
        return type;
    }

    /// <summary>
    /// Validates a packet envelope, returns its <see cref="MessageType"/>, and slices the remaining payload memory.
    /// </summary>
    public static MessageType DecodeHeader(ReadOnlyMemory<byte> packet, out ReadOnlyMemory<byte> payload)
    {
        var type = DecodeHeader(packet.Span);
        payload = packet[HeaderBytes..];
        return type;
    }
}
