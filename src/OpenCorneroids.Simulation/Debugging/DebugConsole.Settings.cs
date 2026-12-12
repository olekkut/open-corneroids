using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Debugging;

public sealed partial class DebugConsole
{
    static CommandOutcome RunHelp(List<string> args, IDebugConsoleHost host) => RunHelp(args, host.Cvars);

    static CommandOutcome RunHelp(List<string> args, CvarStore cvars)
    {
        if (args.Count > 0 && cvars.Find(args[0]) is { } setting)
            return RunCvar(setting, [], cvars);
        if (args.Count > 0)
        {
            var query = args[0].ToLowerInvariant();
            var match = Catalog.FirstOrDefault(c =>
                c.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                c.Aliases.Any(a => a.Equals(query, StringComparison.OrdinalIgnoreCase)));
            if (match is null)
                return Error($"Unknown command '{args[0]}'. Type 'help' for all commands.");
            var aliases = match.Aliases.Length > 0 ? $" (aliases: {string.Join(", ", match.Aliases)})" : "";
            return Ok([$"{match.Usage}{aliases}", $"  {match.Summary}"]);
        }

        var output = new List<string>(Catalog.Count + 2)
        {
            "Available commands (type 'help <command>' for details):"
        };
        foreach (var entry in Catalog)
            output.Add($"  {entry.Usage,-46} - {entry.Summary}");
        output.Add($"Settings: {cvars.All.Count} (type 'cvarlist' or 'find <text>'; Tab completes names).");
        return Ok(output);
    }

    static string DisplayValue(Cvar cvar, CvarStore cvars) =>
        cvar.Kind == CvarKind.String ? $"\"{cvars.GetString(cvar)}\"" : cvar.Format(cvars.Get(cvar));

    static string DisplayDefault(Cvar cvar) =>
        cvar.Kind == CvarKind.String ? $"\"{cvar.DefaultText}\"" : cvar.Format(cvar.Default);

    static string Describe(Cvar cvar, CvarStore cvars)
    {
        var tags = new List<string> { $"default {DisplayDefault(cvar)}", cvar.RangeText };
        if (cvar.Flags.HasFlag(CvarFlags.World)) tags.Add("world rule");
        if (cvar.Flags.HasFlag(CvarFlags.User)) tags.Add("preference");
        if (cvar.IsCheat) tags.Add("cheat");
        if (cvar.AppliesOnLoad) tags.Add("on load");
        return $"{cvar.Name} = {DisplayValue(cvar, cvars)}  ({string.Join(", ", tags)})";
    }

    static string OnLoadNote(Cvar cvar) => cvar.AppliesOnLoad ? " (takes effect when the world is loaded again)" : "";

    /// <summary>
    /// Resets a whole scope, then names each setting read only when the world loads that this changed, with the same
    /// note a single change gets, so a reset (or a preset that runs one) never changes such a setting silently.
    /// </summary>
    static List<string> ResetScope(CvarStore cvars, CvarFlags scope, string done)
    {
        var onLoad = cvars.Differences(scope).Where(c => c.AppliesOnLoad).ToList();
        cvars.ResetAll(scope);
        var lines = new List<string> { done };
        foreach (var cvar in onLoad)
            lines.Add($"{cvar.Name} = {DisplayValue(cvar, cvars)} (default){OnLoadNote(cvar)}");
        return lines;
    }

    static CommandOutcome RunCvar(Cvar cvar, List<string> args, CvarStore cvars)
    {
        if (args.Count == 0)
            return Ok([Describe(cvar, cvars), $"  {cvar.Description}"]);
        if (args.Count == 1 && (args[0].Equals("default", StringComparison.OrdinalIgnoreCase) || args[0].Equals("reset", StringComparison.OrdinalIgnoreCase)))
        {
            if (!cvars.TryReset(cvar, out var resetError))
                return Error(resetError!);
            return Ok($"{cvar.Name} = {DisplayValue(cvar, cvars)} (default){OnLoadNote(cvar)}");
        }
        if (!cvars.TrySet(cvar, string.Join(' ', args), out var error))
            return Error(error!);
        return Ok($"{cvar.Name} = {DisplayValue(cvar, cvars)}{OnLoadNote(cvar)}");
    }

