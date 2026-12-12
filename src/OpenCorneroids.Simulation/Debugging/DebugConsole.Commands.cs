using System.Globalization;
using System.Numerics;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Debugging;

public sealed partial class DebugConsole
{
    static CommandOutcome RunClear(List<string> _, IDebugConsoleHost __) => new([], Clear: true);

    static CommandOutcome RunCreative(List<string> _, IDebugConsoleHost host) => SetMode(host, true);

    static CommandOutcome RunSurvival(List<string> _, IDebugConsoleHost host) => SetMode(host, false);

    static CommandOutcome RunMode(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
        {
            string current = host.Creative ? "creative" : "survival";
            return Ok($"Current mode: {current}. Usage: mode <creative|survival|toggle>");
        }

        var arg = args[0].ToLowerInvariant();
        return arg switch
        {
            "creative" or "c" or "1" => SetMode(host, true),
            "survival" or "s" or "0" => SetMode(host, false),
            "toggle" or "t" => SetMode(host, !host.Creative),
            _ => Error($"Unknown mode '{args[0]}'. Expected: creative, survival, or toggle.")
        };
    }

    static CommandOutcome SetMode(IDebugConsoleHost host, bool creative)
    {
        host.SetCreative(creative);
        return Ok($"Player mode set to {(creative ? "Creative" : "Survival")}.");
    }

    static string SpeedText(CvarStore cvars)
    {
        float scale = cvars.Float(Cvars.PlayerSpeedScale);
        return FormattableString.Invariant(
            $"{scale:0.##}x (cruise {cvars.Float(Cvars.PlayerSpeed) * scale:0.#} m/s, boost {cvars.Float(Cvars.PlayerBoostSpeed) * scale:0.#} m/s)");
    }

