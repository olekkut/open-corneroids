using System.Numerics;
using System.Text.Json.Serialization;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Navigation;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Simulation.Persistence;

public static partial class WorldSaveFormat
{
    // DTOs rather than the public records: the file format must not change when a record gains a member, and every
    // field is nullable so a missing one is reported by name instead of silently defaulting to zero.

    sealed class MetadataDto
    {
        public string? Name { get; set; }
        public DateTimeOffset? SavedAt { get; set; }
        public BindingDto? Itemset { get; set; }
        public int? Seed { get; set; }
        public int? Size { get; set; }
        public int[]? Palette { get; set; }
        public PlayerDto? Player { get; set; }
        public StackDto?[]? Inventory { get; set; }
        // Added after version 1 shipped. Optional, so older files (which lack them) still read; a missing value means
        // survival and no texture packs, which is what those files were.
        public bool? Creative { get; set; }
        public string?[]? TexturePacks { get; set; }
        // Added later still, optional for the same reason: a file without it has no objects.
        public ObjectDto?[]? Objects { get; set; }
        // And ships, the same way: a file without them has none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ShipDto?[]? Ships { get; set; }
        // And the suit: a file without it starts a fresh one.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SuitDto? Suit { get; set; }
        // And turned grid blocks, each [x, y, z, orientation]; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Turned { get; set; }
        // And console bindings; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleDto?[]? Consoles { get; set; }
        // And chests holding something; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContainerDto?[]? Containers { get; set; }
        // And beacons; left out when there are none.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BeaconDto?[]? Beacons { get; set; }
        // And game rules that differ from the defaults, name → value text; left out when all are defaults.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string?>? Rules { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CheatsUsed { get; set; }

