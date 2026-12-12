using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Debugging;

/// <summary>Summary of a floating ship in the world for <c>ships</c> and <c>tp ship</c>.</summary>
public readonly record struct DebugShipSummary(string Name, int BlockCount, float Mass, Vector3 Position, float Speed);

/// <summary>Result of running one or more console commands.</summary>
/// <param name="Lines">Output lines to print in the console log.</param>
/// <param name="IsError">True when any command reported an error or unknown syntax.</param>
/// <param name="ClearLog">True when <c>clear</c>/<c>cls</c> was run so prior log lines should be cleared first.</param>
public sealed record DebugConsoleResult(IReadOnlyList<string> Lines, bool IsError = false, bool ClearLog = false)
{
    /// <summary>For each of <see cref="Lines"/>, whether it reports an error, so one failed command in a batch does not
    /// colour the rest. Empty means every line takes <see cref="IsError"/>.</summary>
    public IReadOnlyList<bool> LineErrors { get; init; } = [];

    public bool IsErrorLine(int index) => index < LineErrors.Count ? LineErrors[index] : IsError;
}

/// <summary>
/// Bridge implemented by the active world session so the Godot-free <see cref="DebugConsole"/> can inspect and
/// manipulate game state (mode, speed, teleportation, noclip, suit, inventory, ships, camera FOV, world saves).
/// </summary>
public interface IDebugConsoleHost
{
    ItemsetDef Itemset { get; }
    Inventory Inventory { get; }
    Suit? Suit { get; }
    bool Creative { get; }
    void SetCreative(bool creative);

    Vector3 Position { get; }
    Vector3 Velocity { get; }
    Vector3 SpawnPosition { get; }
    void Teleport(Vector3 position);

    bool Noclip { get; set; }

    /// <summary>Respawns a dead player as the death window's button does; false when the player is not dead.</summary>
    bool Respawn();

    /// <summary>Moves the player to <paramref name="stopShort"/> metres before the block they aim at (up to 256 m away).</summary>
    bool TeleportToAim(float stopShort, out string message);

    /// <summary><c>bind &lt;key&gt; &lt;action&gt;</c>: binds a key as the Controls window does; null, or what was wrong.</summary>
    string? Bind(string arguments);

    /// <summary>The Controls window's rows as "action = key" lines.</summary>
    IReadOnlyList<string> Bindings { get; }

    /// <summary>Creatures alive in the world.</summary>
    int CreatureCount { get; }

    /// <summary>Removes every creature; returns how many there were.</summary>
    int ClearCreatures();

    /// <summary>Spawns a creature where the player aims; returns what happened.</summary>
    string SpawnCreature(Creatures.CreatureKind kind);

    /// <summary>The settings of this session: world rules and player preferences.</summary>
    CvarStore Cvars { get; }

    /// <summary>Reads a config file for <c>exec</c>; <paramref name="name"/> is as typed (".cfg" may be left out).</summary>
    bool TryReadConfig(string name, out string text, out string error);

    /// <summary>Writes the player's preferences to their config file now; null, or what went wrong.</summary>
    string? WriteUserConfig();

    IReadOnlyList<DebugShipSummary> Ships { get; }
    bool TryTeleportToShip(string? selector, out string message);
    string SpawnDemoShip();
    string LaunchTargetedOrNearestShip();
    int ClearShips();
    string ImportShip(string path);
    string ExportShip(string? selector, string path);
    string? SaveWorld();

    /// <summary>Ours: builds a <c>stress</c> scene (a huge ship, a gun battery, a swarm, a field of multi-blocks) for
    /// measuring performance; returns what was built, with its block, object and creature counts.</summary>
    string Stress(StressRequest request) => "Stress tests need a running world.";

    /// <summary>Ours: connects to a multiplayer server at <paramref name="endpoint"/> (<c>addr[:port]</c>).</summary>
    string Connect(string endpoint) => "Multiplayer connection is not available in this context.";

    /// <summary>Ours: disconnects from the current multiplayer session.</summary>
    string Disconnect() => "Not connected to a multiplayer session.";

