// Ours: binary wire message definitions for authoritative world deltas, motion, combat, containers, and seats (Godot-free).

using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Creatures;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Grid coordinate key identifying a block (container or console) on either the static world (GridId 0) or a ship (GridId &gt; 0).</summary>
public readonly record struct GridCellKey(int GridId, Int3 Cell);

/// <summary>Grid identifier conventions shared across world delta messages.</summary>
public static class NetWorldIds
{
    /// <summary>Grid identifier representing the static world grid.</summary>
    public const int StaticWorldGridId = 0;

    /// <summary>Grid identifier representing free world space (used by free-flying creatures or non-block projectile hits).</summary>
    public const int FreeSpaceGridId = -1;

    /// <summary>Maximum floating item deltas carried in a single batch packet.</summary>
    public const int MaxFloatingItemsPerBatch = 256;

    /// <summary>Maximum creature states carried in a single batch packet.</summary>
    public const int MaxCreaturesPerBatch = 256;

    /// <summary>Maximum character length for damage source labels.</summary>
    public const int MaxDamageSourceLength = 64;

    /// <summary>Maximum character length for death cause labels.</summary>
    public const int MaxDeathCauseLength = 128;
}

// ---- Blocks ----

/// <summary>Client request to place a block at <see cref="Cell"/> on <see cref="GridId"/> (0 = static world, &gt; 0 = ship).</summary>
public sealed record BlockPlaceRequestMessage(int GridId, Int3 Cell, int BlockId, int Orientation)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        if (BlockId < 0)
            throw new NetProtocolException($"Invalid block id for placement: {BlockId}.");
        if (!Shapes.Orientation.IsValidIndex(Orientation))
            throw new NetProtocolException($"Invalid block orientation: {Orientation}.");

        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
        writer.WriteInt32(BlockId);
        writer.WriteByte((byte)Orientation);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.BlockPlaceRequest, Write);

    public static BlockPlaceRequestMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        int blockId = reader.ReadInt32();
        if (blockId < 0)
            throw new NetProtocolException($"Invalid block id for placement: {blockId}.");
        int orientation = reader.ReadByte();
        if (!Shapes.Orientation.IsValidIndex(orientation))
            throw new NetProtocolException($"Invalid block orientation: {orientation}.");

        reader.ExpectEnd();
        return new BlockPlaceRequestMessage(gridId, cell, blockId, orientation);
    }
}

/// <summary>Client request to remove/mine the block at <see cref="Cell"/> on <see cref="GridId"/>.</summary>
public sealed record BlockRemoveRequestMessage(int GridId, Int3 Cell)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.BlockRemoveRequest, Write);

    public static BlockRemoveRequestMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        reader.ExpectEnd();
        return new BlockRemoveRequestMessage(gridId, cell);
    }
}

/// <summary>
/// Server-authoritative block change broadcast to all clients.
/// <see cref="BlockId"/> equals <see cref="WorldSnapshot.AirBlockId"/> (-1) when a block was removed.
/// </summary>
public sealed record BlockDeltaMessage(
    int GridId,
    Int3 Cell,
    int BlockId,
    int Orientation,
    int ActorPlayerId,
    long ServerTick)
{
    public bool IsRemoval => BlockId == WorldSnapshot.AirBlockId;

    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        if (BlockId < WorldSnapshot.AirBlockId)
            throw new NetProtocolException($"Invalid block id: {BlockId}.");
        if (!Shapes.Orientation.IsValidIndex(Orientation))
            throw new NetProtocolException($"Invalid block orientation: {Orientation}.");
        if (ActorPlayerId < 0)
            throw new NetProtocolException($"Invalid actor player id: {ActorPlayerId}.");
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");

        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
        writer.WriteInt32(BlockId);
        writer.WriteByte((byte)Orientation);
        writer.WriteInt32(ActorPlayerId);
        writer.WriteInt64(ServerTick);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.BlockDelta, Write);

    public static BlockDeltaMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        int blockId = reader.ReadInt32();
        if (blockId < WorldSnapshot.AirBlockId)
            throw new NetProtocolException($"Invalid block id: {blockId}.");
        int orientation = reader.ReadByte();
        if (!Shapes.Orientation.IsValidIndex(orientation))
            throw new NetProtocolException($"Invalid block orientation: {orientation}.");
        int actorPlayerId = reader.ReadInt32();
        if (actorPlayerId < 0)
            throw new NetProtocolException($"Invalid actor player id: {actorPlayerId}.");
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");

        reader.ExpectEnd();
        return new BlockDeltaMessage(gridId, cell, blockId, orientation, actorPlayerId, serverTick);
    }
}