        public static MetadataDto From(WorldSnapshot s) => new()
        {
            Name = s.Name,
            SavedAt = s.SavedAt,
            Itemset = new() { Key = s.Itemset.Key, Name = s.Itemset.Name, PackId = s.Itemset.PackId, Fingerprint = s.Itemset.Fingerprint },
            Seed = s.Seed,
            Size = s.Size,
            Palette = [.. s.Palette],
            Player = new()
            {
                Position = [s.Player.Position.X, s.Player.Position.Y, s.Player.Position.Z],
                Velocity = [s.Player.Velocity.X, s.Player.Velocity.Y, s.Player.Velocity.Z],
                Pitch = s.Player.Pitch,
                Yaw = s.Player.Yaw,
                Drift = s.Player.Drift == Vector3.Zero ? null : [s.Player.Drift.X, s.Player.Drift.Y, s.Player.Drift.Z],
                Roll = s.Player.Roll == 0 ? null : s.Player.Roll,
            },
            Inventory = [.. s.Inventory.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
            Creative = s.Creative,
            TexturePacks = [.. s.TexturePacks],
            Objects = [.. s.Objects.Select(ObjectDto.From)],
            // Left out when there are none, so a world without ships is written exactly as older builds wrote it.
            Ships = s.Ships.Count == 0 ? null : [.. s.Ships.Select(ShipDto.From)],
            Suit = s.Suit is null ? null : SuitDto.From(s.Suit),
            Turned = TurnedDto(s.Turned),
            Consoles = ConsolesDto(s.Consoles),
            Containers = ContainersDto(s.Containers),
            Beacons = s.Beacons.Count == 0 ? null : [.. s.Beacons.Select(BeaconDto.From)],
            Rules = s.Rules.Count == 0 ? null : s.Rules.ToDictionary(p => p.Key, p => (string?)p.Value, StringComparer.Ordinal),
            CheatsUsed = s.CheatsUsed ? true : null,
        };

        public static int[]?[]? TurnedDto(IReadOnlyList<TurnedCell> turned) =>
            turned.Count == 0 ? null : [.. turned.Select(t => new[] { t.Cell.X, t.Cell.Y, t.Cell.Z, t.Orientation })];

        public static List<TurnedCell> TurnedCells(int[]?[]? turned, string field) =>
            [.. (turned ?? []).Select((t, i) => t is [var x, var y, var z, var o]
                ? new TurnedCell(new Int3(x, y, z), o)
                : throw Damaged($"metadata field '{field}[{i}]' is not four integers"))];

        public static ConsoleDto?[]? ConsolesDto(IReadOnlyList<SavedConsole> consoles) =>
            consoles.Count == 0 ? null : [.. consoles.Select(ConsoleDto.From)];

        public static List<SavedConsole> SavedConsoles(ConsoleDto?[]? consoles, string field) =>
            [.. (consoles ?? []).Select((c, i) => c is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new SavedConsole(
                    Int3Cell(c.Cell, $"{field}[{i}].cell"),
                    [.. (c.Groups ?? []).Select((g, j) => g is null
                        ? throw Damaged($"metadata field '{field}[{i}].groups[{j}]' is null")
                        : new SavedConsoleGroup(
                            g.Index ?? throw Missing($"{field}[{i}].groups[{j}].index"),
                            g.Key ?? throw Missing($"{field}[{i}].groups[{j}].key"),
                            [.. (g.Targets ?? []).Select((t, k) => Int3Cell(t, $"{field}[{i}].groups[{j}].targets[{k}]"))]))],
                    c.Camera is null ? null : Int3Cell(c.Camera, $"{field}[{i}].camera")))];

        public static ContainerDto?[]? ContainersDto(IReadOnlyList<SavedContainer> containers) =>
            containers.Count == 0 ? null : [.. containers.Select(ContainerDto.From)];

        public static List<SavedContainer> SavedContainers(ContainerDto?[]? containers, string field)
        {
            if (containers is { Length: > MaxContainers })
                throw Damaged($"metadata field '{field}' has {containers.Length} chests, over the {MaxContainers} limit");
            return [.. (containers ?? []).Select((c, i) => c is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new SavedContainer(Int3Cell(c.Cell, $"{field}[{i}].cell"), ContainerSlots(c.Slots, $"{field}[{i}].slots")))];
        }

        static List<ItemStack?> ContainerSlots(StackDto?[]? slots, string field)
        {
            if (slots is null) throw Missing(field);
            if (slots.Length > MaxContainerSlots)
                throw Damaged($"metadata field '{field}' has {slots.Length} slots, over the {MaxContainerSlots} limit");
            return [.. slots.Select((slot, j) => slot is null ? null : new ItemStack(
                slot.ItemId ?? throw Missing($"{field}[{j}].itemId"),
                slot.Quantity ?? throw Missing($"{field}[{j}].quantity")))];
        }

        public static List<Beacon> SavedBeacons(BeaconDto?[]? beacons, string field)
        {
            if (beacons is { Length: > MaxBeacons })
                throw Damaged($"metadata field '{field}' has {beacons.Length} beacons, over the {MaxBeacons} limit");
            return [.. (beacons ?? []).Select((b, i) => b is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new Beacon(Vector(b.Position, $"{field}[{i}].position"), b.Message ?? throw Missing($"{field}[{i}].message")))];
        }

        public static Int3 Int3Cell(int[]? xyz, string field) =>
            xyz is [var x, var y, var z] ? new Int3(x, y, z) : throw Damaged($"metadata field '{field}' is not three integers");

        /// <summary>The snapshot without any cells (the world's and the ships' are decoded separately), plus each ship's
        /// still encoded cells, in ship order.</summary>
        public (WorldSnapshot Snapshot, string[] ShipCells) ToSnapshot()
        {
            var itemset = Itemset ?? throw Missing("itemset");
            var player = Player ?? throw Missing("player");
            var ships = Ships ?? [];
            var snapshot = new WorldSnapshot(
                Name ?? throw Missing("name"),
                SavedAt ?? throw Missing("savedAt"),
                new ItemsetBinding(
                    itemset.Key ?? throw Missing("itemset.key"),
                    itemset.Name ?? throw Missing("itemset.name"),
                    itemset.PackId ?? throw Missing("itemset.packId"),
                    itemset.Fingerprint ?? throw Missing("itemset.fingerprint")),
                Seed ?? throw Missing("seed"),
                Size ?? throw Missing("size"),
                Palette ?? throw Missing("palette"),
                [],
                new PlayerState(
                    Vector(player.Position, "player.position"),
                    Vector(player.Velocity, "player.velocity"),
                    player.Pitch ?? throw Missing("player.pitch"),
                    player.Yaw ?? throw Missing("player.yaw"))
                {
                    Drift = player.Drift is null ? Vector3.Zero : Vector(player.Drift, "player.drift"),
                    Roll = player.Roll ?? 0,
                },
                [.. (Inventory ?? throw Missing("inventory")).Select((slot, i) => slot is null ? null : new ItemStack(
                    slot.ItemId ?? throw Missing($"inventory[{i}].itemId"),
                    slot.Quantity ?? throw Missing($"inventory[{i}].quantity")))])
            {
                Creative = Creative ?? false,
                TexturePacks = [.. (TexturePacks ?? []).Select((id, i) => id ?? throw Damaged($"metadata field 'texturePacks[{i}]' is null"))],
                Objects = PlacedObjects(Objects, "objects"),
                Ships = [.. ships.Select((ship, i) => ship is null ? throw Damaged($"metadata field 'ships[{i}]' is null") : ship.ToSnapshot(i))],
                Suit = Suit?.ToState(),
                Turned = TurnedCells(Turned, "turned"),
                Consoles = SavedConsoles(Consoles, "consoles"),
                Containers = SavedContainers(Containers, "containers"),
                Beacons = SavedBeacons(Beacons, "beacons"),
                Rules = (Rules ?? []).ToDictionary(
                    p => p.Key,
                    p => p.Value ?? throw Damaged($"metadata field 'rules.{p.Key}' is null"),
                    StringComparer.Ordinal),
                CheatsUsed = CheatsUsed ?? false,
            };
            return (snapshot, [.. ships.Select((ship, i) => ship!.Cells ?? throw Missing($"ships[{i}].cells"))]);
        }

        public static List<PlacedObject> PlacedObjects(ObjectDto?[]? objects, string field) =>
            [.. (objects ?? []).Select((o, i) => o is null
                ? throw Damaged($"metadata field '{field}[{i}]' is null")
                : new PlacedObject(
                    o.BlockId ?? throw Missing($"{field}[{i}].blockId"),
                    o.Origin is [var x, var y, var z] ? new Int3(x, y, z) : throw Damaged($"metadata field '{field}[{i}].origin' is not three integers"),
                    o.Orientation ?? throw Missing($"{field}[{i}].orientation"),
                    o.Open ?? 0))];

        public static Vector3 Vector(float[]? xyz, string field) =>
            xyz is [var x, var y, var z] ? new Vector3(x, y, z) : throw Damaged($"metadata field '{field}' is not three numbers");

        public static WorldSaveException Missing(string field) => Damaged($"metadata field '{field}' is missing");
    }

