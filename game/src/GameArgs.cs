using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Shapes;

namespace OpenCorneroids.Game;

/// <summary>
/// User arguments, passed after "--" on the Godot command line, e.g.
/// <c>Godot --path game -- --itemset=auto --textures=SordsTextures --screenshot=shot.png</c>.
/// </summary>
public sealed class GameArgs
{
    /// <summary>An extra BYOA root to scan.</summary>
    public string? ByoaDir { get; private set; }

    /// <summary>Skip the menu: "auto" (the base install's itemset), or a list index, pack/key, pack id, itemset key or
    /// itemset name (see <see cref="OpenCorneroids.Content.ContentLibrary.FindItemset"/>).</summary>
    public string? Itemset { get; private set; }

    /// <summary>Texture pack ids to enable when skipping the menu.</summary>
    public List<string> TexturePacks { get; } = new();

    /// <summary>Save a screenshot of the world after it has rendered, then quit. Used to check the game runs.</summary>
    public string? ScreenshotPath { get; private set; }

    /// <summary>Place one of every placeable block in front of the player, through the normal edit path.
    /// Implies <see cref="Creative"/>, since a survival player could not have built it.</summary>
    public bool Showcase { get; private set; }

    /// <summary>Creative rules: instant mining, unlimited placing from the whole block palette, no inventory.</summary>
    public bool Creative { get; private set; }

    /// <summary>A window to open once the world has loaded ("inventory", "crafting", "console", "power", "help", or "debug"), so screenshots can show it.</summary>
    public string? Open { get; private set; }

    /// <summary>A main-menu page to open at start ("choose", "create", "multiplayer", "join", "host", "options", "gameplay", "graphics", "controls", "network", "sounds"), for screenshots.</summary>
    public string? Menu { get; private set; }

    /// <summary>Debug console commands executed once the world has loaded (<c>--console="mode creative;speed 3;tp 64 80 100"</c>).</summary>
    public List<string> ConsoleCommands { get; } = new();

    /// <summary>Equip the first console's binding tool ("wide" frames the whole ship; "close" stands within 3 m of a thruster).</summary>
    public string? BindConsole { get; private set; }

    /// <summary>Bind the first camera block on a ship (or the world) to that grid's first console.</summary>
    public bool BindCamera { get; private set; }

    /// <summary>Show the F3 technical/debug readout at the top-left from startup.</summary>
    public bool DebugHud { get; private set; }

    /// <summary>Items added to the survival inventory at start, from <c>--give=itemId:count[,itemId:count...]</c>.</summary>
    public List<(int ItemId, int Count)> Give { get; } = new();

    /// <summary>Saves a frame 15 times a second of game time into this folder until the screenshot is taken, to make
    /// short demo clips (frames are numbered PNGs).</summary>
    public string? RecordDir { get; private set; }

    /// <summary>Items left floating a metre in front of the player at the start (survival), for pickup tests.</summary>
    public List<(int ItemId, int Count)> Drop { get; } = new();

    /// <summary>Create a world with this name (from <see cref="Itemset"/>, or the base install's itemset) and save it
    /// at once, replacing any save of the same name.</summary>
    public string? NewWorld { get; private set; }

    /// <summary>Load the saved world with this name instead of showing the menu.</summary>
    public string? Load { get; private set; }

    /// <summary>Generator seed for a world created from the command line; <see cref="Persistence.WorldSaves.DefaultSeed"/> otherwise.</summary>
    public int? Seed { get; private set; }

    /// <summary>Save the world started from the command line right away and quit without rendering a screenshot.</summary>
    public bool QuitAfterSave { get; private set; }

    /// <summary>How multi-block face textures meet faces bigger than their region: stretched once (default) or repeated.</summary>
    public TextureMapping TextureMapping { get; private set; } = TextureMapping.Stretch;

    /// <summary>Initial orientation index (0..23) for placing multi-blocks.</summary>
    public int? Orientation { get; private set; }

    /// <summary>Select this item and aim at the asteroid so the placement ghost shows, for screenshots.</summary>
    public int? Preview { get; private set; }

    /// <summary>Select this item and aim into empty space near a ship or asteroid (so the empty-space ghost and red
    /// attachment line show), or with <c>--place</c> place it there.</summary>
    public int? PreviewSpace { get; private set; }

    /// <summary>Select the hotbar slot holding this item (survival), e.g. a weapon for a firing test.</summary>
    public int? Select { get; private set; }