// ---- Ship Motion ----

/// <summary>Authoritative ship transform and velocity update sent on <see cref="NetChannel.Unreliable"/>.</summary>
public sealed record ShipMotionMessage(
    int ShipId,
    Vector3 Position,
    Quaternion Rotation,
    Vector3 LinearVelocity,
    Vector3 AngularVelocity,
    long ServerTick)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ShipId <= 0)
            throw new NetProtocolException($"Invalid ship id: {ShipId}.");
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");

        writer.WriteInt32(ShipId);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.WriteVector3(LinearVelocity);
        writer.WriteVector3(AngularVelocity);
        writer.WriteInt64(ServerTick);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ShipMotion, Write);

    public static ShipMotionMessage Read(NetBinaryReader reader)
    {
        int shipId = reader.ReadInt32();
        if (shipId <= 0)
            throw new NetProtocolException($"Invalid ship id: {shipId}.");
        Vector3 position = reader.ReadVector3();
        Quaternion rotation = reader.ReadQuaternion();
        Vector3 linearVelocity = reader.ReadVector3();
        Vector3 angularVelocity = reader.ReadVector3();
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");

        reader.ExpectEnd();
        return new ShipMotionMessage(shipId, position, rotation, linearVelocity, angularVelocity, serverTick);
    }
}

// ---- Player Motion & State ----

/// <summary>Bitflags representing player action/status states synchronized over the network.</summary>
[Flags]
public enum PlayerNetFlags : ushort
{
    None = 0,
    Boosting = 1 << 0,
    Flashlight = 1 << 1,
    Crouching = 1 << 2,
    Dead = 1 << 3,
    Seated = 1 << 4,
    UsingPrimary = 1 << 5,
    Mining = 1 << 6,
}

/// <summary>Client-predicted movement and look update sent to the server on <see cref="NetChannel.Unreliable"/>.</summary>
public sealed record PlayerInputMessage(
    uint InputSeq,
    Vector3 Position,
    Quaternion LookOrientation,
    Vector3 Velocity,
    PlayerNetFlags Flags,
    int BoardedShipId)
{
    public void Write(NetBinaryWriter writer)
    {
        if (BoardedShipId < 0)
            throw new NetProtocolException($"Invalid boarded ship id: {BoardedShipId}.");

        writer.WriteUInt32(InputSeq);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(LookOrientation);
        writer.WriteVector3(Velocity);
        writer.WriteUInt16((ushort)Flags);
        writer.WriteInt32(BoardedShipId);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerInput, Write);

    public static PlayerInputMessage Read(NetBinaryReader reader)
    {
        uint inputSeq = reader.ReadUInt32();
        Vector3 position = reader.ReadVector3();
        Quaternion look = reader.ReadQuaternion();
        Vector3 velocity = reader.ReadVector3();
        var flags = (PlayerNetFlags)reader.ReadUInt16();
        int boardedShipId = reader.ReadInt32();
        if (boardedShipId < 0)
            throw new NetProtocolException($"Invalid boarded ship id: {boardedShipId}.");

        reader.ExpectEnd();
        return new PlayerInputMessage(inputSeq, position, look, velocity, flags, boardedShipId);
    }
}

