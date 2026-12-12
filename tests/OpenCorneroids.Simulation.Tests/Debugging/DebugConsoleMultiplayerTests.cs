using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Debugging;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Settings;
using static OpenCorneroids.Simulation.Tests.Items.Support.TestItems;

namespace OpenCorneroids.Simulation.Tests.Debugging;

public sealed class DebugConsoleMultiplayerTests
{
    sealed class DefaultHost : IDebugConsoleHost
    {
        public ItemsetDef Itemset { get; } = Set();
        public Inventory Inventory { get; }
        public Suit? Suit { get; }
        public DefaultHost()
        {
            Inventory = Inventory.ForItemset(Itemset);
            Suit = new Suit(Itemset);
        }
        public bool Creative => false;
        public void SetCreative(bool creative) { }
        public Vector3 Position => new(1f, 2f, 3f);
        public Vector3 Velocity => Vector3.Zero;
        public Vector3 SpawnPosition => Vector3.Zero;
        public void Teleport(Vector3 position) { }
        public bool Noclip { get; set; }
        public bool Respawn() => false;
        public bool TeleportToAim(float stopShort, out string message) { message = ""; return false; }
        public string? Bind(string arguments) => null;
        public IReadOnlyList<string> Bindings => [];
        public int CreatureCount => 0;
        public int ClearCreatures() => 0;
        public string SpawnCreature(Simulation.Creatures.CreatureKind kind) => "";
        public CvarStore Cvars { get; } = new();
        public bool TryReadConfig(string name, out string text, out string error) { text = ""; error = "missing"; return false; }
        public string? WriteUserConfig() => null;
        public IReadOnlyList<DebugShipSummary> Ships => [];
        public bool TryTeleportToShip(string? selector, out string message) { message = ""; return false; }
        public string SpawnDemoShip() => "";
        public string LaunchTargetedOrNearestShip() => "";
        public int ClearShips() => 0;
        public string ImportShip(string path) => "";
        public string ExportShip(string? selector, string path) => "";
        public string? SaveWorld() => null;
    }

    sealed class OnlineHost : IDebugConsoleHost
    {
        readonly DefaultHost _inner = new();

        public string? LastConnectEndpoint { get; private set; }
        public int DisconnectCalls { get; private set; }
        public string? StatusText { get; set; }
        public (string Target, string? Reason)? LastKick { get; private set; }
        public string? LastSay { get; private set; }

        public ItemsetDef Itemset => _inner.Itemset;
        public Inventory Inventory => _inner.Inventory;
        public Suit? Suit => _inner.Suit;
        public bool Creative => _inner.Creative;
        public void SetCreative(bool creative) => _inner.SetCreative(creative);
        public Vector3 Position => _inner.Position;
        public Vector3 Velocity => _inner.Velocity;
        public Vector3 SpawnPosition => _inner.SpawnPosition;
        public void Teleport(Vector3 position) => _inner.Teleport(position);
        public bool Noclip { get => _inner.Noclip; set => _inner.Noclip = value; }
        public bool Respawn() => _inner.Respawn();
        public bool TeleportToAim(float stopShort, out string message) => _inner.TeleportToAim(stopShort, out message);
        public string? Bind(string arguments) => _inner.Bind(arguments);
        public IReadOnlyList<string> Bindings => _inner.Bindings;
        public int CreatureCount => _inner.CreatureCount;
        public int ClearCreatures() => _inner.ClearCreatures();
        public string SpawnCreature(Simulation.Creatures.CreatureKind kind) => _inner.SpawnCreature(kind);
        public CvarStore Cvars => _inner.Cvars;
        public bool TryReadConfig(string name, out string text, out string error) => _inner.TryReadConfig(name, out text, out error);
        public string? WriteUserConfig() => _inner.WriteUserConfig();
        public IReadOnlyList<DebugShipSummary> Ships => _inner.Ships;
        public bool TryTeleportToShip(string? selector, out string message) => _inner.TryTeleportToShip(selector, out message);
        public string SpawnDemoShip() => _inner.SpawnDemoShip();
        public string LaunchTargetedOrNearestShip() => _inner.LaunchTargetedOrNearestShip();
        public int ClearShips() => _inner.ClearShips();
        public string ImportShip(string path) => _inner.ImportShip(path);
        public string ExportShip(string? selector, string path) => _inner.ExportShip(selector, path);
        public string? SaveWorld() => _inner.SaveWorld();

        public string Connect(string endpoint)
        {
            LastConnectEndpoint = endpoint;
            return $"Connecting to {endpoint}...";
        }