    /// <summary>With <see cref="Preview"/> or <see cref="PreviewSpace"/>: place the previewed block there, through the
    /// normal placing rules (survival spends it), so a placed object can be saved and loaded without a mouse.</summary>
    public bool Place { get; private set; }

    /// <summary>
    /// <c>--beacon[=name]</c>: put the beacon tool in hand, and with a name put a beacon of that name ahead as its name
    /// window would, so the marker, the red box and the help text can be screenshotted. Empty string: the tool only.
    /// </summary>
    public string? Beacon { get; private set; }

    /// <summary>Move the camera close to the first placed multi-block of this item, for screenshots.</summary>
    public int? Focus { get; private set; }

    /// <summary>Open every door once the world is up, and keep them open (no auto-close), for screenshots.</summary>
    public bool OpenDoors { get; private set; }

    /// <summary>Build a small preset ship near the spawn of a new world, from the itemset's own blocks.</summary>
    public bool DemoShip { get; private set; }

    /// <summary>Press E on a console of the static world (the demo ship's, or the nearest), launching its structure.</summary>
    public bool Launch { get; private set; }

    /// <summary>Turn every ship by this many degrees about the world's up axis, to test turned ships.</summary>
    public float? TurnShip { get; private set; }

    /// <summary>Select this item and pin the aim to a face of a ship where it fits, so the ghost shows on the ship.</summary>
    public int? PreviewShip { get; private set; }

    /// <summary>As <see cref="PreviewShip"/>, then place the block there by the normal rules.</summary>
    public int? PlaceOnShip { get; private set; }

    /// <summary>Sit at the first ship's console and pilot it, with this view ("seat", "chase", or "fixed": the camera
    /// stays where it was, for before/after screenshots). When the world has no ship yet, this waits for the
    /// <c>--console</c> commands, which may build one (<c>stress ship 6000</c>).</summary>
    public string? Pilot { get; private set; }

    /// <summary>Automatic flight assistant on or off (default off: original console key bindings).</summary>
    public bool? FlightAssist { get; private set; }

    /// <summary>Fixed camera when aboard a ship on or off (default off).</summary>
    public bool? FixedCamera { get; private set; }

    /// <summary>Inertial dampeners on or off for the flight assistant (default on).</summary>
    public bool? Dampeners { get; private set; }

    /// <summary>Controls held down one after another, each for its seconds, as if the keys were pressed
    /// (<c>--hold=move_forward+ship_yaw_left:2</c>; repeat the argument for a sequence).</summary>
    public List<(string[] Actions, float Seconds)> Holds { get; } = new();

    /// <summary>Frame at which <c>--screenshot</c> is taken (or, with <c>--quit-after-save</c>, the world saved).</summary>
    public int? Frames { get; private set; }

    /// <summary>As <see cref="Frames"/>, but after this many seconds of game time (the clock <c>--hold</c> counts in),
    /// so the moment does not depend on the machine's frame rate. Wins over <see cref="Frames"/>.</summary>
    public float? Seconds { get; private set; }

    /// <summary>Ours: start a listen server when launching a world (<c>--host</c> or <c>--host=&lt;port&gt;</c>).</summary>
    public bool Host { get; private set; }

    /// <summary>Ours: optional UDP listen port override from <c>--host=&lt;port&gt;</c> (defaults to <c>sv_port</c>, 25712).</summary>
    public int? HostPort { get; private set; }

    /// <summary>Ours: remote server address from <c>--connect=&lt;addr[:port]&gt;</c>.</summary>
    public string? ConnectHost { get; private set; }

    /// <summary>Ours: remote server UDP port from <c>--connect=&lt;addr[:port]&gt;</c> (defaults to 25712).</summary>
    public int ConnectPort { get; private set; } = NetEndpointParser.DefaultPort;

    /// <summary>Ours: multiplayer player name override from <c>--name=&lt;player&gt;</c>.</summary>
    public string? PlayerName { get; private set; }

    /// <summary>Ours: run as a headless dedicated multiplayer server (<c>--server</c>).</summary>
    public bool DedicatedServer { get; private set; }