    static CommandOutcome RunSpeed(List<string> args, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        var setting = Cvars.PlayerSpeedScale;
        if (args.Count == 0)
            return Ok($"Speed multiplier: {SpeedText(cvars)}");

        if (args[0].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            if (!cvars.TryReset(setting, out var resetError))
                return Error(resetError!);
            return Ok($"Speed multiplier reset to {SpeedText(cvars)}.");
        }

        if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float mult) || !float.IsFinite(mult))
            return Error($"Invalid speed '{args[0]}'. Usage: speed <0.1..50|reset>");

        // The command clamps for convenience; the setting itself refuses out-of-range values.
        double clamped = Math.Clamp(mult, setting.Min, setting.Max);
        if (!cvars.TrySet(setting, clamped, out var error))
            return Error(error!);
        return Ok($"Speed multiplier set to {SpeedText(cvars)}.");
    }

    static CommandOutcome RunTeleport(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: tp <x> <y> <z> | tp spawn | tp center | tp ship [name|#]");

        var first = args[0].ToLowerInvariant();
        if (first == "spawn")
        {
            var sp = host.SpawnPosition;
            host.Teleport(sp);
            return Ok(FormattableString.Invariant($"Teleported to spawn ({sp.X:0.#}, {sp.Y:0.#}, {sp.Z:0.#})."));
        }
        if (first is "center" or "asteroid")
        {
            var center = new Vector3(64f, 74f, 110f);
            host.Teleport(center);
            return Ok(FormattableString.Invariant($"Teleported near world center ({center.X:0.#}, {center.Y:0.#}, {center.Z:0.#})."));
        }
        if (first == "aim")
        {
            float back = 4;
            if (args.Count > 1 && (!float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out back) || !float.IsFinite(back) || back < 0))
                return Error("Usage: tp aim [metres short, default 4]");
            bool ok = host.TeleportToAim(back, out var msg);
            return new([msg], IsError: !ok);
        }
        if (first == "ship")
        {
            string? selector = args.Count > 1 ? string.Join(' ', args.Skip(1)) : null;
            bool ok = host.TryTeleportToShip(selector, out var msg);
            return new([msg], IsError: !ok);
        }

        if (args.Count < 3)
            return Error("Usage: tp <x> <y> <z> (use ~ for relative coordinates, e.g. tp ~ ~10 ~-5)");

        var cur = host.Position;
        if (!TryParseCoord(args[0], cur.X, out float x) ||
            !TryParseCoord(args[1], cur.Y, out float y) ||
            !TryParseCoord(args[2], cur.Z, out float z))
        {
            return Error($"Invalid coordinates '{args[0]} {args[1]} {args[2]}'. Expected numbers or ~offsets.");
        }

        var target = new Vector3(x, y, z);
        host.Teleport(target);
        return Ok(FormattableString.Invariant($"Teleported to ({target.X:0.##}, {target.Y:0.##}, {target.Z:0.##})."));
    }

    static CommandOutcome RunPos(List<string> _, IDebugConsoleHost host)
    {
        var p = host.Position;
        var v = host.Velocity;
        var mode = host.Creative ? "Creative" : "Survival";
        var noclip = host.Noclip ? "ON" : "OFF";
        var assist = host.Cvars.Bool(Cvars.FlightAssist) ? "ON" : "OFF";
        return Ok([
            FormattableString.Invariant($"Position: ({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})  Speed: {v.Length():0.##} m/s ({host.Cvars.Float(Cvars.PlayerSpeedScale):0.##}x)"),
            FormattableString.Invariant($"Mode: {mode}  Noclip: {noclip}  FlightAssist: {assist}  Ships: {host.Ships.Count}")
        ]);
    }

    static CommandOutcome RunStatus(List<string> args, IDebugConsoleHost host)
    {
        var baseOutcome = RunPos(args, host);
        var netStatus = host.NetworkStatus();
        if (string.IsNullOrWhiteSpace(netStatus))
            return baseOutcome;

        var lines = new List<string>(baseOutcome.Lines);
        foreach (var raw in netStatus.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0) lines.Add(line);
        }
        return Ok(lines);
    }

    static CommandOutcome RunNoclip(List<string> args, IDebugConsoleHost host) =>
        RunToggle("Noclip", args, () => host.Noclip, v => host.Noclip = v);

    static CommandOutcome RunAssist(List<string> args, IDebugConsoleHost host) =>
        RunToggle("Flight Assistant", args, () => host.Cvars.Bool(Cvars.FlightAssist), v => host.Cvars.Set(Cvars.FlightAssist, v));

    static CommandOutcome RunFixedCam(List<string> args, IDebugConsoleHost host) =>
        RunToggle("Fixed camera when aboard", args, () => host.Cvars.Bool(Cvars.FixedCamera), v => host.Cvars.Set(Cvars.FixedCamera, v));

    static CommandOutcome RunToggle(string label, List<string> args, Func<bool> get, Action<bool> set)
    {
        bool next;
        if (args.Count == 0 || args[0].Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            next = !get();
        }
        else if (TryParseBool(args[0], out bool parsed))
        {
            next = parsed;
        }
        else
        {
            return Error($"Usage: {label.ToLowerInvariant()} [on|off]");
        }

        set(next);
        return Ok($"{label}: {(next ? "ON" : "OFF")}.");
    }

    static CommandOutcome RunGod(List<string> args, IDebugConsoleHost host)
    {
        if (host.Suit is not { } suit)
            return Error("God mode applies to Survival mode (switch with 'mode survival' first).");

        bool next;
        if (args.Count == 0 || args[0].Equals("toggle", StringComparison.OrdinalIgnoreCase))
            next = !suit.GodMode;
        else if (TryParseBool(args[0], out bool parsed))
            next = parsed;
        else
            return Error("Usage: god [on|off]");

        suit.GodMode = next;
        if (next) suit.RestoreFull();
        return Ok($"God mode (unlimited health & suit power): {(next ? "ON" : "OFF")}.");
    }

    static CommandOutcome RunGive(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: give <itemId|name> [count] (e.g. give 51 1, give minigun, give 10:64)");

        int count = 1;
        string itemQuery = args[0];

        if (args.Count == 1 && itemQuery.Contains(':'))
        {
            var parts = itemQuery.Split(':', 2);
            itemQuery = parts[0];
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0)
                return Error($"Invalid count '{parts[1]}'. Expected a positive integer.");
        }
        else if (args.Count >= 2)
        {
            if (int.TryParse(args[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedCount) && parsedCount > 0)
            {
                count = parsedCount;
                itemQuery = string.Join(' ', args.Take(args.Count - 1));
            }
            else
            {
                itemQuery = string.Join(' ', args);
            }
        }

        var item = FindItem(host.Itemset, itemQuery);
        if (item is null)
            return Error($"Item '{itemQuery}' not found. Use 'items <text>' to search item IDs and names.");

        int leftOver = host.Inventory.Add(item.ItemId, count);
        int added = count - leftOver;
        if (added <= 0)
            return Error($"Inventory is full; could not add {item.Name}.");

        string suffix = host.Creative ? " (switch to 'mode survival' to use inventory)" : "";
        return leftOver > 0
            ? Ok($"Added {added}x {item.Name} (#{item.ItemId}); {leftOver} did not fit.{suffix}")
            : Ok($"Added {added}x {item.Name} (#{item.ItemId}).{suffix}");
    }

    static ItemDef? FindItem(ItemsetDef itemset, string query)
    {
        if (int.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
            itemset.ItemsById.TryGetValue(id, out var byId))
            return byId;

        var normalized = query.Replace('_', ' ').Trim();
        return itemset.Items.FirstOrDefault(i => i.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            ?? itemset.Items.FirstOrDefault(i => i.Name.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            ?? itemset.Items.FirstOrDefault(i => i.Name.Contains(normalized, StringComparison.OrdinalIgnoreCase));
    }

    static CommandOutcome RunItems(List<string> args, IDebugConsoleHost host)
    {
        string filter = args.Count > 0 ? string.Join(' ', args).Replace('_', ' ').Trim() : "";
        var matches = host.Itemset.Items
            .Where(i => string.IsNullOrEmpty(filter) ||
                        i.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        i.ItemId.ToString(CultureInfo.InvariantCulture) == filter)
            .OrderBy(i => i.ItemId)
            .ToList();

        if (matches.Count == 0)
            return Ok($"No items matching '{filter}'.");

        const int maxLines = 25;
        var lines = new List<string> { $"Items matching '{(string.IsNullOrEmpty(filter) ? "*" : filter)}' ({matches.Count} total):" };
        foreach (var item in matches.Take(maxLines))
            lines.Add($"  #{item.ItemId,-4} {item.Name}");
        if (matches.Count > maxLines)
            lines.Add($"  ... and {matches.Count - maxLines} more (narrow with 'items <name>').");
        return Ok(lines);
    }

    static CommandOutcome RunKit(List<string> _, IDebugConsoleHost host)
    {
        int leftOver = StartingKit.Give(host.Inventory, host.Itemset, Crafting.MainInventory);
        return leftOver == 0
            ? Ok("Starting kit added to inventory.")
            : Ok($"Starting kit added ({leftOver} item(s) did not fit).");
    }

    static CommandOutcome RunClearInventory(List<string> _, IDebugConsoleHost host)
    {
        for (int i = 0; i < host.Inventory.Slots.Count; i++)
            host.Inventory.SetSlot(i, null);
        return Ok("Inventory cleared.");
    }

    static CommandOutcome RunHeal(List<string> _, IDebugConsoleHost host)
    {
        if (host.Suit is not { } suit)
            return Error("Suit health/power only exist in Survival mode (switch with 'mode survival').");
        if (suit.IsDead) return Error("Dead: use the Respawn button first.");
        suit.RestoreFull();
        return Ok($"Restored Health ({suit.MaxHealth}/{suit.MaxHealth}) and Power ({suit.MaxPower}/{suit.MaxPower}).");
    }

    static CommandOutcome RunKill(List<string> _, IDebugConsoleHost host)
    {
        if (host.Suit is not { } victim)
            return Error("Only a survival player can die (switch with 'mode survival').");
        if (victim.IsDead) return Ok("Already dead.");
        victim.Die();
        return Ok("You died.");
    }

    static CommandOutcome RunRespawn(List<string> _, IDebugConsoleHost host) =>
        host.Respawn() ? Ok("Respawned.") : Error("You are not dead.");

    static CommandOutcome RunCreatures(List<string> args, IDebugConsoleHost host) =>
        args.Count > 0 && args[0].Equals("clear", StringComparison.OrdinalIgnoreCase)
            ? Ok($"Removed {host.ClearCreatures()} creature(s).")
            : Ok($"{host.CreatureCount} creature(s) in the world.");

    static CommandOutcome RunSpawn(List<string> args, IDebugConsoleHost host)
    {
        Creatures.CreatureKind? kind = args.Count == 0 ? null : StressTest.CreatureNamed(args[0]);
        return kind is { } k
            ? Ok(host.SpawnCreature(k))
            : Error("Usage: spawn <parasite|egg|needle|scavenger>");
    }

    static CommandOutcome RunHealth(List<string> args, IDebugConsoleHost host) =>
        RunSetSuitStat("Health", args, host, (suit, val) => suit.SetHealth(val), suit => (suit.Health, suit.MaxHealth));

    static CommandOutcome RunPower(List<string> args, IDebugConsoleHost host) =>
        RunSetSuitStat("Power", args, host, (suit, val) => suit.SetPowerLevel(val), suit => (suit.Power, suit.MaxPower));

    static CommandOutcome RunSetSuitStat(
        string name,
        List<string> args,
        IDebugConsoleHost host,
        Action<Suit, double> setter,
        Func<Suit, (double Current, int Max)> getter)
    {
        if (host.Suit is not { } suit)
            return Error($"{name} only exists in Survival mode (switch with 'mode survival').");

        if (args.Count == 0)
        {
            var (cur, max) = getter(suit);
            return Ok(FormattableString.Invariant($"{name}: {cur:0.#} / {max}"));
        }

        if (!double.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double val) || !double.IsFinite(val))
            return Error($"Invalid value '{args[0]}'. Usage: {name.ToLowerInvariant()} <amount>");

        setter(suit, val);
        var (updated, updatedMax) = getter(suit);
        return Ok(FormattableString.Invariant($"{name} set to {updated:0.#} / {updatedMax}."));
    }

    static CommandOutcome RunFov(List<string> args, IDebugConsoleHost host)
    {
        var setting = Cvars.Fov;
        if (args.Count == 0)
            return Ok(FormattableString.Invariant($"Camera FOV: {host.Cvars.Get(setting):0.#}° (default {setting.Default:0}°)"));

        if (args[0].Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            host.Cvars.Reset(setting);
            return Ok(FormattableString.Invariant($"Camera FOV reset to {setting.Default:0}°."));
        }

        if (!float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float fov) || !float.IsFinite(fov))
            return Error($"Invalid FOV '{args[0]}'. Usage: fov <45..135|reset>");

        double clamped = Math.Clamp(fov, setting.Min, setting.Max);
        host.Cvars.Set(setting, clamped);
        return Ok(FormattableString.Invariant($"Camera FOV set to {clamped:0.#}°."));
    }

    static CommandOutcome RunShips(List<string> _, IDebugConsoleHost host)
    {
        var ships = host.Ships;
        if (ships.Count == 0)
            return Ok("No active ships in the world. Use 'spawnship' to build and launch one.");

        var lines = new List<string>(ships.Count + 1) { $"Active ships ({ships.Count}):" };
        for (int i = 0; i < ships.Count; i++)
        {
            var s = ships[i];
            lines.Add(FormattableString.Invariant(
                $"  #{i + 1} {s.Name}: {s.BlockCount} blocks, mass {s.Mass:0.#}, pos ({s.Position.X:0.#}, {s.Position.Y:0.#}, {s.Position.Z:0.#}), speed {s.Speed:0.##} m/s"));
        }
        return Ok(lines);
    }

    static CommandOutcome RunStress(List<string> args, IDebugConsoleHost host) =>
        StressTest.Parse(args, out var stressError) is { } stress
            ? Ok(host.Stress(stress))
            : Error(stressError!);

    static CommandOutcome RunSpawnShip(List<string> _, IDebugConsoleHost host) => Ok(host.SpawnDemoShip());

    static CommandOutcome RunImportShip(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: importship <path.sbs>");

        string path = string.Join(' ', args);
        var message = host.ImportShip(path);
        bool isError = message.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("File not found", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);
        return new([message], IsError: isError);
    }

    static CommandOutcome RunExportShip(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: exportship [ship#|name] <path.sbs>");

        string? selector = args.Count > 1 ? args[0] : null;
        string path = args.Count > 1 ? string.Join(' ', args.Skip(1)) : args[0];

        var message = host.ExportShip(selector, path);
        bool isError = message.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("No ship", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) ||
                       message.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);
        return new([message], IsError: isError);
    }

    static CommandOutcome RunLaunch(List<string> _, IDebugConsoleHost host) => Ok(host.LaunchTargetedOrNearestShip());

    static CommandOutcome RunClearShips(List<string> _, IDebugConsoleHost host)
    {
        int removed = host.ClearShips();
        return Ok(removed == 0 ? "No ships in the world." : $"Removed {removed} ship(s).");
    }

    static CommandOutcome RunConnect(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: connect <addr[:port]>");

        int defaultPort = host.Cvars.Find(Cvars.Port.Name) is not null
            ? host.Cvars.Int(Cvars.Port)
            : NetEndpointParser.DefaultPort;
        if (!NetEndpointParser.TryParse(string.Join(' ', args), defaultPort, out var addr, out var port, out var parseError))
            return Error($"connect: {parseError}");

        var message = host.Connect(NetEndpointParser.Format(addr, port));
        return new([message], IsError: IsHostError(message));
    }

    static CommandOutcome RunDisconnect(List<string> _, IDebugConsoleHost host)
    {
        var message = host.Disconnect();
        return new([message], IsError: IsHostError(message));
    }

    static CommandOutcome RunKick(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: kick <name> [reason]");

        string target = args[0];
        string? reason = args.Count > 1 ? string.Join(' ', args.Skip(1)) : null;
        var message = host.Kick(target, reason);
        return new([message], IsError: IsHostError(message));
    }

    static CommandOutcome RunSay(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Error("Usage: say <message>");

        string text = string.Join(' ', args);
        if (string.IsNullOrWhiteSpace(text))
            return Error("Usage: say <message>");

        var message = host.Say(text);
        return new([message], IsError: IsHostError(message));
    }

    static bool IsHostError(string message) =>
        message.StartsWith("Error", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("Could not", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);

    static CommandOutcome RunSave(List<string> _, IDebugConsoleHost host)
    {
        var error = host.SaveWorld();
        return error is null
            ? Ok("World saved.")
            : Error($"Save failed: {error}");
    }
}
