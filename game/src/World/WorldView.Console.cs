using Godot;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Simulation.Debugging;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Persistence;
using OpenCorneroids.Simulation.Settings;
using Num = System.Numerics;

namespace OpenCorneroids.Game.World;

public partial class WorldView
{
    // ---- IDebugConsoleHost ----

    Num.Vector3 IDebugConsoleHost.Position => Player.GlobalPosition.ToNumerics();
    Num.Vector3 IDebugConsoleHost.Velocity => Player.WorldVelocity.ToNumerics();
    Num.Vector3 IDebugConsoleHost.SpawnPosition => _eye.ToNumerics();

    void IDebugConsoleHost.Teleport(Num.Vector3 position) => Player.TeleportTo(position.ToGodot());

    bool IDebugConsoleHost.Noclip
    {
        get => Player.Motor.Noclip;
        set => Player.Motor.Noclip = value;
    }

    CvarStore IDebugConsoleHost.Cvars => Cvars;

    bool IDebugConsoleHost.TeleportToAim(float stopShort, out string message)
    {
        var eye = Player.GlobalPosition;
        var forward = -Player.GlobalTransform.Basis.Z;
        if (!Grids.Raycast(eye, forward, 256, out _, out var distance))
        {
            message = "Nothing aimed at within 256 m.";
            return false;
        }
        var spot = eye + forward * Math.Max(0, distance - stopShort);
        Player.TeleportTo(spot);
        message = FormattableString.Invariant($"Teleported {distance - stopShort:0.#} m along the aim, {stopShort:0.#} m short of the block.");
        return true;
    }

    string? IDebugConsoleHost.Bind(string arguments) => GameSettings.Bind(arguments);

    IReadOnlyList<string> IDebugConsoleHost.Bindings =>
        [.. GameInput.Bindings.Select(b => $"{b.Name,-22} {GameInput.KeyName(GameInput.KeyOf(b))}   ({b.Label})")];

    int IDebugConsoleHost.CreatureCount => Creatures.Count;

    int IDebugConsoleHost.ClearCreatures() => Creatures.Clear();

    string IDebugConsoleHost.SpawnCreature(Simulation.Creatures.CreatureKind kind) =>
        Creatures.SpawnNear(kind, Player.GlobalPosition, -Player.GlobalTransform.Basis.Z);

    bool IDebugConsoleHost.Respawn()
    {
        // The kill may have happened this very frame: let the camera notice it first.
        if (Suit is not { IsDead: true }) return false;
        Player.NoticeDeath();
        Player.Respawn();
        return true;
    }

    bool IDebugConsoleHost.TryReadConfig(string name, out string text, out string error) =>
        GameSettings.TryReadConfig(name, out text, out error);

    string? IDebugConsoleHost.WriteUserConfig() => GameSettings.WriteUserConfig();

    IReadOnlyList<DebugShipSummary> IDebugConsoleHost.Ships =>
        Grids.Ships
            .Select(s =>
            {
                var com = s.ToGlobal(s.Mass.CenterOfMass.ToGodot());
                return new DebugShipSummary(s.Name.ToString(), s.BlockCount, s.Mass.Mass, com.ToNumerics(), s.LinearVelocity.Length());
            })
            .ToList();

    bool IDebugConsoleHost.TryTeleportToShip(string? selector, out string message)
    {
        if (Grids.Ships.Count == 0)
        {
            message = "No ships in the world. Use 'spawnship' to build and launch one.";
            return false;
        }

        var chosen = string.IsNullOrWhiteSpace(selector)
            ? Grids.Ships
                .OrderBy(s => s.ToGlobal(s.Mass.CenterOfMass.ToGodot()).DistanceSquaredTo(Player.GlobalPosition))
                .First()
            : FindShipBySelector(selector);

        if (chosen is null)
        {
            message = $"Ship '{selector}' not found (use 'ships' to list active ships).";
            return false;
        }

        var com = chosen.ToGlobal(chosen.Mass.CenterOfMass.ToGodot());
        float offset = Math.Max(4f, chosen.LocalExtent.Radius + 3f);
        var spot = com + new Vector3(0f, 2f, offset);
        Player.TeleportTo(spot);
        Player.LookAt(com, Vector3.Up);
        message = FormattableString.Invariant($"Teleported beside {chosen.Name} ({spot.X:0.#}, {spot.Y:0.#}, {spot.Z:0.#}).");
        return true;
    }

    string IDebugConsoleHost.SpawnDemoShip()
    {
        int before = Grids.Ships.Count;
        if (!DemoShip())
            return "Could not build demo ship (no free space or missing hull/thruster blocks in itemset).";
        LaunchConsole();
        return Grids.Ships.Count > before
            ? FormattableString.Invariant($"Built and launched {Grids.Ships[^1].Name} ({Grids.Ships[^1].BlockCount} blocks, mass {Grids.Ships[^1].Mass.Mass:0.#}).")
            : "Built demo ship structure on the static grid.";
    }