/// <summary>Authoritative per-player state snapshot inside <see cref="PlayerStateBatchMessage"/>.</summary>
public readonly record struct PlayerNetState(
    int PlayerId,
    uint LastAckedSeq,
    Vector3 Position,
    Quaternion LookOrientation,
    Vector3 Velocity,
    float Health,
    float Power,
    PlayerNetFlags Flags,
    int BoardedShipId)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid player id: {PlayerId}.");
        if (Health < 0f)
            throw new NetProtocolException($"Invalid player health: {Health}.");
        if (Power < 0f)
            throw new NetProtocolException($"Invalid player power: {Power}.");
        if (BoardedShipId < 0)
            throw new NetProtocolException($"Invalid boarded ship id: {BoardedShipId}.");

        writer.WriteInt32(PlayerId);
        writer.WriteUInt32(LastAckedSeq);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(LookOrientation);
        writer.WriteVector3(Velocity);
        writer.WriteFloat(Health);
        writer.WriteFloat(Power);
        writer.WriteUInt16((ushort)Flags);
        writer.WriteInt32(BoardedShipId);
    }

    public static PlayerNetState Read(NetBinaryReader reader)
    {
        int playerId = reader.ReadInt32();
        if (playerId <= 0)
            throw new NetProtocolException($"Invalid player id: {playerId}.");
        uint lastAckedSeq = reader.ReadUInt32();
        Vector3 position = reader.ReadVector3();
        Quaternion look = reader.ReadQuaternion();
        Vector3 velocity = reader.ReadVector3();
        float health = reader.ReadFloat();
        if (health < 0f)
            throw new NetProtocolException($"Invalid player health: {health}.");
        float power = reader.ReadFloat();
        if (power < 0f)
            throw new NetProtocolException($"Invalid player power: {power}.");
        var flags = (PlayerNetFlags)reader.ReadUInt16();
        int boardedShipId = reader.ReadInt32();
        if (boardedShipId < 0)
            throw new NetProtocolException($"Invalid boarded ship id: {boardedShipId}.");

        return new PlayerNetState(playerId, lastAckedSeq, position, look, velocity, health, power, flags, boardedShipId);
    }
}

/// <summary>Server-authoritative snapshot of all active players sent on <see cref="NetChannel.Unreliable"/>.</summary>
public sealed record PlayerStateBatchMessage(long ServerTick, IReadOnlyList<PlayerNetState> Players)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");
        if (Players.Count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Player state count {Players.Count} exceeds cap {NetProtocol.MaxSupportedPlayers}.");

        writer.WriteInt64(ServerTick);
        writer.WriteInt32(Players.Count);
        for (int i = 0; i < Players.Count; i++)
            Players[i].Write(writer);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerStateBatch, Write);

    public static PlayerStateBatchMessage Read(NetBinaryReader reader)
    {
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");
        int count = reader.ReadInt32();
        if (count < 0 || count > NetProtocol.MaxSupportedPlayers)
            throw new NetProtocolException($"Player state count {count} out of range 0..{NetProtocol.MaxSupportedPlayers}.");

        var list = count == 0 ? Array.Empty<PlayerNetState>() : new PlayerNetState[count];
        for (int i = 0; i < count; i++)
            list[i] = PlayerNetState.Read(reader);

        reader.ExpectEnd();
        return new PlayerStateBatchMessage(serverTick, list);
    }
}

// ---- Floating Items ----

public enum FloatingItemAction : byte
{
    Spawn = 0,
    Move = 1,
    Pickup = 2,
    Remove = 3,
}

public readonly record struct FloatingItemEntry(
    int EntityId,
    FloatingItemAction Action,
    int ItemId,
    int Quantity,
    Vector3 Position,
    Vector3 Velocity,
    int CollectorPlayerId)
{
    public void Write(NetBinaryWriter writer)
    {
        if (EntityId <= 0)
            throw new NetProtocolException($"Invalid floating item entity id: {EntityId}.");
        if (!IsKnownAction(Action))
            throw new NetProtocolException($"Invalid floating item action {(byte)Action}.");
        if (Quantity < 0)
            throw new NetProtocolException($"Invalid floating item quantity: {Quantity}.");
        if (CollectorPlayerId < 0)
            throw new NetProtocolException($"Invalid collector player id: {CollectorPlayerId}.");

        writer.WriteInt32(EntityId);
        writer.WriteByte((byte)Action);
        writer.WriteInt32(ItemId);
        writer.WriteInt32(Quantity);
        writer.WriteVector3(Position);
        writer.WriteVector3(Velocity);
        writer.WriteInt32(CollectorPlayerId);
    }

    public static FloatingItemEntry Read(NetBinaryReader reader)
    {
        int entityId = reader.ReadInt32();
        if (entityId <= 0)
            throw new NetProtocolException($"Invalid floating item entity id: {entityId}.");
        var action = (FloatingItemAction)reader.ReadByte();
        if (!IsKnownAction(action))
            throw new NetProtocolException($"Invalid floating item action {(byte)action}.");
        int itemId = reader.ReadInt32();
        int quantity = reader.ReadInt32();
        if (quantity < 0)
            throw new NetProtocolException($"Invalid floating item quantity: {quantity}.");
        Vector3 position = reader.ReadVector3();
        Vector3 velocity = reader.ReadVector3();
        int collectorId = reader.ReadInt32();
        if (collectorId < 0)
            throw new NetProtocolException($"Invalid collector player id: {collectorId}.");

        return new FloatingItemEntry(entityId, action, itemId, quantity, position, velocity, collectorId);
    }

    static bool IsKnownAction(FloatingItemAction action) => action is
        FloatingItemAction.Spawn or
        FloatingItemAction.Move or
        FloatingItemAction.Pickup or
        FloatingItemAction.Remove;
}

