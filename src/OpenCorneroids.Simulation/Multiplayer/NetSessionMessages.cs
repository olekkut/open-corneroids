// Ours: multiplayer session message definitions, sanitization rules, and binary codecs (Godot-free).

using System.Text;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Sanitization and deduplication rules shared by <see cref="ServerSession"/> and <see cref="ClientSession"/>.</summary>
public static class NetSessionRules
{
    /// <summary>
    /// Strips control characters and unsafe config delimiters (<c>;</c>, <c>"</c>), trims whitespace,
    /// caps length to <see cref="NetProtocol.MaxPlayerNameLength"/>, and falls back to
    /// <see cref="NetProtocol.DefaultPlayerName"/> if empty.
    /// </summary>
    public static string SanitizePlayerName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return NetProtocol.DefaultPlayerName;

        var sb = new StringBuilder(Math.Min(rawName.Length, NetProtocol.MaxPlayerNameLength));
        foreach (char c in rawName)
        {
            if (char.IsControl(c) || c == ';' || c == '"')
                continue;
            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        if (cleaned.Length > NetProtocol.MaxPlayerNameLength)
            cleaned = cleaned[..NetProtocol.MaxPlayerNameLength].TrimEnd();

        return cleaned.Length == 0 ? NetProtocol.DefaultPlayerName : cleaned;
    }

    /// <summary>
    /// Returns a unique display name (case-insensitive) within <see cref="NetProtocol.MaxPlayerNameLength"/>,
    /// appending <c>" (2)"</c>, <c>" (3)"</c>, etc. when <paramref name="sanitizedBaseName"/> is already in use.
    /// </summary>
    public static string DeduplicatePlayerName(string sanitizedBaseName, IEnumerable<string> existingNames)
    {
        string baseName = SanitizePlayerName(sanitizedBaseName);
        var used = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(baseName))
            return baseName;

        for (int suffixNum = 2; suffixNum < 10_000; suffixNum++)
        {
            string suffix = $" ({suffixNum})";
            int maxBaseLen = Math.Max(1, NetProtocol.MaxPlayerNameLength - suffix.Length);
            string prefix = baseName.Length <= maxBaseLen
                ? baseName
                : baseName[..maxBaseLen].TrimEnd();
            if (prefix.Length == 0)
                prefix = "P";

            string candidate = prefix + suffix;
            if (!used.Contains(candidate))
                return candidate;
        }

        throw new InvalidOperationException("Unable to allocate a unique player name.");
    }

    /// <summary>
    /// Sanitizes chat text by flattening line breaks/tabs to spaces, dropping other control characters,
    /// trimming whitespace, and truncating to <see cref="NetProtocol.MaxChatLength"/>.
    /// </summary>
    public static string SanitizeChatText(string? rawText) =>
        SanitizeSingleLine(rawText, NetProtocol.MaxChatLength);

    /// <summary>
    /// Sanitizes a disconnect, reject, or kick reason to a single line capped at
    /// <see cref="NetProtocol.MaxReasonLength"/> characters.
    /// </summary>
    public static string SanitizeReason(string? rawReason) =>
        SanitizeSingleLine(rawReason, NetProtocol.MaxReasonLength);

    static string SanitizeSingleLine(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(input.Length, maxLength));
        foreach (char c in input)
        {
            if (c is '\r' or '\n' or '\t')
            {
                sb.Append(' ');
                continue;
            }
            if (char.IsControl(c))
                continue;
            sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        if (cleaned.Length > maxLength)
            cleaned = cleaned[..maxLength].TrimEnd();

        return cleaned;
    }
}

/// <summary>Public identity summary of a connected player.</summary>
public readonly record struct PlayerInfo(int PlayerId, string Name)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteInt32(PlayerId);
        writer.WriteString(Name, NetProtocol.MaxPlayerNameLength);
    }

    public static PlayerInfo Read(NetBinaryReader reader)
    {
        int id = reader.ReadInt32();
        if (id <= 0)
            throw new NetProtocolException($"Invalid player id: {id}.");
        string name = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        if (string.IsNullOrWhiteSpace(name))
            throw new NetProtocolException("Player name in roster entry must not be empty.");
        return new PlayerInfo(id, name);
    }
}

/// <summary>Initial handshake message sent by a joining client immediately after transport connection.</summary>
public sealed record ClientHelloMessage(ushort ProtocolVersion, string ItemsetHash, string PlayerName)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteUInt16(ProtocolVersion);
        writer.WriteString(ItemsetHash, NetProtocol.MaxItemsetHashLength);
        writer.WriteString(PlayerName, NetProtocol.MaxPlayerNameLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ClientHello, Write);

    public static ClientHelloMessage Read(NetBinaryReader reader)
    {
        ushort version = reader.ReadUInt16();
        string itemsetHash = reader.ReadString(NetProtocol.MaxItemsetHashLength);
        string playerName = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        reader.ExpectEnd();
        return new ClientHelloMessage(version, itemsetHash, playerName);
    }
}