    static CommandOutcome RunFind(List<string> args, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        if (args.Count == 0) return Error("Usage: find <text>");
        var text = string.Join(' ', args);
        var matches = cvars.All.Where(c =>
            c.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            c.Description.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return Ok($"No settings matching '{text}'.");
        var lines = new List<string> { $"Settings matching '{text}' ({matches.Count}):" };
        foreach (var c in matches)
            lines.Add($"  {c.Name} = {DisplayValue(c, cvars)}  - {c.Description}");
        return Ok(lines);
    }

    static CommandOutcome RunCvarList(List<string> args, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        var prefix = args.Count > 0 ? args[0] : "";
        var list = cvars.All.Where(c => c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == 0) return Ok($"No settings start with '{prefix}'.");
        var lines = new List<string>(list.Count + 1) { $"{list.Count} settings{(prefix.Length > 0 ? $" starting with '{prefix}'" : "")}:" };
        foreach (var c in list)
            lines.Add($"  {c.Name,-32} {DisplayValue(c, cvars),-8}{(cvars.IsDefault(c) ? "" : $" (default {DisplayDefault(c)})")}");
        return Ok(lines);
    }

    static CommandOutcome RunDifferences(List<string> _, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        var changed = cvars.Differences();
        if (changed.Count == 0)
            return Ok(cvars.CheatsUsed ? "Every setting is at its default (cheats were used in this world)." : "Every setting is at its default: the original preset.");
        var lines = new List<string> { $"{changed.Count} setting(s) differ from the defaults:" };
        foreach (var c in changed)
            lines.Add($"  {c.Name} = {DisplayValue(c, cvars)}  (default {DisplayDefault(c)})");
        if (cvars.CheatsUsed) lines.Add("Cheats were used in this world.");
        return Ok(lines);
    }

    static CommandOutcome RunToggleCvar(List<string> args, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        if (args.Count == 0) return Error("Usage: toggle <setting>");
        if (cvars.Find(args[0]) is not { } cvar) return Error($"Unknown setting '{args[0]}'.");
        if (cvar.Kind != CvarKind.Bool) return Error($"{cvar.Name} is not an on/off setting; set it with '{cvar.Name} <value>'.");
        return RunCvar(cvar, [cvars.Bool(cvar) ? "0" : "1"], cvars);
    }

    static CommandOutcome RunReset(List<string> args, IDebugConsoleHost host)
    {
        var cvars = host.Cvars;
        if (args.Count == 0) return Error("Usage: reset <setting|rules|prefs|all>");
        switch (args[0].ToLowerInvariant())
        {
            case "rules":
                if (cvars.ServerRulesLocked) return Error(CvarStore.ServerRulesLockedError);
                return Ok(ResetScope(cvars, CvarFlags.World, "World rules (sv_) reset to the original game's."));
            case "prefs" or "preferences":
                return Ok(ResetScope(cvars, CvarFlags.User, "Preferences (cl_) reset to defaults."));
            case "all":
                if (cvars.ServerRulesLocked)
                {
                    var lines = ResetScope(cvars, CvarFlags.User, "Preferences (cl_) reset to defaults.");
                    lines.Add(CvarStore.ServerRulesLockedError);
                    return new(lines, IsError: true);
                }
                return Ok(ResetScope(cvars, CvarFlags.None, "Every setting reset to its default."));
        }
        if (cvars.Find(args[0]) is not { } cvar) return Error($"Unknown setting '{args[0]}'.");
        return RunCvar(cvar, ["default"], cvars);
    }

    static CommandOutcome RunBind(List<string> args, IDebugConsoleHost host)
    {
        if (args.Count == 0)
            return Ok(["Key bindings:", .. host.Bindings.Select(b => "  " + b)]);
        var error = host.Bind(string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
        return error is null
            ? Ok($"Bound {args[0]} to {string.Join(' ', args.Skip(1))}.")
            : Error($"bind: {error}");
    }

    static CommandOutcome RunWriteConfig(List<string> _, IDebugConsoleHost host)
    {
        var error = host.WriteUserConfig();
        return error is null
            ? Ok("Preferences saved to config.cfg.")
            : Error($"Could not save preferences: {error}");
    }

    /// <returns>Whether anything went wrong.</returns>
    static bool RunPreset(List<string> args, IDebugConsoleHost host, int depth, Output output)
    {
        if (args.Count == 0)
        {
            output.Add("Presets (preset <name>):");
            output.Add(Presets.Select(p => $"  {p.Name,-10} - {p.Summary}"), false);
            output.Add("Your own: put commands in a .cfg file in the config folder and 'exec' it.");
            return false;
        }
        var preset = Presets.FirstOrDefault(p => p.Name.Equals(args[0], StringComparison.OrdinalIgnoreCase));
        if (preset is null)
        {
            output.Add($"Unknown preset '{args[0]}'. Type 'preset' for the list.", true);
            return true;
        }
        var (error, _) = RunLine(preset.Commands, host, depth + 1, output);
        output.Add(error ? $"Preset '{preset.Name}' applied with errors." : $"Preset '{preset.Name}' applied.", error);
        return error;
    }

    /// <returns>Whether anything went wrong.</returns>
    static bool RunExec(List<string> args, IDebugConsoleHost host, int depth, Output output)
    {
        string? problem = null;
        string name = string.Join(' ', args), text = "";
        if (args.Count == 0) problem = "Usage: exec <file[.cfg]>";
        else if (depth >= MaxExecDepth) problem = $"exec: config files nest more than {MaxExecDepth} deep; stopped.";
        else if (!host.TryReadConfig(name, out text, out var readError)) problem = $"exec: {readError}";
        if (problem is not null)
        {
            output.Add(problem, true);
            return true;
        }

        bool anyError = false;
        int lineNumber = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNumber++;
            var line = StripComment(raw).Trim();
            if (line.Length == 0) continue;
            var (error, _) = RunLine(line, host, depth + 1, output);
            if (error) output.Add($"  (in {name}, line {lineNumber})", true);
            anyError |= error;
        }
        output.Add($"Executed {name}.");
        return anyError;
    }
}