/// <summary>Batch of floating-item spawn/move/pickup/remove deltas sent by the server.</summary>
public sealed record FloatingItemSyncMessage(long ServerTick, IReadOnlyList<FloatingItemEntry> Entries)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");
        if (Entries.Count > NetWorldIds.MaxFloatingItemsPerBatch)
            throw new NetProtocolException($"Floating item entry count {Entries.Count} exceeds cap {NetWorldIds.MaxFloatingItemsPerBatch}.");

        writer.WriteInt64(ServerTick);
        writer.WriteInt32(Entries.Count);
        for (int i = 0; i < Entries.Count; i++)
            Entries[i].Write(writer);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.FloatingItemSync, Write);

    public static FloatingItemSyncMessage Read(NetBinaryReader reader)
    {
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");
        int count = reader.ReadInt32();
        if (count < 0 || count > NetWorldIds.MaxFloatingItemsPerBatch)
            throw new NetProtocolException($"Floating item entry count {count} out of range 0..{NetWorldIds.MaxFloatingItemsPerBatch}.");

        var entries = count == 0 ? Array.Empty<FloatingItemEntry>() : new FloatingItemEntry[count];
        for (int i = 0; i < count; i++)
            entries[i] = FloatingItemEntry.Read(reader);

        reader.ExpectEnd();
        return new FloatingItemSyncMessage(serverTick, entries);
    }
}

// ---- Projectiles ----

/// <summary>Authoritative projectile launch event broadcast by the server.</summary>
public sealed record ProjectileSpawnMessage(
    int ProjectileId,
    int ShooterPlayerId,
    int ProjectileDefId,
    Vector3 Origin,
    Vector3 Velocity,
    float Damage,
    long ServerTick)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ProjectileId <= 0)
            throw new NetProtocolException($"Invalid projectile id: {ProjectileId}.");
        if (ShooterPlayerId < 0)
            throw new NetProtocolException($"Invalid shooter player id: {ShooterPlayerId}.");
        if (ProjectileDefId < 0)
            throw new NetProtocolException($"Invalid projectile definition id: {ProjectileDefId}.");
        if (Damage < 0f)
            throw new NetProtocolException($"Invalid projectile damage: {Damage}.");
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");

        writer.WriteInt32(ProjectileId);
        writer.WriteInt32(ShooterPlayerId);
        writer.WriteInt32(ProjectileDefId);
        writer.WriteVector3(Origin);
        writer.WriteVector3(Velocity);
        writer.WriteFloat(Damage);
        writer.WriteInt64(ServerTick);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ProjectileSpawn, Write);

    public static ProjectileSpawnMessage Read(NetBinaryReader reader)
    {
        int projectileId = reader.ReadInt32();
        if (projectileId <= 0)
            throw new NetProtocolException($"Invalid projectile id: {projectileId}.");
        int shooterId = reader.ReadInt32();
        if (shooterId < 0)
            throw new NetProtocolException($"Invalid shooter player id: {shooterId}.");
        int defId = reader.ReadInt32();
        if (defId < 0)
            throw new NetProtocolException($"Invalid projectile definition id: {defId}.");
        Vector3 origin = reader.ReadVector3();
        Vector3 velocity = reader.ReadVector3();
        float damage = reader.ReadFloat();
        if (damage < 0f)
            throw new NetProtocolException($"Invalid projectile damage: {damage}.");
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");

        reader.ExpectEnd();
        return new ProjectileSpawnMessage(projectileId, shooterId, defId, origin, velocity, damage, serverTick);
    }
}