    /// <summary>Ours: returns multiplayer status lines for <c>status</c>, or null when offline.</summary>
    string? NetworkStatus() => null;

    /// <summary>Ours: kicks <paramref name="target"/> from a hosted multiplayer server with an optional reason.</summary>
    string Kick(string target, string? reason) => "Only the server host can kick players.";

    /// <summary>Ours: sends a chat message in multiplayer.</summary>
    string Say(string message) => "Chat is only available in multiplayer.";
}

/// <summary>
/// In-game developer/debug console command parser, history buffer, tab-completer and command executor.
/// Pure C# so every command and edge case is unit-tested outside Godot.
/// </summary>
public sealed partial class DebugConsole
{
    /// <summary>How deep <c>exec</c> may nest config files inside config files.</summary>
    public const int MaxExecDepth = 8;

    public sealed record CommandHelp(string Name, string Usage, string Summary, params string[] Aliases);

    /// <summary>A named set of settings: a few console lines, run like a config file.</summary>
    public sealed record Preset(string Name, string Summary, string Commands);

    public static readonly IReadOnlyList<Preset> Presets =
    [
        new("original", "The original game's rules and ship controls (the default).",
            "reset rules; cl_flight_assist 0; cl_fixed_camera 0"),
        new("assisted", "Ours: the automatic flight assistant and a level camera aboard ships; rules unchanged.",
            "cl_flight_assist 1; cl_fixed_camera 1"),
    ];

    public static readonly IReadOnlyList<CommandHelp> Catalog =
    [
        new("help", "help [command|setting]", "List all commands or show detailed usage for one command or setting.", "?"),
        new("<setting>", "<setting> [value]", "Show a setting (with its default, range and meaning) or set it, e.g. 'sv_ricochet 1'."),
        new("find", "find <text>", "List settings whose name or description contains the text.", "search"),
        new("cvarlist", "cvarlist [prefix]", "List every setting and its value (e.g. 'cvarlist sv_ship').", "cvars"),
        new("differences", "differences", "List the settings that differ from the original preset.", "diff"),
        new("toggle", "toggle <setting>", "Flip an on/off setting."),
        new("reset", "reset <setting|rules|prefs|all>", "Set one setting, all world rules (sv_), all preferences (cl_) or everything back to default."),
        new("preset", "preset [name]", "List presets or apply one ('preset original' restores the original game)."),
        new("exec", "exec <file[.cfg]>", "Run the commands in a config file from the game's config folder."),
        new("writeconfig", "writeconfig", "Save your preferences (cl_ settings) to config.cfg now.", "host_writeconfig"),
        new("bind", "bind [<key> <action>]", "List the key bindings, or bind a key to an action, e.g. bind Q interact (saved in config.cfg)."),
        new("mode", "mode [creative|survival|toggle]", "Switch between Creative and Survival mode (or toggle).", "gamemode", "gm", "creative", "survival"),
        new("speed", "speed [0.1..50|reset]", "Show or set the astronaut speed multiplier, sv_player_speed_scale (cheat).", "flyspeed", "movespeed"),
        new("tp", "tp <x> <y> <z> | tp spawn | tp center | tp aim [m] | tp ship [name|#]", "Teleport to coordinates (supports ~ relative offsets), spawn, center, just short of the aimed block, or a ship (cheat).", "teleport"),
        new("pos", "pos", "Show current position, velocity, mode, speed, noclip, and ship count.", "where", "coords"),
        new("status", "status", "Show current position, mode, ship count, and multiplayer status when connected."),
        new("noclip", "noclip [on|off]", "Toggle or set flying through solid blocks (cheat).", "nc"),
        new("god", "god [on|off]", "Toggle or set unlimited suit health and power in survival (cheat).", "invincible"),
        new("give", "give <id|name> [count]", "Give items by ID or name, e.g. give 51 1, give minigun, give 10:64 (cheat).", "item"),
        new("items", "items [filter]", "List item IDs and names in the current itemset matching an optional filter."),
        new("kit", "kit", "Add the itemset's starting kit to the inventory (cheat)."),
        new("clearinv", "clearinv", "Remove all items from the survival inventory.", "clearinventory"),
        new("heal", "heal", "Restore suit health and power to full (cheat)."),
        new("kill", "kill", "Die at once (survival), as Source's kill does; respawn from the death window.", "suicide"),
        new("respawn", "respawn", "Respawn after dying, as the death window's button does."),
        new("creatures", "creatures [clear]", "Count the creatures in the world, or remove them all."),
        new("spawn", "spawn <parasite|egg|needle|scavenger>", "Spawn a creature on the aimed asteroid, or ahead for flyers (cheat).", "summon"),
        new("health", "health <amount>", "Set suit health in survival (cheat).", "hp"),
        new("power", "power <amount>", "Set suit power in survival (cheat)."),
        new("fov", "fov [45..135|reset]", "Show or set the field of view, cl_fov (default 90)."),
        new("assist", "assist [on|off]", "Toggle or set the automatic flight assistant, cl_flight_assist."),
        new("fixedcam", "fixedcam [on|off]", "Toggle or set the level camera aboard ships, cl_fixed_camera."),
        new("ships", "ships", "List active ships in the world with block count, mass, position and speed."),
        new("spawnship", "spawnship", "Build and launch a ready-to-fly demo ship near the player.", "demoship"),
        new("importship", "importship <path.sbs>", "Import and spawn a Spacebox structure (.sbs) into the world.", "sbsimport", "import"),
        new("exportship", "exportship [ship#|name] <path.sbs>", "Export a ship to a Spacebox structure file (.sbs).", "sbsexport", "export"),
        new("launch", "launch", "Launch the aimed structure (or nearest world console) as a ship."),
        new("clearships", "clearships", "Remove all floating ships from the world."),
        new("stress", StressTest.Usage, "Ours: build a big scene to measure with the F3 readout: a launched hull of about n blocks with fittings, a gun platform, n creatures, or n multi-blocks (cheat)."),
        new("connect", "connect <addr[:port]>", "Ours: connect to a multiplayer server (default port from sv_port, 25712)."),
        new("disconnect", "disconnect", "Ours: disconnect from the current multiplayer session."),
        new("kick", "kick <name> [reason]", "Ours: kick a player from a hosted multiplayer server."),
        new("say", "say <message>", "Ours: send a chat message in multiplayer."),
        new("save", "save", "Save the world immediately."),
        new("clear", "clear", "Clear the debug console output log.", "cls"),
    ];

