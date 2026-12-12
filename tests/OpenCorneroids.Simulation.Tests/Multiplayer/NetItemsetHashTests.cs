// Ours: unit tests for deterministic multiplayer itemset hashing and handshake validation.

using System.Numerics;
using OpenCorneroids.Content;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.Tests.Multiplayer;

public sealed class NetItemsetHashTests
{
    static readonly CellRect UnitCell = new(0, 0, 1, 1);
    static readonly FaceSet UnitFaces = new(UnitCell, UnitCell, UnitCell);

    [Fact]
    public void Compute_ThrowsOnNullItemset()
    {
        Assert.Throws<ArgumentNullException>(() => NetItemsetHash.Compute(null!));
    }

    [Fact]
    public void Compute_IsDeterministicAndWithinProtocolLimit()
    {
        var a = MakeItemset();
        var b = MakeItemset();

        string hashA = NetItemsetHash.Compute(a);
        string hashB = NetItemsetHash.Compute(b);

        Assert.Equal(64, hashA.Length);
        Assert.True(hashA.Length <= NetProtocol.MaxItemsetHashLength);
        Assert.All(hashA, c => Assert.True((c is >= '0' and <= '9') || (c is >= 'a' and <= 'f')));
        Assert.Equal(hashA, hashB);
    }

    [Fact]
    public void Compute_IsIndependentOfItemDeclarationOrder()
    {
        var item1 = MakeBlockItem(1, 0, "Light rock", mass: 1f, health: 100);
        var item2 = MakeBlockItem(10, 10, "Armor", mass: 2.5f, health: 300);

        var forward = MakeItemset(items: [item1, item2]);
        var reversed = MakeItemset(items: [item2, item1]);

        Assert.Equal(NetItemsetHash.Compute(forward), NetItemsetHash.Compute(reversed));
    }

    [Fact]
    public void Compute_ChangesWhenHeaderBlockOrProjectileChanges()
    {
        string baseline = NetItemsetHash.Compute(MakeItemset());

        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(key: "OtherItemset")));
        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(version: 2)));
        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(fingerprint: "different-fp")));
        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(items: [MakeBlockItem(1, 0, "Light rock", mass: 1f, health: 101)])));
        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(items: [MakeBlockItem(1, 9, "Light rock", mass: 1f, health: 100)])));
        Assert.NotEqual(baseline, NetItemsetHash.Compute(MakeItemset(projectileDamage: 99)));
    }

    [Fact]
    public void Compute_MatchesAndRejectsInSessionHandshake()
    {
        string serverHash = NetItemsetHash.Compute(MakeItemset(key: "Vanilla", version: 1));
        string matchingHash = NetItemsetHash.Compute(MakeItemset(key: "Vanilla", version: 1));
        string mismatchHash = NetItemsetHash.Compute(MakeItemset(key: "Modded", version: 1));

        var hub = new InMemoryNetHub();
        using var server = new ServerSession(hub.Server, serverHash);
        server.Start(NetProtocol.DefaultPort);

        using var goodClient = new ClientSession(hub.CreateClient(), matchingHash, "Good");
        using var badClient = new ClientSession(hub.CreateClient(), mismatchHash, "Bad");

        goodClient.Connect("127.0.0.1", NetProtocol.DefaultPort);
        badClient.Connect("127.0.0.1", NetProtocol.DefaultPort);

        for (int i = 0; i < 4; i++)
        {
            server.Poll();
            goodClient.Poll();
            badClient.Poll();
        }

        Assert.True(goodClient.IsJoined);
        Assert.Equal(ClientSessionState.Rejected, badClient.State);
        Assert.Equal(RejectReason.ItemsetMismatch, badClient.LastRejectReason);
    }

    static ItemDef MakeBlockItem(int itemId, int blockId, string name, float mass, int health)
    {
        var block = new BlockDef(
            blockId, mass, health, PowerToDrill: 1,
            Size: Vector3.One, ModelSize: Vector3.One, ModelPlacement: Vector3.Zero,
            Active: UnitFaces, Inactive: null, Power: null);
        return new ItemDef(
            itemId, "block", "blocks", name, string.Empty, new Rgb8(255, 255, 255),
            MaxStackSize: 100, ModelDepth: 0, PowerUsage: 0, Sprite: UnitCell,
            Block: block, Components: [], Extras: new Dictionary<string, string>(), Line: null);
    }

    static ItemsetDef MakeItemset(
        string key = "DefaultItemset",
        int version = 1,
        string fingerprint = "abc123",
        ItemDef[]? items = null,
        int projectileDamage = 15)
    {
        items ??= [MakeBlockItem(1, 0, "Light rock", mass: 1f, health: 100)];
        var projectiles = new Dictionary<int, ProjectileDef>
        {
            [1] = new(1, new Rgb8(255, 100, 50), projectileDamage, 2000, 0f, 30f, new Vector3(0.1f, 0.5f, 0.1f), null),
        };
        return new ItemsetDef
        {
            Path = "Blocksets/defaultItemset.xml",
            Header = new ItemsetHeader("Test Set", "Author", key, version, "default", "default"),
            Items = items,
            ItemsById = items.ToDictionary(i => i.ItemId),
            ItemsByBlockId = items.Where(i => i.Block is not null).ToDictionary(i => i.Block!.BlockId),
            Projectiles = projectiles,
            Blueprints = [],
            DefaultItems = [items.Min(i => i.ItemId)],
            Fingerprint = fingerprint,
        };
    }
}