/// <summary>Authoritative projectile impact event broadcast by the server.</summary>
public sealed record ProjectileHitMessage(
    int ProjectileId,
    Vector3 HitPosition,
    int HitGridId,
    Int3 HitCell,
    bool HitBlock,
    int TargetPlayerId,
    int TargetCreatureId,
    float AppliedDamage,
    long ServerTick)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ProjectileId <= 0)
            throw new NetProtocolException($"Invalid projectile id: {ProjectileId}.");
        if (HitGridId < NetWorldIds.FreeSpaceGridId)
            throw new NetProtocolException($"Invalid hit grid id: {HitGridId}.");
        if (TargetPlayerId < 0)
            throw new NetProtocolException($"Invalid target player id: {TargetPlayerId}.");
        if (TargetCreatureId < 0)
            throw new NetProtocolException($"Invalid target creature id: {TargetCreatureId}.");
        if (AppliedDamage < 0f)
            throw new NetProtocolException($"Invalid applied damage: {AppliedDamage}.");
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");

        writer.WriteInt32(ProjectileId);
        writer.WriteVector3(HitPosition);
        writer.WriteInt32(HitGridId);
        writer.WriteInt3(HitCell);
        writer.WriteBool(HitBlock);
        writer.WriteInt32(TargetPlayerId);
        writer.WriteInt32(TargetCreatureId);
        writer.WriteFloat(AppliedDamage);
        writer.WriteInt64(ServerTick);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ProjectileHit, Write);

    public static ProjectileHitMessage Read(NetBinaryReader reader)
    {
        int projectileId = reader.ReadInt32();
        if (projectileId <= 0)
            throw new NetProtocolException($"Invalid projectile id: {projectileId}.");
        Vector3 hitPosition = reader.ReadVector3();
        int hitGridId = reader.ReadInt32();
        if (hitGridId < NetWorldIds.FreeSpaceGridId)
            throw new NetProtocolException($"Invalid hit grid id: {hitGridId}.");
        Int3 hitCell = reader.ReadInt3();
        bool hitBlock = reader.ReadBool();
        int targetPlayerId = reader.ReadInt32();
        if (targetPlayerId < 0)
            throw new NetProtocolException($"Invalid target player id: {targetPlayerId}.");
        int targetCreatureId = reader.ReadInt32();
        if (targetCreatureId < 0)
            throw new NetProtocolException($"Invalid target creature id: {targetCreatureId}.");
        float appliedDamage = reader.ReadFloat();
        if (appliedDamage < 0f)
            throw new NetProtocolException($"Invalid applied damage: {appliedDamage}.");
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");

        reader.ExpectEnd();
        return new ProjectileHitMessage(
            projectileId, hitPosition, hitGridId, hitCell, hitBlock,
            targetPlayerId, targetCreatureId, appliedDamage, serverTick);
    }
}

// ---- Creatures (server-run AI) ----

[Flags]
public enum CreatureNetFlags : byte
{
    None = 0,
    Alert = 1 << 0,
    Attacking = 1 << 1,
    Hatching = 1 << 2,
    Removed = 1 << 3,
}