/// <summary>Handshake acceptance sent by the server assigning player ID, unique name, tick, and current roster.</summary>
public sealed record ServerWelcomeMessage(
    int AssignedPlayerId,
    string AssignedName,
    long ServerTick,
    IReadOnlyList<PlayerInfo> ExistingPlayers)
{
    public void Write(NetBinaryWriter writer)
    {
        if (AssignedPlayerId <= 0)
            throw new NetProtocolException($"Invalid assigned player id: {AssignedPlayerId}.");
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");
        if (ExistingPlayers.Count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Existing player count {ExistingPlayers.Count} exceeds cap {NetProtocol.MaxSupportedPlayers}.");

        writer.WriteInt32(AssignedPlayerId);
        writer.WriteString(AssignedName, NetProtocol.MaxPlayerNameLength);
        writer.WriteInt64(ServerTick);
        writer.WriteInt32(ExistingPlayers.Count);
        for (int i = 0; i < ExistingPlayers.Count; i++)
            ExistingPlayers[i].Write(writer);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ServerWelcome, Write);

    public static ServerWelcomeMessage Read(NetBinaryReader reader)
    {
        int assignedId = reader.ReadInt32();
        if (assignedId <= 0)
            throw new NetProtocolException($"Invalid assigned player id: {assignedId}.");

        string assignedName = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        if (string.IsNullOrWhiteSpace(assignedName))
            throw new NetProtocolException("Assigned player name must not be empty.");

        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");

        int count = reader.ReadInt32();
        if (count < 0 || count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Existing player count {count} out of range 0..{NetProtocol.MaxSupportedPlayers}.");

        var existing = count == 0 ? Array.Empty<PlayerInfo>() : new PlayerInfo[count];
        for (int i = 0; i < count; i++)
            existing[i] = PlayerInfo.Read(reader);

        reader.ExpectEnd();
        return new ServerWelcomeMessage(assignedId, assignedName, serverTick, existing);
    }
}

/// <summary>Handshake rejection sent by the server before disconnecting the peer.</summary>
public sealed record ServerRejectMessage(RejectReason Reason, string Detail)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteByte((byte)Reason);
        writer.WriteString(Detail, NetProtocol.MaxReasonLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ServerReject, Write);

    public static ServerRejectMessage Read(NetBinaryReader reader)
    {
        var reason = (RejectReason)reader.ReadByte();
        if (!NetProtocol.IsKnownRejectReason(reason))
            throw new NetProtocolException($"Unknown reject reason code 0x{(byte)reason:X2}.");

        string detail = reader.ReadString(NetProtocol.MaxReasonLength);
        reader.ExpectEnd();
        return new ServerRejectMessage(reason, detail);
    }
}

/// <summary>Broadcast to existing players when a new player finishes handshake and joins the session.</summary>
public sealed record PlayerJoinedMessage(int PlayerId, string Name)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid player id: {PlayerId}.");
        writer.WriteInt32(PlayerId);
        writer.WriteString(Name, NetProtocol.MaxPlayerNameLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerJoined, Write);

    public static PlayerJoinedMessage Read(NetBinaryReader reader)
    {
        var info = PlayerInfo.Read(reader);
        reader.ExpectEnd();
        return new PlayerJoinedMessage(info.PlayerId, info.Name);
    }
}

/// <summary>Broadcast to remaining players when a player disconnects, times out, or is kicked.</summary>
public sealed record PlayerLeftMessage(int PlayerId, string Name, string Reason)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid player id: {PlayerId}.");
        writer.WriteInt32(PlayerId);
        writer.WriteString(Name, NetProtocol.MaxPlayerNameLength);
        writer.WriteString(Reason, NetProtocol.MaxReasonLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerLeft, Write);

    public static PlayerLeftMessage Read(NetBinaryReader reader)
    {
        int id = reader.ReadInt32();
        if (id <= 0)
            throw new NetProtocolException($"Invalid player id: {id}.");
        string name = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        string reason = reader.ReadString(NetProtocol.MaxReasonLength);
        reader.ExpectEnd();
        return new PlayerLeftMessage(id, name, reason);
    }
}

/// <summary>
/// Multiplayer chat message (opened with Enter, as in the original).
/// When sent by a client, the server overwrites sender identity authoritatively before broadcasting.
/// </summary>
public sealed record ChatMessagePacket(int SenderPlayerId, string SenderName, string Text, bool IsSystem)
{
    public void Write(NetBinaryWriter writer)
    {
        if (SenderPlayerId < 0)
            throw new NetProtocolException($"Invalid chat sender player id: {SenderPlayerId}.");
        writer.WriteInt32(SenderPlayerId);
        writer.WriteString(SenderName, NetProtocol.MaxPlayerNameLength);
        writer.WriteString(Text, NetProtocol.MaxChatLength);
        writer.WriteBool(IsSystem);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ChatMessage, Write);