        public string Disconnect()
        {
            DisconnectCalls++;
            return "Disconnected from server.";
        }

        public string? NetworkStatus() => StatusText;

        public string Kick(string target, string? reason)
        {
            LastKick = (target, reason);
            return reason is null ? $"Kicked {target}." : $"Kicked {target} ({reason}).";
        }

        public string Say(string message)
        {
            LastSay = message;
            return $"[Chat] Astronaut: {message}";
        }
    }

    [Fact]
    public void String_cvar_works_across_console_commands()
    {
        var console = new DebugConsole();
        var host = new DefaultHost();

        var shown = console.Execute("cl_name", host);
        Assert.False(shown.IsError);
        Assert.Contains("cl_name = \"Astronaut\"", shown.Lines[0]);
        Assert.Contains("default \"Astronaut\"", shown.Lines[0]);
        Assert.Contains("max 24 chars", shown.Lines[0]);

        var set = console.Execute("cl_name \"Space Ace\"", host);
        Assert.False(set.IsError);
        Assert.Equal("cl_name = \"Space Ace\"", set.Lines[0]);
        Assert.Equal("Space Ace", host.Cvars.GetString(Cvars.PlayerName));

        var unquoted = console.Execute("cl_name Major Tom", host);
        Assert.False(unquoted.IsError);
        Assert.Equal("Major Tom", host.Cvars.GetString(Cvars.PlayerName));

        var sanitized = console.Execute("cl_name \"Evil;sv_cheats 1\"", host);
        Assert.False(sanitized.IsError);
        Assert.Equal("Evilsv_cheats 1", host.Cvars.GetString(Cvars.PlayerName));
        Assert.False(host.Cvars.CheatsEnabled);

        var empty = console.Execute("cl_name \"\"", host);
        Assert.True(empty.IsError);
        Assert.Equal("Evilsv_cheats 1", host.Cvars.GetString(Cvars.PlayerName));

        var diff = console.Execute("differences", host);
        Assert.Contains(diff.Lines, l => l.Contains("cl_name = \"Evilsv_cheats 1\"") && l.Contains("default \"Astronaut\""));

        var list = console.Execute("cvarlist cl_name", host);
        Assert.Contains(list.Lines, l => l.Contains("cl_name") && l.Contains("\"Evilsv_cheats 1\""));

        var found = console.Execute("find display name", host);
        Assert.Contains(found.Lines, l => l.Contains("cl_name = \"Evilsv_cheats 1\""));

        var help = console.Execute("help cl_name", host);
        Assert.Contains("cl_name = \"Evilsv_cheats 1\"", help.Lines[0]);

        Assert.True(console.Execute("toggle cl_name", host).IsError);

        var reset = console.Execute("cl_name reset", host);
        Assert.False(reset.IsError);
        Assert.Equal("Astronaut", host.Cvars.GetString(Cvars.PlayerName));
        Assert.Contains("(default)", reset.Lines[0]);
    }

    [Fact]
    public void Locked_server_rules_are_refused_in_console_while_user_preferences_stay_editable()
    {
        var console = new DebugConsole();
        var host = new DefaultHost();
        host.Cvars.Set(Cvars.ShipMaxSpeed, 35);
        host.Cvars.Set(Cvars.Port, 25719);
        host.Cvars.ServerRulesLocked = true;

        var setRule = console.Execute("sv_ship_max_speed 50", host);
        Assert.True(setRule.IsError);
        Assert.Equal(CvarStore.ServerRulesLockedError, setRule.Lines[0]);
        Assert.Equal(35, host.Cvars.Get(Cvars.ShipMaxSpeed));

        var resetSingle = console.Execute("reset sv_ship_max_speed", host);
        Assert.True(resetSingle.IsError);
        Assert.Equal(CvarStore.ServerRulesLockedError, resetSingle.Lines[0]);
        Assert.Equal(35, host.Cvars.Get(Cvars.ShipMaxSpeed));

        var resetRules = console.Execute("reset rules", host);
        Assert.True(resetRules.IsError);
        Assert.Equal(CvarStore.ServerRulesLockedError, resetRules.Lines[0]);
        Assert.Equal(35, host.Cvars.Get(Cvars.ShipMaxSpeed));

        var toggleRule = console.Execute("toggle sv_ricochet", host);
        Assert.True(toggleRule.IsError);
        Assert.Equal(CvarStore.ServerRulesLockedError, toggleRule.Lines[0]);

        // User preferences still work and reset cleanly.
        Assert.False(console.Execute("cl_name Pilot", host).IsError);
        Assert.False(console.Execute("cl_interp 0.2", host).IsError);
        Assert.Equal("Pilot", host.Cvars.GetString(Cvars.PlayerName));
        Assert.Equal(0.2, host.Cvars.Get(Cvars.Interp), 6);

        var resetAll = console.Execute("reset all", host);
        Assert.True(resetAll.IsError);
        Assert.Contains(CvarStore.ServerRulesLockedError, resetAll.Lines);
        Assert.Equal("Astronaut", host.Cvars.GetString(Cvars.PlayerName));
        Assert.Equal(0.1, host.Cvars.Get(Cvars.Interp), 6);
        Assert.Equal(35, host.Cvars.Get(Cvars.ShipMaxSpeed));
    }