public readonly record struct CreatureNetState(
    int CreatureId,
    CreatureKind Kind,
    int GridId,
    Vector3 Position,
    Vector3 Facing,
    float Health,
    CreatureNetFlags Flags)
{
    public bool IsRemoved => Flags.HasFlag(CreatureNetFlags.Removed);

    public void Write(NetBinaryWriter writer)
    {
        if (CreatureId <= 0)
            throw new NetProtocolException($"Invalid creature id: {CreatureId}.");
        if (!IsKnownCreatureKind(Kind))
            throw new NetProtocolException($"Invalid creature kind: {(int)Kind}.");
        if (GridId < NetWorldIds.FreeSpaceGridId)
            throw new NetProtocolException($"Invalid creature grid id: {GridId}.");
        if (Health < 0f)
            throw new NetProtocolException($"Invalid creature health: {Health}.");

        writer.WriteInt32(CreatureId);
        writer.WriteByte((byte)Kind);
        writer.WriteInt32(GridId);
        writer.WriteVector3(Position);
        writer.WriteVector3(Facing);
        writer.WriteFloat(Health);
        writer.WriteByte((byte)Flags);
    }

    public static CreatureNetState Read(NetBinaryReader reader)
    {
        int creatureId = reader.ReadInt32();
        if (creatureId <= 0)
            throw new NetProtocolException($"Invalid creature id: {creatureId}.");
        var kind = (CreatureKind)reader.ReadByte();
        if (!IsKnownCreatureKind(kind))
            throw new NetProtocolException($"Invalid creature kind: {(int)kind}.");
        int gridId = reader.ReadInt32();
        if (gridId < NetWorldIds.FreeSpaceGridId)
            throw new NetProtocolException($"Invalid creature grid id: {gridId}.");
        Vector3 position = reader.ReadVector3();
        Vector3 facing = reader.ReadVector3();
        float health = reader.ReadFloat();
        if (health < 0f)
            throw new NetProtocolException($"Invalid creature health: {health}.");
        var flags = (CreatureNetFlags)reader.ReadByte();

        return new CreatureNetState(creatureId, kind, gridId, position, facing, health, flags);
    }

    static bool IsKnownCreatureKind(CreatureKind kind) => kind is
        CreatureKind.MineralParasite or
        CreatureKind.SwarmEgg or
        CreatureKind.Needle or
        CreatureKind.Scavenger;
}

/// <summary>Server-run AI creature state batch sent to clients.</summary>
public sealed record CreatureSyncMessage(long ServerTick, IReadOnlyList<CreatureNetState> Creatures)
{
    public void Write(NetBinaryWriter writer)
    {
        if (ServerTick < 0)
            throw new NetProtocolException($"Invalid server tick: {ServerTick}.");
        if (Creatures.Count > NetWorldIds.MaxCreaturesPerBatch)
            throw new NetProtocolException($"Creature count {Creatures.Count} exceeds cap {NetWorldIds.MaxCreaturesPerBatch}.");

        writer.WriteInt64(ServerTick);
        writer.WriteInt32(Creatures.Count);
        for (int i = 0; i < Creatures.Count; i++)
            Creatures[i].Write(writer);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.CreatureSync, Write);

    public static CreatureSyncMessage Read(NetBinaryReader reader)
    {
        long serverTick = reader.ReadInt64();
        if (serverTick < 0)
            throw new NetProtocolException($"Invalid server tick: {serverTick}.");
        int count = reader.ReadInt32();
        if (count < 0 || count > NetWorldIds.MaxCreaturesPerBatch)
            throw new NetProtocolException($"Creature count {count} out of range 0..{NetWorldIds.MaxCreaturesPerBatch}.");

        var list = count == 0 ? Array.Empty<CreatureNetState>() : new CreatureNetState[count];
        for (int i = 0; i < count; i++)
            list[i] = CreatureNetState.Read(reader);

        reader.ExpectEnd();
        return new CreatureSyncMessage(serverTick, list);
    }
}

// ---- Combat: Player Damage, Death, Respawn ----