    public static ChatMessagePacket Read(NetBinaryReader reader)
    {
        int senderId = reader.ReadInt32();
        if (senderId < 0)
            throw new NetProtocolException($"Invalid chat sender player id: {senderId}.");
        string senderName = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        string text = reader.ReadString(NetProtocol.MaxChatLength);
        bool isSystem = reader.ReadBool();
        reader.ExpectEnd();
        return new ChatMessagePacket(senderId, senderName, text, isSystem);
    }
}

/// <summary>Explicit kick notice delivered to a player before the server terminates their connection.</summary>
public sealed record KickNoticeMessage(string Reason)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteString(Reason, NetProtocol.MaxReasonLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.KickNotice, Write);

    public static KickNoticeMessage Read(NetBinaryReader reader)
    {
        string reason = reader.ReadString(NetProtocol.MaxReasonLength);
        reader.ExpectEnd();
        return new KickNoticeMessage(reason);
    }
}

/// <summary>RTT probe message; receiver responds immediately with <see cref="PongMessage"/> echoing both fields.</summary>
public sealed record PingMessage(uint Sequence, long TimestampMs)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteUInt32(Sequence);
        writer.WriteInt64(TimestampMs);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.Ping, Write);

    public static PingMessage Read(NetBinaryReader reader)
    {
        uint sequence = reader.ReadUInt32();
        long timestampMs = reader.ReadInt64();
        reader.ExpectEnd();
        return new PingMessage(sequence, timestampMs);
    }
}

/// <summary>RTT reply echoing the sequence and timestamp from the corresponding <see cref="PingMessage"/>.</summary>
public sealed record PongMessage(uint Sequence, long EchoedTimestampMs)
{
    public void Write(NetBinaryWriter writer)
    {
        writer.WriteUInt32(Sequence);
        writer.WriteInt64(EchoedTimestampMs);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.Pong, Write);

    public static PongMessage Read(NetBinaryReader reader)
    {
        uint sequence = reader.ReadUInt32();
        long echoedMs = reader.ReadInt64();
        reader.ExpectEnd();
        return new PongMessage(sequence, echoedMs);
    }
}

/// <summary>Single row of the multiplayer scoreboard (displayed while Tab is held, as in the original).</summary>
public readonly record struct ScoreboardEntry(int PlayerId, string Name, int PingMs, int BlocksPlaced, int Deaths)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid scoreboard player id: {PlayerId}.");
        if (PingMs < 0)
            throw new NetProtocolException($"Invalid ping value: {PingMs}.");
        if (BlocksPlaced < 0)
            throw new NetProtocolException($"Invalid blocks-placed count: {BlocksPlaced}.");
        if (Deaths < 0)
            throw new NetProtocolException($"Invalid death count: {Deaths}.");

        writer.WriteInt32(PlayerId);
        writer.WriteString(Name, NetProtocol.MaxPlayerNameLength);
        writer.WriteInt32(PingMs);
        writer.WriteInt32(BlocksPlaced);
        writer.WriteInt32(Deaths);
    }

    public static ScoreboardEntry Read(NetBinaryReader reader)
    {
        int id = reader.ReadInt32();
        if (id <= 0)
            throw new NetProtocolException($"Invalid scoreboard player id: {id}.");
        string name = reader.ReadString(NetProtocol.MaxPlayerNameLength);
        if (string.IsNullOrWhiteSpace(name))
            throw new NetProtocolException("Scoreboard player name must not be empty.");
        int pingMs = reader.ReadInt32();
        if (pingMs < 0)
            throw new NetProtocolException($"Invalid ping value: {pingMs}.");
        int blocksPlaced = reader.ReadInt32();
        if (blocksPlaced < 0)
            throw new NetProtocolException($"Invalid blocks-placed count: {blocksPlaced}.");
        int deaths = reader.ReadInt32();
        if (deaths < 0)
            throw new NetProtocolException($"Invalid death count: {deaths}.");

        return new ScoreboardEntry(id, name, pingMs, blocksPlaced, deaths);
    }
}

/// <summary>Authoritative scoreboard snapshot broadcast by the server.</summary>
public sealed record ScoreboardSyncMessage(IReadOnlyList<ScoreboardEntry> Entries)
{
    public void Write(NetBinaryWriter writer)
    {
        if (Entries.Count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Scoreboard entry count {Entries.Count} exceeds cap {NetProtocol.MaxSupportedPlayers}.");

        writer.WriteInt32(Entries.Count);
        for (int i = 0; i < Entries.Count; i++)
            Entries[i].Write(writer);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ScoreboardSync, Write);

    public static ScoreboardSyncMessage Read(NetBinaryReader reader)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Scoreboard entry count {count} out of range 0..{NetProtocol.MaxSupportedPlayers}.");

        var entries = count == 0 ? Array.Empty<ScoreboardEntry>() : new ScoreboardEntry[count];
        for (int i = 0; i < count; i++)
            entries[i] = ScoreboardEntry.Read(reader);

        reader.ExpectEnd();
        return new ScoreboardSyncMessage(entries);
    }
}