    [Fact]
    public void Default_host_returns_offline_messages_and_status_matches_pos()
    {
        var console = new DebugConsole();
        var host = new DefaultHost();

        var pos = console.Execute("pos", host);
        var status = console.Execute("status", host);
        Assert.False(status.IsError);
        Assert.Equal(pos.Lines, status.Lines);

        var connect = console.Execute("connect 127.0.0.1", host);
        Assert.False(connect.IsError);
        Assert.Equal("Multiplayer connection is not available in this context.", connect.Lines[0]);

        var disconnect = console.Execute("disconnect", host);
        Assert.False(disconnect.IsError);
        Assert.Equal("Not connected to a multiplayer session.", disconnect.Lines[0]);

        var kick = console.Execute("kick Bob", host);
        Assert.False(kick.IsError);
        Assert.Equal("Only the server host can kick players.", kick.Lines[0]);

        var say = console.Execute("say hello", host);
        Assert.False(say.IsError);
        Assert.Equal("Chat is only available in multiplayer.", say.Lines[0]);
    }

    [Fact]
    public void Multiplayer_commands_validate_arguments_and_forward_to_online_host()
    {
        var console = new DebugConsole();
        var host = new OnlineHost
        {
            StatusText = "Network: Connected to 127.0.0.1:25712 (ping 12 ms)\nPlayers (2/8): Astronaut, Pilot",
        };

        // Usage and validation errors.
        Assert.True(console.Execute("connect", host).IsError);
        Assert.True(console.Execute("connect :25712", host).IsError);
        Assert.True(console.Execute("connect 127.0.0.1:0", host).IsError);
        Assert.True(console.Execute("connect 127.0.0.1:70000", host).IsError);
        Assert.True(console.Execute("kick", host).IsError);
        Assert.True(console.Execute("say", host).IsError);
        Assert.True(console.Execute("say \"   \"", host).IsError);

        // connect uses sv_port by default, or explicit port, including bracketed IPv6.
        var c1 = console.Execute("connect 127.0.0.1", host);
        Assert.False(c1.IsError);
        Assert.Equal("127.0.0.1:25712", host.LastConnectEndpoint);

        var c2 = console.Execute("connect 127.0.0.1:25719", host);
        Assert.False(c2.IsError);
        Assert.Equal("127.0.0.1:25719", host.LastConnectEndpoint);

        var c3 = console.Execute("connect [::1]:25715", host);
        Assert.False(c3.IsError);
        Assert.Equal("[::1]:25715", host.LastConnectEndpoint);

        // disconnect
        var dc = console.Execute("disconnect", host);
        Assert.False(dc.IsError);
        Assert.Equal(1, host.DisconnectCalls);

        // kick with and without reason (including quoted player name)
        var k1 = console.Execute("kick Bob", host);
        Assert.False(k1.IsError);
        Assert.Equal(("Bob", (string?)null), host.LastKick);

        var k2 = console.Execute("kick \"Space Ace\" breaking spawn", host);
        Assert.False(k2.IsError);
        Assert.Equal(("Space Ace", "breaking spawn"), host.LastKick);

        // say joins all words
        var s = console.Execute("say hello space crew!", host);
        Assert.False(s.IsError);
        Assert.Equal("hello space crew!", host.LastSay);

        // status includes both position/mode lines and network status lines
        var st = console.Execute("status", host);
        Assert.False(st.IsError);
        Assert.Equal(4, st.Lines.Count);
        Assert.StartsWith("Position:", st.Lines[0]);
        Assert.StartsWith("Mode:", st.Lines[1]);
        Assert.Equal("Network: Connected to 127.0.0.1:25712 (ping 12 ms)", st.Lines[2]);
        Assert.Equal("Players (2/8): Astronaut, Pilot", st.Lines[3]);
    }
}