    string IDebugConsoleHost.LaunchTargetedOrNearestShip()
    {
        int before = Grids.Ships.Count;
        LaunchConsole();
        return Grids.Ships.Count > before
            ? FormattableString.Invariant($"Launched {Grids.Ships[^1].Name} ({Grids.Ships[^1].BlockCount} blocks).")
            : "No unlaunched console found in the static world.";
    }

    int IDebugConsoleHost.ClearShips()
    {
        if (Player.PilotShip is not null)
            Player.TeleportTo(Player.GlobalPosition);
        var all = Grids.Ships.ToList();
        foreach (var ship in all)
            Grids.RemoveShip(ship);
        return all.Count;
    }

    string IDebugConsoleHost.ImportShip(string path)
    {
        try
        {
            var resolved = Path.GetFullPath(path);
            if (!File.Exists(resolved))
                return $"File not found: {path}";

            using var stream = File.OpenRead(resolved);
            var snapshot = SpaceboxStructureBridge.Import(stream, Path.GetFileNameWithoutExtension(resolved));

            var forward = -Player.GlobalTransform.Basis.Z;
            float distance = Math.Max(12f, snapshot.Size + 6f);
            var spawnPos = Player.GlobalPosition + forward * distance;

            var ship = Grids.AddShip(ShipGrid.SizeFor(snapshot.Size));
            ship.GlobalPosition = spawnPos;
            ship.RestoreMotion(snapshot with { Position = spawnPos.ToNumerics() });
            ship.Import(snapshot.Palette, snapshot.Cells, snapshot.Size);
            ship.ImportObjects(snapshot.Objects);
            ship.ImportTurned(snapshot.Turned);
            ship.ImportConsoles(snapshot.Consoles);
            ship.ImportContainers(snapshot.Containers);
            ship.FlushMeshes();

            if (ship.IsEmpty)
            {
                Grids.RemoveShip(ship);
                return "Imported structure was empty (no blocks loaded).";
            }

            return FormattableString.Invariant($"Imported {ship.Name} ({ship.BlockCount} blocks) from {Path.GetFileName(resolved)}.");
        }
        catch (Exception ex)
        {
            return $"Failed to import ship: {ex.Message}";
        }
    }

    string IDebugConsoleHost.ExportShip(string? selector, string path)
    {
        try
        {
            var chosen = string.IsNullOrWhiteSpace(selector)
                ? Player.PilotShip ?? (Grids.Ships.Count > 0 ? Grids.Ships[0] : null)
                : FindShipBySelector(selector);

            if (chosen is null)
                return string.IsNullOrWhiteSpace(selector)
                    ? "No ship to export (pilot a ship or specify ship name / #index)."
                    : $"Ship '{selector}' not found. Use 'ships' to see active ships.";

            var resolved = Path.GetFullPath(path);
            if (!resolved.EndsWith(".sbs", StringComparison.OrdinalIgnoreCase))
                resolved += ".sbs";

            var dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var snapshot = chosen.ToSnapshot();
            using var stream = File.Create(resolved);
            SpaceboxStructureBridge.Export(snapshot, stream, "OpenCorneroids");

            return FormattableString.Invariant($"Exported {chosen.Name} ({chosen.BlockCount} blocks) to {Path.GetFileName(resolved)}.");
        }
        catch (Exception ex)
        {
            return $"Failed to export ship: {ex.Message}";
        }
    }

    string? IDebugConsoleHost.SaveWorld() => Save();

    string IDebugConsoleHost.Stress(StressRequest request) =>
        new StressBuilder(Grids, Player, Creatures).Build(request);

    string IDebugConsoleHost.Connect(string endpoint)
    {
        if (!NetEndpointParser.TryParse(endpoint, Cvars.Int(Simulation.Settings.Cvars.Port), out var host, out var port, out var error))
            return error ?? "Invalid endpoint.";

        ConnectRequested?.Invoke(host, port);
        return $"Connecting to {NetEndpointParser.Format(host, port)}...";
    }

    string IDebugConsoleHost.Disconnect() =>
        Network is { IsActive: true } mp
            ? mp.Disconnect("Disconnected by console command")
            : "Not connected to a multiplayer session.";

    string? IDebugConsoleHost.NetworkStatus() => Network?.NetworkStatus();

    string IDebugConsoleHost.Kick(string target, string? reason) =>
        Network?.Kick(target, reason) ?? "Only the server host can kick players.";

    string IDebugConsoleHost.Say(string message) =>
        Network?.SendChat(message) ?? "Chat is only available in multiplayer.";

    ShipGrid? FindShipBySelector(string selector)
    {
        if (InvariantParsing.TryParseInt(selector.TrimStart('#'), out int index) && index >= 1 && index <= Grids.Ships.Count)
            return Grids.Ships[index - 1];
        return Grids.Ships.FirstOrDefault(s => s.Name.ToString().Equals(selector, StringComparison.OrdinalIgnoreCase))
            ?? Grids.Ships.FirstOrDefault(s => s.Name.ToString().Contains(selector, StringComparison.OrdinalIgnoreCase));
    }
}