    public static GameArgs Parse(IEnumerable<string> args)
    {
        var parsed = new GameArgs();
        foreach (var arg in args)
        {
            var (name, value) = arg.Split('=', 2) is [var n, var v] ? (n, v) : (arg, "");
            switch (name)
            {
                case "--byoa-dir":
                    if (CliArgRules.TryRequireValue(name, value, out var byoaDir, out var byoaWarn)) parsed.ByoaDir = byoaDir;
                    else Godot.GD.PushWarning(byoaWarn);
                    break;
                case "--itemset": parsed.Itemset = value.Length > 0 ? value : "auto"; break;
                case "--textures": parsed.TexturePacks.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                case "--screenshot":
                    if (CliArgRules.TryRequireValue(name, value, out var screenshotPath, out var screenshotWarn)) parsed.ScreenshotPath = screenshotPath;
                    else Godot.GD.PushWarning(screenshotWarn);
                    break;
                case "--showcase": parsed.Showcase = parsed.Creative = true; break;
                case "--creative": parsed.Creative = true; break;
                case "--open": parsed.Open = value.ToLowerInvariant(); break;
                case "--menu": parsed.Menu = value.ToLowerInvariant(); break;
                case "--console":
                    if (!string.IsNullOrWhiteSpace(value)) parsed.ConsoleCommands.Add(value);
                    break;
                case "--debug-hud": parsed.DebugHud = true; break;
                case "--bind-console":
                    var bindMode = value.Length == 0 ? "wide" : value.ToLowerInvariant();
                    if (bindMode is "wide" or "close") parsed.BindConsole = bindMode;
                    else Godot.GD.PushWarning($"--bind-console: '{value}' is not wide or close");
                    break;
                case "--bind-camera": parsed.BindCamera = true; break;
                case "--give": parsed.Give.AddRange(ParseGive(value)); break;
                case "--drop": parsed.Drop.AddRange(ParseGive(value)); break;
                case "--record":
                    if (CliArgRules.TryRequireValue(name, value, out var recordDir, out var recordWarn)) parsed.RecordDir = recordDir;
                    else Godot.GD.PushWarning(recordWarn);
                    break;
                case "--new-world": parsed.NewWorld = value; break;
                case "--load":
                    if (CliArgRules.TryRequireValue(name, value, out var loadName, out var loadWarn)) parsed.Load = loadName;
                    else Godot.GD.PushWarning(loadWarn);
                    break;
                case "--quit-after-save": parsed.QuitAfterSave = true; break;
                case "--open-doors": parsed.OpenDoors = true; break;
                case "--place": parsed.Place = true; break;
                case "--demo-ship": parsed.DemoShip = true; break;
                case "--launch": parsed.Launch = true; break;
                case "--turn-ship":
                    if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var turn) &&
                        float.IsFinite(turn))
                        parsed.TurnShip = turn;
                    else Godot.GD.PushWarning($"--turn-ship: '{value}' is not a number of degrees");
                    break;
                case "--pilot":
                    var view = value.Length == 0 ? "seat" : value.ToLowerInvariant();
                    if (view is "seat" or "chase" or "fixed") parsed.Pilot = view;
                    else Godot.GD.PushWarning($"--pilot: '{value}' is not seat, chase or fixed");
                    break;
                case "--flight-assist":
                    if (value.Length == 0) parsed.FlightAssist = true;
                    else if (value.ToLowerInvariant() is "on" or "off") parsed.FlightAssist = value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    else Godot.GD.PushWarning($"--flight-assist: '{value}' is not on or off");
                    break;
                case "--fixed-camera":
                    if (value.Length == 0) parsed.FixedCamera = true;
                    else if (value.ToLowerInvariant() is "on" or "off") parsed.FixedCamera = value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    else Godot.GD.PushWarning($"--fixed-camera: '{value}' is not on or off");
                    break;
                case "--dampeners":
                    if (value.ToLowerInvariant() is "on" or "off") parsed.Dampeners = value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    else Godot.GD.PushWarning($"--dampeners: '{value}' is not on or off");
                    break;
                case "--hold":
                    if (ParseHold(value) is { } hold) parsed.Holds.Add(hold);
                    else Godot.GD.PushWarning($"--hold: '{value}' is not action[+action...]:seconds");
                    break;
                case "--frames":
                    if (InvariantParsing.TryParseInt(value, out var frames) && frames > 0) parsed.Frames = frames;
                    else Godot.GD.PushWarning($"--frames: '{value}' is not a positive whole number");
                    break;
                case "--seconds":
                    if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) &&
                        float.IsFinite(seconds) && seconds > 0)
                        parsed.Seconds = seconds;
                    else Godot.GD.PushWarning($"--seconds: '{value}' is not a positive number of seconds");
                    break;
                case "--preview-ship":
                    if (InvariantParsing.TryParseInt(value, out var previewShip)) parsed.PreviewShip = previewShip;
                    else Godot.GD.PushWarning($"--preview-ship: '{value}' is not an item id");
                    break;
                case "--place-on-ship":
                    if (InvariantParsing.TryParseInt(value, out var placeOnShip)) parsed.PlaceOnShip = placeOnShip;
                    else Godot.GD.PushWarning($"--place-on-ship: '{value}' is not an item id");
                    break;
                case "--texture-mapping":
                    if (Enum.TryParse<TextureMapping>(value, ignoreCase: true, out var mapping) && Enum.IsDefined(mapping))
                        parsed.TextureMapping = mapping;
                    else Godot.GD.PushWarning($"--texture-mapping: '{value}' is not stretch or tile");
                    break;
                case "--orientation":
                    if (InvariantParsing.TryParseInt(value, out var orientation) && Simulation.Shapes.Orientation.IsValidIndex(orientation))
                        parsed.Orientation = orientation;
                    else Godot.GD.PushWarning($"--orientation: '{value}' is not a whole number from 0 to 23");
                    break;
                case "--preview":
                    if (InvariantParsing.TryParseInt(value, out var preview)) parsed.Preview = preview;
                    else Godot.GD.PushWarning($"--preview: '{value}' is not an item id");
                    break;
                case "--preview-space":
                    if (InvariantParsing.TryParseInt(value, out var previewSpace)) parsed.PreviewSpace = previewSpace;
                    else Godot.GD.PushWarning($"--preview-space: '{value}' is not an item id");
                    break;
                case "--beacon": parsed.Beacon = value; break;
                case "--select":
                    if (InvariantParsing.TryParseInt(value, out var select)) parsed.Select = select;
                    else Godot.GD.PushWarning($"--select: '{value}' is not an item id");
                    break;
                case "--focus":
                    if (InvariantParsing.TryParseInt(value, out var focus)) parsed.Focus = focus;
                    else Godot.GD.PushWarning($"--focus: '{value}' is not an item id");
                    break;
                case "--seed":
                    if (InvariantParsing.TryParseInt(value, out var seed)) parsed.Seed = seed;
                    else Godot.GD.PushWarning($"--seed: '{value}' is not a whole number");
                    break;
                case "--host":
                    if (value.Length == 0)
                    {
                        parsed.Host = true;
                        parsed.HostPort = null;
                    }
                    else if (NetEndpointParser.TryParseListenPort(value, out var hostPort, out var hostPortError))
                    {
                        parsed.Host = true;
                        parsed.HostPort = hostPort;
                    }
                    else Godot.GD.PushWarning($"--host: {hostPortError}");
                    break;
                case "--connect":
                    if (NetEndpointParser.TryParse(value, NetEndpointParser.DefaultPort, out var connectHost, out var connectPort, out var connectError))
                    {
                        parsed.ConnectHost = connectHost;
                        parsed.ConnectPort = connectPort;
                    }
                    else Godot.GD.PushWarning($"--connect: {connectError}");
                    break;
                case "--name":
                    if (Simulation.Settings.Cvars.PlayerName.TryParseString(value, out var playerName, out var nameError))
                        parsed.PlayerName = playerName;
                    else Godot.GD.PushWarning($"--name: {nameError}");
                    break;
                case "--server":
                    parsed.DedicatedServer = true;
                    if (value.Length > 0)
                    {
                        if (NetEndpointParser.TryParseListenPort(value, out var serverPort, out var serverPortError))
                            parsed.HostPort = serverPort;
                        else Godot.GD.PushWarning($"--server: {serverPortError}");
                    }
                    break;
            }
        }
        return parsed;
    }

    /// <summary>"move_forward+ship_yaw_left:2.5" → ([move_forward, ship_yaw_left], 2.5), or null when malformed.</summary>
    static (string[], float)? ParseHold(string value)
    {
        int colon = value.LastIndexOf(':');
        if (colon <= 0) return null;
        var actions = value[..colon].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (actions.Length == 0 || !float.TryParse(value[(colon + 1)..], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !float.IsFinite(seconds) || seconds <= 0)
            return null;
        return (actions, seconds);
    }

    /// <summary>"55:1,10:5" → (55,1), (10,5). A bare id gives one; malformed entries are skipped with a warning.</summary>
    static IEnumerable<(int, int)> ParseGive(string value)
    {
        foreach (var entry in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split(':', 2);
            int count = 1;
            if (InvariantParsing.TryParseInt(parts[0], out var itemId) && (parts.Length == 1 || InvariantParsing.TryParseInt(parts[1], out count)) && count > 0)
                yield return (itemId, count);
            else
                Godot.GD.PushWarning($"--give: ignoring '{entry}', expected itemId:count");
        }
    }
}