    readonly record struct CommandOutcome(IReadOnlyList<string> Lines, bool IsError = false, bool Clear = false);

    delegate CommandOutcome SimpleCommand(List<string> args, IDebugConsoleHost host);
    delegate bool BatchCommand(List<string> args, IDebugConsoleHost host, int depth, Output output);

    sealed record CommandEntry(bool IsCheat, SimpleCommand? Simple = null, BatchCommand? Batch = null);

    static readonly Dictionary<string, CommandEntry> Commands = BuildCommandTable();

    static Dictionary<string, CommandEntry> BuildCommandTable()
    {
        var table = new Dictionary<string, CommandEntry>(StringComparer.OrdinalIgnoreCase);

        void Register(SimpleCommand handler, params string[] names)
        {
            var entry = new CommandEntry(IsCheat: false, Simple: handler);
            foreach (var name in names) table.Add(name, entry);
        }

        void RegisterCheat(SimpleCommand handler, params string[] names)
        {
            var entry = new CommandEntry(IsCheat: true, Simple: handler);
            foreach (var name in names) table.Add(name, entry);
        }

        void RegisterBatch(BatchCommand handler, params string[] names)
        {
            var entry = new CommandEntry(IsCheat: false, Batch: handler);
            foreach (var name in names) table.Add(name, entry);
        }

        // Settings, help, presets, config and bindings
        RegisterBatch(RunExec, "exec");
        RegisterBatch(RunPreset, "preset");
        Register(RunHelp, "help", "?");
        Register(RunFind, "find", "search");
        Register(RunCvarList, "cvarlist", "cvars");
        Register(RunDifferences, "differences", "diff");
        Register(RunToggleCvar, "toggle");
        Register(RunReset, "reset");
        Register(RunBind, "bind");
        Register(RunWriteConfig, "writeconfig", "host_writeconfig");

        // Console, mode, motion and camera shortcuts
        Register(RunClear, "clear", "cls");
        Register(RunCreative, "creative");
        Register(RunSurvival, "survival");
        Register(RunMode, "mode", "gamemode", "gm");
        Register(RunSpeed, "speed", "flyspeed", "movespeed");
        RegisterCheat(RunTeleport, "tp", "teleport");
        Register(RunPos, "pos", "where", "coords");
        Register(RunStatus, "status");
        RegisterCheat(RunNoclip, "noclip", "nc");
        Register(RunFov, "fov");
        Register(RunAssist, "assist");
        Register(RunFixedCam, "fixedcam");

        // Suit, survival, items and creatures
        RegisterCheat(RunGod, "god", "invincible");
        RegisterCheat(RunGive, "give", "item");
        Register(RunItems, "items");
        RegisterCheat(RunKit, "kit");
        Register(RunClearInventory, "clearinv", "clearinventory");
        RegisterCheat(RunHeal, "heal");
        Register(RunKill, "kill", "suicide");
        Register(RunRespawn, "respawn");
        Register(RunCreatures, "creatures");
        RegisterCheat(RunSpawn, "spawn", "summon");
        RegisterCheat(RunHealth, "health", "hp");
        RegisterCheat(RunPower, "power");

        // Ships, import/export, stress, multiplayer and save
        Register(RunShips, "ships");
        RegisterCheat(RunStress, "stress");
        Register(RunSpawnShip, "spawnship", "demoship");
        Register(RunImportShip, "importship", "sbsimport", "import");
        Register(RunExportShip, "exportship", "sbsexport", "export");
        Register(RunLaunch, "launch");
        Register(RunClearShips, "clearships");
        Register(RunConnect, "connect");
        Register(RunDisconnect, "disconnect");
        Register(RunKick, "kick");
        Register(RunSay, "say");
        Register(RunSave, "save");

        return table;
    }

