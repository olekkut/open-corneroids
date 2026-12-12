using System.Buffers.Binary;
using System.Numerics;
using OpenCorneroids.Simulation.Multiplayer;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class NetBinaryCodecTests
{
    [Fact]
    public void PrimitivesAndMathTypes_RoundTripAccurately()
    {
        var writer = new NetBinaryWriter();
        writer.WriteByte(0xAB);
        writer.WriteBool(false);
        writer.WriteBool(true);
        writer.WriteInt16(-12345);
        writer.WriteUInt16(54321);
        writer.WriteInt32(-987654321);
        writer.WriteUInt32(3456789012u);
        writer.WriteInt64(-1234567890123456789L);
        writer.WriteFloat(-42.75f);
        writer.WriteDouble(3.141592653589793);
        writer.WriteVector3(new Vector3(1.5f, -2.25f, 3.75f));
        writer.WriteQuaternion(new Quaternion(0.1f, -0.2f, 0.3f, 0.92736185f));
        writer.WriteInt3(new Int3(-10, 20, 300));
        writer.WriteString("", 16);
        writer.WriteString("Hello Corneroids — 🚀★", 32);
        writer.WriteBytes([], 64);
        writer.WriteBytes([1, 2, 3, 254, 255], 64);

        var reader = new NetBinaryReader(writer.ToArray());
        Assert.Equal((byte)0xAB, reader.ReadByte());
        Assert.False(reader.ReadBool());
        Assert.True(reader.ReadBool());
        Assert.Equal((short)-12345, reader.ReadInt16());
        Assert.Equal((ushort)54321, reader.ReadUInt16());
        Assert.Equal(-987654321, reader.ReadInt32());
        Assert.Equal(3456789012u, reader.ReadUInt32());
        Assert.Equal(-1234567890123456789L, reader.ReadInt64());
        Assert.Equal(-42.75f, reader.ReadFloat());
        Assert.Equal(3.141592653589793, reader.ReadDouble());
        Assert.Equal(new Vector3(1.5f, -2.25f, 3.75f), reader.ReadVector3());
        Assert.Equal(new Quaternion(0.1f, -0.2f, 0.3f, 0.92736185f), reader.ReadQuaternion());
        Assert.Equal(new Int3(-10, 20, 300), reader.ReadInt3());
        Assert.Equal("", reader.ReadString(16));
        Assert.Equal("Hello Corneroids — 🚀★", reader.ReadString(32));
        Assert.Empty(reader.ReadBytes(64));
        Assert.Equal(new byte[] { 1, 2, 3, 254, 255 }, reader.ReadBytes(64));
        Assert.True(reader.IsAtEnd);
        reader.ExpectEnd();
    }

    [Fact]
    public void Encoding_UsesLittleEndianByteOrder()
    {
        var writer = new NetBinaryWriter();
        writer.WriteUInt16(0x1234);
        writer.WriteInt32(0x01020304);

        byte[] bytes = writer.ToArray();
        Assert.Equal(new byte[] { 0x34, 0x12, 0x04, 0x03, 0x02, 0x01 }, bytes);
    }

    [Fact]
    public void PacketEnvelope_RoundTripsAllDefinedMessageTypes()
    {
        foreach (MessageType type in Enum.GetValues<MessageType>())
        {
            Assert.True(NetProtocol.IsKnownMessageType(type));

            byte[] packet = NetProtocol.EncodePacket(type, w => w.WriteInt32((int)type));
            MessageType decoded = NetProtocol.DecodeHeader(packet, out ReadOnlySpan<byte> payloadSpan);
            Assert.Equal(type, decoded);
            Assert.Equal(4, payloadSpan.Length);

            MessageType decodedMem = NetProtocol.DecodeHeader(packet.AsMemory(), out ReadOnlyMemory<byte> payloadMem);
            Assert.Equal(type, decodedMem);
            var reader = new NetBinaryReader(payloadMem);
            Assert.Equal((int)type, reader.ReadInt32());
            reader.ExpectEnd();
        }
    }

    [Fact]
    public void DecodeHeader_RejectsEmptyOversizedAndUnknownTypes()
    {
        Assert.Throws<NetProtocolException>(() => NetProtocol.DecodeHeader(ReadOnlySpan<byte>.Empty));

        byte[] oversized = new byte[NetProtocol.MaxPacketBytes + 1];
        oversized[0] = (byte)MessageType.Ping;
        Assert.Throws<NetProtocolException>(() => NetProtocol.DecodeHeader(oversized));

        Assert.Throws<NetProtocolException>(() => NetProtocol.DecodeHeader(new byte[] { 0x00 }));
        Assert.Throws<NetProtocolException>(() => NetProtocol.DecodeHeader(new byte[] { 0xFF }));
        Assert.Throws<NetProtocolException>(() => NetProtocol.EncodePacket((MessageType)0xFE));
    }

    [Fact]
    public void Writer_EnforcesMaxPacketBytes()
    {
        var maxWriter = new NetBinaryWriter(initialCapacity: 16, maxBytes: NetProtocol.MaxPacketBytes);
        maxWriter.WriteRawBytes(new byte[NetProtocol.MaxPacketBytes]);
        Assert.Equal(NetProtocol.MaxPacketBytes, maxWriter.Length);
        Assert.Throws<NetProtocolException>(() => maxWriter.WriteByte(1));

        var smallWriter = new NetBinaryWriter(initialCapacity: 4, maxBytes: 8);
        smallWriter.WriteInt64(12345L);
        Assert.Throws<NetProtocolException>(() => smallWriter.WriteByte(0));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void NonFiniteFloats_RejectedOnWriteAndRead(float bad)
    {
        var writer = new NetBinaryWriter();
        Assert.Throws<NetProtocolException>(() => writer.WriteFloat(bad));
        Assert.Throws<NetProtocolException>(() => writer.WriteVector3(new Vector3(bad, 0f, 0f)));
        Assert.Throws<NetProtocolException>(() => writer.WriteVector3(new Vector3(0f, bad, 0f)));
        Assert.Throws<NetProtocolException>(() => writer.WriteVector3(new Vector3(0f, 0f, bad)));
        Assert.Throws<NetProtocolException>(() => writer.WriteQuaternion(new Quaternion(bad, 0f, 0f, 1f)));
        Assert.Throws<NetProtocolException>(() => writer.WriteQuaternion(new Quaternion(0f, 0f, 0f, bad)));

        byte[] rawFloat = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(rawFloat, bad);
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(rawFloat).ReadFloat());

        byte[] rawVec = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(rawVec.AsSpan(4, 4), bad);
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(rawVec).ReadVector3());

        byte[] rawQuat = new byte[16];
        BinaryPrimitives.WriteSingleLittleEndian(rawQuat.AsSpan(12, 4), bad);
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(rawQuat).ReadQuaternion());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteDoubles_RejectedOnWriteAndRead(double bad)
    {
        var writer = new NetBinaryWriter();
        Assert.Throws<NetProtocolException>(() => writer.WriteDouble(bad));

        byte[] raw = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(raw, bad);
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(raw).ReadDouble());
    }

    [Fact]
    public void Reader_RejectsTruncatedPrimitivesAndVectors()
    {
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(Array.Empty<byte>()).ReadByte());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(Array.Empty<byte>()).ReadBool());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[1]).ReadInt16());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[1]).ReadUInt16());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[3]).ReadInt32());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[3]).ReadUInt32());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[7]).ReadInt64());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[3]).ReadFloat());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[7]).ReadDouble());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[11]).ReadVector3());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[15]).ReadQuaternion());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[11]).ReadInt3());
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[3]).ReadString(16));
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(new byte[3]).ReadBytes(16));
    }

    [Theory]
    [InlineData((byte)2)]
    [InlineData((byte)255)]
    public void Reader_RejectsInvalidBoolByte(byte raw)
    {
        var reader = new NetBinaryReader([raw]);
        Assert.Throws<NetProtocolException>(() => reader.ReadBool());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    [InlineData(1_000_000_000)]
    [InlineData(100)]
    public void Reader_RejectsNegativeHugeOrTruncatedDeclaredLengths_WithoutHugeAllocation(int declaredLength)
    {
        byte[] buf = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(buf, declaredLength);

        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(buf).ReadString(maxChars: 16));
        Assert.Throws<NetProtocolException>(() => new NetBinaryReader(buf).ReadBytes(maxLength: 64));
    }

    [Fact]
    public void Reader_RejectsInvalidUtf8AndOversizedCharLength()
    {
        // Invalid UTF-8 sequences (lone 0xFF, overlong 0xC0 0xAF, truncated 3-byte sequence)
        byte[][] badUtf8 =
        [
            [0xFF],
            [0x80],
            [0xC0, 0xAF],
            [0xE2, 0x82],
        ];

        foreach (byte[] rawUtf8 in badUtf8)
        {
            var writer = new NetBinaryWriter();
            writer.WriteInt32(rawUtf8.Length);
            writer.WriteRawBytes(rawUtf8);

            var reader = new NetBinaryReader(writer.ToArray());
            Assert.Throws<NetProtocolException>(() => reader.ReadString(maxChars: 16));
        }

        // Valid ASCII string whose char count (10) exceeds maxChars (5) while under byteCap (20)
        var longWriter = new NetBinaryWriter();
        longWriter.WriteString("0123456789", maxChars: 16);
        var longReader = new NetBinaryReader(longWriter.ToArray());
        Assert.Throws<NetProtocolException>(() => longReader.ReadString(maxChars: 5));
    }

    [Fact]
    public void Reader_ExpectEndRejectsTrailingBytes()
    {
        var reader = new NetBinaryReader([1, 2]);
        Assert.Equal((byte)1, reader.ReadByte());
        Assert.Throws<NetProtocolException>(() => reader.ExpectEnd());
    }

    [Fact]
    public void AllSessionMessages_RoundTripAndRejectInvalidDomains()
    {
        var hello = new ClientHelloMessage(NetProtocol.ProtocolVersion, "abc123def456", "PilotOne");
        Assert.Equal(hello, DecodePayload(hello.Encode(), MessageType.ClientHello, ClientHelloMessage.Read));

        var welcome = new ServerWelcomeMessage(
            AssignedPlayerId: 3,
            AssignedName: "PilotOne",
            ServerTick: 1234,
            ExistingPlayers: [new PlayerInfo(1, "Host"), new PlayerInfo(2, "Guest")]);
        var welcomeOut = DecodePayload(welcome.Encode(), MessageType.ServerWelcome, ServerWelcomeMessage.Read);
        Assert.Equal(welcome.AssignedPlayerId, welcomeOut.AssignedPlayerId);
        Assert.Equal(welcome.AssignedName, welcomeOut.AssignedName);
        Assert.Equal(welcome.ServerTick, welcomeOut.ServerTick);
        Assert.Equal(welcome.ExistingPlayers, welcomeOut.ExistingPlayers);

        var reject = new ServerRejectMessage(RejectReason.ItemsetMismatch, "Wrong pack");
        Assert.Equal(reject, DecodePayload(reject.Encode(), MessageType.ServerReject, ServerRejectMessage.Read));

        var joined = new PlayerJoinedMessage(4, "Miner");
        Assert.Equal(joined, DecodePayload(joined.Encode(), MessageType.PlayerJoined, PlayerJoinedMessage.Read));

        var left = new PlayerLeftMessage(4, "Miner", "Disconnected");
        Assert.Equal(left, DecodePayload(left.Encode(), MessageType.PlayerLeft, PlayerLeftMessage.Read));

        var chat = new ChatMessagePacket(4, "Miner", "Found iron!", IsSystem: false);
        Assert.Equal(chat, DecodePayload(chat.Encode(), MessageType.ChatMessage, ChatMessagePacket.Read));

        var kick = new KickNoticeMessage("AFK timeout");
        Assert.Equal(kick, DecodePayload(kick.Encode(), MessageType.KickNotice, KickNoticeMessage.Read));

        var ping = new PingMessage(42u, 98765L);
        Assert.Equal(ping, DecodePayload(ping.Encode(), MessageType.Ping, PingMessage.Read));

        var pong = new PongMessage(42u, 98765L);
        Assert.Equal(pong, DecodePayload(pong.Encode(), MessageType.Pong, PongMessage.Read));

        var board = new ScoreboardSyncMessage([
            new ScoreboardEntry(1, "Host", PingMs: 0, BlocksPlaced: 12, Deaths: 0),
            new ScoreboardEntry(2, "Guest", PingMs: 37, BlocksPlaced: 5, Deaths: 2),
        ]);
        var boardOut = DecodePayload(board.Encode(), MessageType.ScoreboardSync, ScoreboardSyncMessage.Read);
        Assert.Equal(board.Entries, boardOut.Entries);

        // Domain error: unknown RejectReason
        var badReject = new NetBinaryWriter();
        badReject.WriteByte(0x77);
        badReject.WriteString("bad", NetProtocol.MaxReasonLength);
        Assert.Throws<NetProtocolException>(() => ServerRejectMessage.Read(new NetBinaryReader(badReject.ToArray())));

        // Domain error: negative player id in PlayerJoined
        var badJoined = new NetBinaryWriter();
        badJoined.WriteInt32(0);
        badJoined.WriteString("Zero", NetProtocol.MaxPlayerNameLength);
        Assert.Throws<NetProtocolException>(() => PlayerJoinedMessage.Read(new NetBinaryReader(badJoined.ToArray())));

        // Domain error: scoreboard count > MaxSupportedPlayers
        var badBoard = new NetBinaryWriter();
        badBoard.WriteInt32(NetProtocol.MaxSupportedPlayers + 1);
        Assert.Throws<NetProtocolException>(() => ScoreboardSyncMessage.Read(new NetBinaryReader(badBoard.ToArray())));
    }

    static T DecodePayload<T>(byte[] packet, MessageType expectedType, Func<NetBinaryReader, T> read)
    {
        MessageType actual = NetProtocol.DecodeHeader(packet.AsMemory(), out ReadOnlyMemory<byte> payload);
        Assert.Equal(expectedType, actual);
        return read(new NetBinaryReader(payload));
    }
}