/// <summary>Authoritative player damage notification broadcast by the server.</summary>
public sealed record PlayerDamageMessage(
    int TargetPlayerId,
    int AttackerPlayerId,
    float RawDamage,
    float AppliedDamage,
    float RemainingHealth,
    Vector3 Impulse,
    string Source)
{
    public void Write(NetBinaryWriter writer)
    {
        if (TargetPlayerId <= 0)
            throw new NetProtocolException($"Invalid target player id: {TargetPlayerId}.");
        if (AttackerPlayerId < 0)
            throw new NetProtocolException($"Invalid attacker player id: {AttackerPlayerId}.");
        if (RawDamage < 0f || AppliedDamage < 0f || RemainingHealth < 0f)
            throw new NetProtocolException("Damage and health values cannot be negative.");

        writer.WriteInt32(TargetPlayerId);
        writer.WriteInt32(AttackerPlayerId);
        writer.WriteFloat(RawDamage);
        writer.WriteFloat(AppliedDamage);
        writer.WriteFloat(RemainingHealth);
        writer.WriteVector3(Impulse);
        writer.WriteString(Source ?? string.Empty, NetWorldIds.MaxDamageSourceLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerDamage, Write);

    public static PlayerDamageMessage Read(NetBinaryReader reader)
    {
        int targetId = reader.ReadInt32();
        if (targetId <= 0)
            throw new NetProtocolException($"Invalid target player id: {targetId}.");
        int attackerId = reader.ReadInt32();
        if (attackerId < 0)
            throw new NetProtocolException($"Invalid attacker player id: {attackerId}.");
        float rawDamage = reader.ReadFloat();
        float appliedDamage = reader.ReadFloat();
        float remainingHealth = reader.ReadFloat();
        if (rawDamage < 0f || appliedDamage < 0f || remainingHealth < 0f)
            throw new NetProtocolException("Damage and health values cannot be negative.");
        Vector3 impulse = reader.ReadVector3();
        string source = reader.ReadString(NetWorldIds.MaxDamageSourceLength);

        reader.ExpectEnd();
        return new PlayerDamageMessage(targetId, attackerId, rawDamage, appliedDamage, remainingHealth, impulse, source);
    }
}

/// <summary>Authoritative player death event broadcast by the server (also increments scoreboard Deaths).</summary>
public sealed record PlayerDeathMessage(int PlayerId, int KillerPlayerId, Vector3 DeathPosition, string Cause)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid player id: {PlayerId}.");
        if (KillerPlayerId < 0)
            throw new NetProtocolException($"Invalid killer player id: {KillerPlayerId}.");

        writer.WriteInt32(PlayerId);
        writer.WriteInt32(KillerPlayerId);
        writer.WriteVector3(DeathPosition);
        writer.WriteString(Cause ?? string.Empty, NetWorldIds.MaxDeathCauseLength);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerDeath, Write);

    public static PlayerDeathMessage Read(NetBinaryReader reader)
    {
        int playerId = reader.ReadInt32();
        if (playerId <= 0)
            throw new NetProtocolException($"Invalid player id: {playerId}.");
        int killerId = reader.ReadInt32();
        if (killerId < 0)
            throw new NetProtocolException($"Invalid killer player id: {killerId}.");
        Vector3 pos = reader.ReadVector3();
        string cause = reader.ReadString(NetWorldIds.MaxDeathCauseLength);

        reader.ExpectEnd();
        return new PlayerDeathMessage(playerId, killerId, pos, cause);
    }
}

/// <summary>Authoritative player respawn pose and suit values broadcast by the server.</summary>
public sealed record PlayerRespawnMessage(
    int PlayerId,
    Vector3 Position,
    Quaternion LookOrientation,
    float Health,
    float Power)
{
    public void Write(NetBinaryWriter writer)
    {
        if (PlayerId <= 0)
            throw new NetProtocolException($"Invalid player id: {PlayerId}.");
        if (Health < 0f || Power < 0f)
            throw new NetProtocolException("Respawn health and power cannot be negative.");

        writer.WriteInt32(PlayerId);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(LookOrientation);
        writer.WriteFloat(Health);
        writer.WriteFloat(Power);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.PlayerRespawn, Write);

    public static PlayerRespawnMessage Read(NetBinaryReader reader)
    {
        int playerId = reader.ReadInt32();
        if (playerId <= 0)
            throw new NetProtocolException($"Invalid player id: {playerId}.");
        Vector3 pos = reader.ReadVector3();
        Quaternion look = reader.ReadQuaternion();
        float health = reader.ReadFloat();
        float power = reader.ReadFloat();
        if (health < 0f || power < 0f)
            throw new NetProtocolException("Respawn health and power cannot be negative.");

        reader.ExpectEnd();
        return new PlayerRespawnMessage(playerId, pos, look, health, power);
    }
}

// ---- Containers (as in the original: push full contents on open/change, no locking, last write wins) ----

/// <summary>Client request to open and subscribe to a container block at <c>(GridId, Cell)</c>.</summary>
public sealed record ContainerOpenRequestMessage(int GridId, Int3 Cell)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ContainerOpenRequest, Write);

    public static ContainerOpenRequestMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        reader.ExpectEnd();
        return new ContainerOpenRequestMessage(gridId, cell);
    }
}

/// <summary>Client notification that it closed a container screen and should stop receiving pushes for it.</summary>
public sealed record ContainerCloseMessage(int GridId, Int3 Cell)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ContainerClose, Write);

    public static ContainerCloseMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        reader.ExpectEnd();
        return new ContainerCloseMessage(gridId, cell);
    }
}