    /// <remarks>
    /// <c>cells</c> holds the ship's grid in exactly the encoding of the world's cell block (zlib over runs, see the class
    /// summary) as base64, so the same decoder and the same checks apply. Ships are small next to the world, and keeping
    /// them in the metadata leaves the container layout as it was. Velocities may be left out (at rest).
    /// </remarks>
    sealed class ShipDto
    {
        public float[]? Position { get; set; }
        /// <summary>x, y, z, w.</summary>
        public float[]? Rotation { get; set; }
        public float[]? LinearVelocity { get; set; }
        public float[]? AngularVelocity { get; set; }
        public int? Size { get; set; }
        public int[]? Palette { get; set; }
        public string? Cells { get; set; }
        public ObjectDto?[]? Objects { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Turned { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleDto?[]? Consoles { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContainerDto?[]? Containers { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsAsteroid { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }

        public static ShipDto From(ShipSnapshot ship)
        {
            using var cells = CompressCells(ship.Cells);
            return new()
            {
                Position = [ship.Position.X, ship.Position.Y, ship.Position.Z],
                Rotation = [ship.Rotation.X, ship.Rotation.Y, ship.Rotation.Z, ship.Rotation.W],
                LinearVelocity = [ship.LinearVelocity.X, ship.LinearVelocity.Y, ship.LinearVelocity.Z],
                AngularVelocity = [ship.AngularVelocity.X, ship.AngularVelocity.Y, ship.AngularVelocity.Z],
                Size = ship.Size,
                Palette = [.. ship.Palette],
                Cells = Convert.ToBase64String(cells.GetBuffer(), 0, (int)cells.Length),
                Objects = [.. ship.Objects.Select(ObjectDto.From)],
                Turned = MetadataDto.TurnedDto(ship.Turned),
                Consoles = MetadataDto.ConsolesDto(ship.Consoles),
                Containers = MetadataDto.ContainersDto(ship.Containers),
                IsAsteroid = ship.IsAsteroid,
                Name = ship.Name,
            };
        }

        /// <summary>Without cells; see <see cref="MetadataDto.ToSnapshot"/>.</summary>
        public ShipSnapshot ToSnapshot(int index)
        {
            string field = $"ships[{index}]";
            return new ShipSnapshot(
                MetadataDto.Vector(Position, $"{field}.position"),
                Rotation is [var x, var y, var z, var w] ? new Quaternion(x, y, z, w) : throw Damaged($"metadata field '{field}.rotation' is not four numbers"),
                LinearVelocity is null ? Vector3.Zero : MetadataDto.Vector(LinearVelocity, $"{field}.linearVelocity"),
                AngularVelocity is null ? Vector3.Zero : MetadataDto.Vector(AngularVelocity, $"{field}.angularVelocity"),
                Size ?? throw MetadataDto.Missing($"{field}.size"),
                Palette ?? throw MetadataDto.Missing($"{field}.palette"),
                [])
            {
                Objects = MetadataDto.PlacedObjects(Objects, $"{field}.objects"),
                Turned = MetadataDto.TurnedCells(Turned, $"{field}.turned"),
                Consoles = MetadataDto.SavedConsoles(Consoles, $"{field}.consoles"),
                Containers = MetadataDto.SavedContainers(Containers, $"{field}.containers"),
                IsAsteroid = IsAsteroid,
                Name = Name,
            };
        }
    }

    sealed class ConsoleDto
    {
        public int[]? Cell { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConsoleGroupDto?[]? Groups { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]? Camera { get; set; }

        public static ConsoleDto From(SavedConsole c) => new()
        {
            Cell = [c.Cell.X, c.Cell.Y, c.Cell.Z],
            Groups = c.Groups.Count == 0 ? null : [.. c.Groups.Select(ConsoleGroupDto.From)],
            Camera = c.Camera is { } cam ? [cam.X, cam.Y, cam.Z] : null,
        };
    }

    /// <remarks>A chest's slots in its row-by-row order; null is an empty slot.</remarks>
    sealed class ContainerDto
    {
        public int[]? Cell { get; set; }
        public StackDto?[]? Slots { get; set; }

        public static ContainerDto From(SavedContainer c) => new()
        {
            Cell = [c.Cell.X, c.Cell.Y, c.Cell.Z],
            Slots = [.. c.Slots.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
        };
    }

    /// <remarks>A beacon's world position and name.</remarks>
    sealed class BeaconDto
    {
        public float[]? Position { get; set; }
        public string? Message { get; set; }

        public static BeaconDto From(Beacon b) => new()
        {
            Position = [b.Position.X, b.Position.Y, b.Position.Z],
            Message = b.Message,
        };
    }

    sealed class ConsoleGroupDto
    {
        public int? Index { get; set; }
        public string? Key { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[]?[]? Targets { get; set; }

        public static ConsoleGroupDto From(SavedConsoleGroup g) => new()
        {
            Index = g.Index,
            Key = g.Key,
            Targets = g.Targets.Count == 0 ? null : [.. g.Targets.Select(t => new[] { t.X, t.Y, t.Z })],
        };
    }

    sealed class BindingDto
    {
        public string? Key { get; set; }
        public string? Name { get; set; }
        public string? PackId { get; set; }
        public string? Fingerprint { get; set; }
    }

    sealed class PlayerDto
    {
        public float[]? Position { get; set; }
        public float[]? Velocity { get; set; }
        public float? Pitch { get; set; }
        public float? Yaw { get; set; }
        // Added with ships; optional (zero when missing) and left out when zero.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float[]? Drift { get; set; }
        // Added with free turning; optional (0 when missing) and left out when 0.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? Roll { get; set; }
    }

    /// <remarks><c>open</c> may be left out; it is 0 for anything that isn't a door.</remarks>
    sealed class ObjectDto
    {
        public int? BlockId { get; set; }
        public int[]? Origin { get; set; }
        public int? Orientation { get; set; }
        public float? Open { get; set; }

        public static ObjectDto From(PlacedObject o) => new()
        {
            BlockId = o.BlockId,
            Origin = [o.Origin.X, o.Origin.Y, o.Origin.Z],
            Orientation = o.Orientation,
            Open = o.Open,
        };
    }

    sealed class SuitDto
    {
        public double? Health { get; set; }
        public double? Power { get; set; }
        public StackDto?[]? Equipment { get; set; }
        public BuffDto?[]? Buffs { get; set; }

        public static SuitDto From(SuitState s) => new()
        {
            Health = s.Health,
            Power = s.Power,
            Equipment = [.. s.Equipment.Select(stack => stack is null ? null : new StackDto { ItemId = stack.ItemId, Quantity = stack.Quantity })],
            Buffs = [.. s.Buffs.Select(b => new BuffDto
            {
                ItemId = b.ItemId, SecondsLeft = b.SecondsLeft, Armor = b.Armor, Power = b.Power, Health = b.Health == 0 ? null : b.Health,
            })],
        };

        public SuitState ToState() => new(
            Health ?? throw MetadataDto.Missing("suit.health"),
            Power ?? throw MetadataDto.Missing("suit.power"),
            [.. (Equipment ?? []).Select((slot, i) => slot is null ? null : new ItemStack(
                slot.ItemId ?? throw MetadataDto.Missing($"suit.equipment[{i}].itemId"),
                slot.Quantity ?? throw MetadataDto.Missing($"suit.equipment[{i}].quantity")))],
            [.. (Buffs ?? []).Select((b, i) => b is null ? throw Damaged($"metadata field 'suit.buffs[{i}]' is null") : new SuitBuff(
                b.ItemId ?? throw MetadataDto.Missing($"suit.buffs[{i}].itemId"),
                b.SecondsLeft ?? throw MetadataDto.Missing($"suit.buffs[{i}].secondsLeft"),
                b.Armor ?? 0, b.Power ?? 0) { Health = b.Health ?? 0 })]);
    }

    sealed class BuffDto
    {
        public int? ItemId { get; set; }
        public double? SecondsLeft { get; set; }
        public int? Armor { get; set; }
        public int? Power { get; set; }
        // Added later: a timed consumable's bonus to maximum health. Left out when 0, so older files read the same.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Health { get; set; }
    }

    sealed class StackDto
    {
        public int? ItemId { get; set; }
        public int? Quantity { get; set; }
    }
}