    static CommandOutcome Ok(string line) => new([line]);
    static CommandOutcome Ok(IReadOnlyList<string> lines) => new(lines);
    static CommandOutcome Error(string message) => new([message], IsError: true);

    readonly List<string> _history = [];
    int _historyIndex = -1;
    string _savedDraft = "";

    public IReadOnlyList<string> History => _history;

    /// <summary>Executes one command line (or semicolon-separated batch of commands) against <paramref name="host"/>.</summary>
    public DebugConsoleResult Execute(string rawLine, IDebugConsoleHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (string.IsNullOrWhiteSpace(rawLine))
            return new DebugConsoleResult([]);

        var trimmed = rawLine.Trim();
        if (_history.Count == 0 || !string.Equals(_history[^1], trimmed, StringComparison.Ordinal))
            _history.Add(trimmed);
        _historyIndex = -1;
        _savedDraft = "";

        var output = new Output();
        var (anyError, clearLog) = RunLine(trimmed, host, 0, output);
        return new DebugConsoleResult(output.Lines, anyError, clearLog) { LineErrors = output.Errors };
    }

    /// <summary>Output lines, each marked with whether it reports an error.</summary>
    sealed class Output
    {
        public List<string> Lines { get; } = [];
        public List<bool> Errors { get; } = [];

        public void Add(IEnumerable<string> lines, bool error)
        {
            foreach (var line in lines)
            {
                Lines.Add(line);
                Errors.Add(error);
            }
        }

        public void Add(string line, bool error = false) => Add([line], error);

        public void Clear()
        {
            Lines.Clear();
            Errors.Clear();
        }
    }