/// <summary>
/// Full container slot contents pushed by the server on open and on every change, and written back in full by clients
/// with last-write-wins semantics and no locking, as in the original.
/// </summary>
public sealed record ContainerSyncMessage(int GridId, Int3 Cell, int Revision, IReadOnlyList<ItemStack?> Slots)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        if (Revision < 0)
            throw new NetProtocolException($"Invalid container revision: {Revision}.");
        if (Slots.Count > WorldSaveFormat.MaxContainerSlots)
            throw new NetProtocolException($"Container slot count {Slots.Count} exceeds cap {WorldSaveFormat.MaxContainerSlots}.");

        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
        writer.WriteInt32(Revision);
        writer.WriteInt32(Slots.Count);

        for (int i = 0; i < Slots.Count; i++)
        {
            var stack = Slots[i];
            if (stack is null || stack.Quantity <= 0)
            {
                writer.WriteInt32(-1);
            }
            else
            {
                if (stack.ItemId < 0)
                    throw new NetProtocolException($"Invalid container item id: {stack.ItemId}.");
                writer.WriteInt32(stack.ItemId);
                writer.WriteInt32(stack.Quantity);
            }
        }
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ContainerSync, Write);

    public static ContainerSyncMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        int revision = reader.ReadInt32();
        if (revision < 0)
            throw new NetProtocolException($"Invalid container revision: {revision}.");
        int count = reader.ReadInt32();
        if (count < 0 || count > WorldSaveFormat.MaxContainerSlots)
            throw new NetProtocolException($"Container slot count {count} out of range 0..{WorldSaveFormat.MaxContainerSlots}.");

        var slots = count == 0 ? Array.Empty<ItemStack?>() : new ItemStack?[count];
        for (int i = 0; i < count; i++)
        {
            int itemId = reader.ReadInt32();
            if (itemId == -1)
            {
                slots[i] = null;
            }
            else if (itemId < 0)
            {
                throw new NetProtocolException($"Invalid container item id: {itemId}.");
            }
            else
            {
                int quantity = reader.ReadInt32();
                if (quantity <= 0)
                    throw new NetProtocolException($"Invalid container item quantity: {quantity}.");
                slots[i] = new ItemStack(itemId, quantity);
            }
        }

        reader.ExpectEnd();
        return new ContainerSyncMessage(gridId, cell, revision, slots);
    }
}

// ---- Consoles / Seats ----

/// <summary>Client request to sit at (<see cref="Sit"/> = true) or leave (<see cref="Sit"/> = false) a console seat.</summary>
public sealed record ConsoleSeatRequestMessage(int GridId, Int3 Cell, bool Sit)
{
    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
        writer.WriteBool(Sit);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ConsoleSeatRequest, Write);

    public static ConsoleSeatRequestMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        bool sit = reader.ReadBool();
        reader.ExpectEnd();
        return new ConsoleSeatRequestMessage(gridId, cell, sit);
    }
}

/// <summary>Authoritative console seat occupancy state (<see cref="OccupantPlayerId"/> = 0 when vacant).</summary>
public sealed record ConsoleSeatStateMessage(int GridId, Int3 Cell, int OccupantPlayerId)
{
    public bool IsOccupied => OccupantPlayerId > 0;

    public void Write(NetBinaryWriter writer)
    {
        if (GridId < 0)
            throw new NetProtocolException($"Invalid grid id: {GridId}.");
        if (OccupantPlayerId < 0)
            throw new NetProtocolException($"Invalid occupant player id: {OccupantPlayerId}.");

        writer.WriteInt32(GridId);
        writer.WriteInt3(Cell);
        writer.WriteInt32(OccupantPlayerId);
    }

    public byte[] Encode() => NetProtocol.EncodePacket(MessageType.ConsoleSeatState, Write);

    public static ConsoleSeatStateMessage Read(NetBinaryReader reader)
    {
        int gridId = reader.ReadInt32();
        if (gridId < 0)
            throw new NetProtocolException($"Invalid grid id: {gridId}.");
        Int3 cell = reader.ReadInt3();
        int occupantId = reader.ReadInt32();
        if (occupantId < 0)
            throw new NetProtocolException($"Invalid occupant player id: {occupantId}.");

        reader.ExpectEnd();
        return new ConsoleSeatStateMessage(gridId, cell, occupantId);
    }
}