    /// <summary>Runs one line of statements into <paramref name="output"/>; <paramref name="depth"/> counts nested execs.</summary>
    static (bool Error, bool Clear) RunLine(string line, IDebugConsoleHost host, int depth, Output output)
    {
        bool anyError = false, clearLog = false;
        foreach (var segment in SplitStatements(line))
        {
            var tokens = Tokenize(segment);
            if (tokens.Count == 0) continue;
            bool cheatsBefore = host.Cvars.CheatsEnabled;
            var cmd = tokens[0];
            var args = tokens.Skip(1).ToList();

            Commands.TryGetValue(cmd, out var entry);
            if (entry is { IsCheat: true } && !host.Cvars.CheatsEnabled)
            {
                output.Add($"'{cmd}' is a cheat; set sv_cheats 1 first.", true);
                anyError = true;
            }
            else if (host.Cvars.Find(cmd) is { } cvar)
            {
                var outcome = RunCvar(cvar, args, host.Cvars);
                output.Add(outcome.Lines, outcome.IsError);
                anyError |= outcome.IsError;
            }
            else if (entry is not null)
            {
                if (entry.Batch is not null)
                {
                    anyError |= entry.Batch(args, host, depth, output);
                }
                else
                {
                    var outcome = entry.Simple!(args, host);
                    if (outcome.Clear)
                    {
                        clearLog = true;
                        output.Clear();
                    }
                    output.Add(outcome.Lines, outcome.IsError);
                    anyError |= outcome.IsError;
                }
            }
            else
            {
                output.Add($"Unknown command '{cmd}'. Type 'help' for a list of commands.", true);
                anyError = true;
            }

            if (cheatsBefore && !host.Cvars.CheatsEnabled) output.Add(UndoCheats(host), false);
        }
        return (anyError, clearLog);
    }

    /// <summary>With sv_cheats back at 0, noclip and god mode end too; cheat settings were already reset by the store.</summary>
    static IEnumerable<string> UndoCheats(IDebugConsoleHost host)
    {
        if (host.Noclip)
        {
            host.Noclip = false;
            yield return "Cheats off: noclip ended.";
        }
        if (host.Suit is { GodMode: true } suit)
        {
            suit.GodMode = false;
            yield return "Cheats off: god mode ended.";
        }
    }

    /// <summary>Steps backward through command history (Up arrow).</summary>
    public string HistoryUp(string currentInput)
    {
        if (_history.Count == 0) return currentInput;
        if (_historyIndex < 0)
        {
            _savedDraft = currentInput;
            _historyIndex = _history.Count - 1;
        }
        else if (_historyIndex > 0)
        {
            _historyIndex--;
        }
        return _history[_historyIndex];
    }

    /// <summary>Steps forward through command history (Down arrow).</summary>
    public string HistoryDown(string currentInput)
    {
        if (_historyIndex < 0) return currentInput;
        if (_historyIndex < _history.Count - 1)
        {
            _historyIndex++;
            return _history[_historyIndex];
        }
        _historyIndex = -1;
        return _savedDraft;
    }

    /// <summary>
    /// Completes a partial command or setting name (Tab key). With several matches it completes as far as they agree
    /// (so "sv_ship_" stays open for the player to choose), and a full name gets a trailing space.
    /// </summary>
    public string Autocomplete(string input, CvarStore? cvars = null)
    {
        if (string.IsNullOrWhiteSpace(input)) return "help ";
        var trimmed = input.TrimStart();
        if (trimmed.Contains(' ')) return input;

        var matches = Catalog
            .SelectMany(c => new[] { c.Name }.Concat(c.Aliases))
            .Where(name => !name.StartsWith('<'))
            .Concat(cvars?.All.Select(c => c.Name) ?? [])
            .Where(name => name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name.Length)
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (matches.Count == 0) return input;
        // A command name that is itself complete wins (as before), unless only settings match.
        var prefix = matches.Aggregate((a, b) => CommonPrefix(a, b));
        if (matches.Count == 1 || prefix.Length <= trimmed.Length)
            return matches[0] + " ";
        return prefix;
    }

    static string CommonPrefix(string a, string b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && char.ToLowerInvariant(a[n]) == char.ToLowerInvariant(b[n])) n++;
        return a[..n];
    }
}
