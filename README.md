<p align="center">
  <img src="docs/media/banner.webp" alt="Open Corneroids: a ship with its thrusters burning beside an asteroid" width="100%">
</p>

# Open Corneroids

[![CI](https://github.com/olekkut/open-corneroids/actions/workflows/ci.yml/badge.svg)](https://github.com/olekkut/open-corneroids/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/olekkut/open-corneroids?include_prereleases&label=release)](https://github.com/olekkut/open-corneroids/releases)
[![License: GPL v3](https://img.shields.io/badge/license-GPLv3-blue.svg)](LICENSE)
[![Godot](https://img.shields.io/badge/Godot-4.8%20.NET-478cbf.svg)](https://godotengine.org)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4.svg)](https://dotnet.microsoft.com)

A remake of **[Corneroids](http://www.corneroids.com/)**, Mikko Pulkki's 2012 voxel space sandbox, in **Godot 4** and
**C#**. Mine asteroids, craft parts, build a ship block by block, wire up its power and thrusters, and fly it through
the asteroid field.

It plays the original's own content: the vanilla 1.2.0 itemset and community mods like DarthNox's CADNR, with their
textures, are bundled, so the game runs straight out of the zip. Any other Corneroids itemset or texture pack can be
dropped in next to them.

<p align="center">
  <img src="docs/media/flight.webp" alt="A ship turning, boosting and rolling in the chase camera, thrusters firing" width="720">
  <br><sub><b>Flying a ship</b>: the flight assistant fires whichever thrusters can push the way you ask</sub>
</p>

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/media/field.webp" alt="An asteroid field with distance and mass markers" width="100%"><br><sub><b>The asteroid field</b>, every rock marked with its distance and mass</sub></td>
    <td width="50%"><img src="docs/media/mining.webp" alt="Mining rock with an iron drill" width="100%"><br><sub><b>Mining</b> with the iron drill; mined blocks float until you pick them up</sub></td>
  </tr>
  <tr>
    <td><img src="docs/media/placing.webp" alt="Placing a thruster, with 8-corner footprint brackets and a facing arrow" width="100%"><br><sub><b>Building</b>: a turned thruster's preview, footprint brackets and facing arrow</sub></td>
    <td><img src="docs/media/combat.webp" alt="Firing a minigun at an asteroid" width="100%"><br><sub><b>Weapons</b>: the Thulium Minigun shooting rock apart</sub></td>
  </tr>
  <tr>
    <td><img src="docs/media/crafting.webp" alt="The crafting table beside the inventory" width="100%"><br><sub><b>Crafting</b> from the itemset's own blueprints</sub></td>
    <td><img src="docs/media/inventory.webp" alt="The character window and inventory" width="100%"><br><sub><b>Inventory</b>, equipment, trash and the endless starting tools</sub></td>
  </tr>
  <tr>
    <td><img src="docs/media/binding.webp" alt="Console binding tool showing colour-coded 3D thruster footprint brackets" width="100%"><br><sub><b>Console binding</b>: colour-coded 8-corner brackets around bound thrusters and their exhaust space</sub></td>
    <td><img src="docs/media/control-block.webp" alt="The Control block window assigning keys to console colour groups" width="100%"><br><sub><b>Control block</b>: assigning keys and cameras to console colour groups</sub></td>
  </tr>
  <tr>
    <td><img src="docs/media/help.webp" alt="The F1 Help and Controls window" width="100%"><br><sub><b>Help &amp; Controls</b> (<code>F1</code>): quick in-game reference for movement, building and ships</sub></td>
    <td><img src="docs/media/debug-console.webp" alt="The in-game Debug Console opened with the backtick key" width="100%"><br><sub><b>Debug Console</b> (<code>`</code>): switch modes, change speed, teleport, spawn items and inspect ships</sub></td>
  </tr>
  <tr>
    <td><img src="docs/media/legacy-wrl-adjuster.webp" alt="Legacy .wrl map Adjuster loaded with custom ship and community itemset" width="100%"><br><sub><b>Legacy .wrl maps</b> (experimental): loading original 2012 Corneroids worlds (e.g. <code>Adjuster.wrl</code>) with community itemsets</sub></td>
    <td><img src="docs/media/spacebox-import.webp" alt="Spacebox structure imported into OpenCorneroids in front of player" width="100%"><br><sub><b>Spacebox structure bridge</b> (<code>importship</code> / <code>exportship</code>): importing native <code>.sbs</code> ships from <a href="https://pasterlak.itch.io/spacebox">Spacebox</a></sub></td>
  </tr>
</table>

## Features

- **The original's content.** Loads Corneroids itemset XML and texture atlases as they are: vanilla 1.2.0, DarthNox's
  CADNR v21, Nav's Random Stuff and Sord's textures come bundled, and other mods load the same way, each checked
  and fingerprinted so saves know which itemset they belong to.
- **Survival.** Drill blocks with a drill strong enough for them, pick up what floats free, smelt and craft at the
  crafting table, ore furnace and mineral extractor, and keep your suit's health and power up with armor, power
  sources and consumables. Shots and hard crashes hurt, armor softens them, and dying sends you back 64 to 95 m away
  with your inventory intact. The inventory, item clicks and tossing work as in the original, chests hold your
  things (and spill them when broken), thrown torches light the dark, and beacons (`B`) mark points in space.
- **Building.** Place single blocks and multi-block parts (thrusters, cannons, power blocks, doors) in any of 24
  orientations, with 8-corner footprint brackets, an outward facing/exhaust arrow, and empty-space placement that
  attaches to the nearest structure within 16 m (shown by a red attachment beam) or starts a new floating ship beyond it.
- **Ships.** Launch what you built or build straight in space, wire all-or-nothing power networks (`F` shows block count
  and power balance), and bind thrusters, cannons and cameras to colour-coded console groups (`F` on a console, then `F`
  again to assign keys). Fly with the original's console bindings by default, or press `H` for the optional automatic
  flight assistant; look out through a bound camera block and turn it with the mouse. Ships collide with rock and each
  other, and you ride along when you stand inside one.
- **Weapons.** Hand weapons and ship cannons fire the itemset's projectiles, which spend their damage on what they
  hit and fly on through what they break; gun consoles aim bound cannons where you look.
- **Creatures.** Mineral parasites eat the asteroids and charge you, swarm eggs hatch homing needles, and (if you turn
  them on) scavengers fly in shooting, all drawn with the original's models and textures.
- **Free flight.** Full six-degree movement in zero g: no fixed up, roll on Z and X, controls modelled on the
  original's.
- **Saves.** Worlds save their blocks, ships in flight, console bindings, your suit and inventory, and remember which
  itemset they need.
- **The original's menus.** The grey main menu over a flight through the stars, "Choose world", "Create new
  world", **Multiplayer**, and Options with Gameplay, Graphics, Controls (key rebinding included), **Network** and
  Sounds, all saved to `config.cfg`; in game, Esc opens the Game menu and F1 the welcome window.
- **Procedural sound.** The original 2012 game had no audio, so all sound effects are procedurally synthesised in code
  (weapons, ship cannons, impacts, drilling, building, crafting, pickups, thrusters, doors, creatures, damage,
  low-health heartbeat and UI clicks) with 3D positional playback. Sound is on by default at 80% volume and configurable
  in **Options → Sounds** or via `cl_sound` and `cl_volume*` console settings.
- **Multiplayer.** Server-authoritative multiplayer over UDP (ENet), supporting both listen servers (**Host & Play**)
  and headless dedicated servers (`--server`), joining by IP address or hostname, chunked world snapshots on join,
  live delta sync, `Enter` chat, `Tab` scoreboard, and **Options → Network**.
- **Yours to tune.** The original game's rules are the default, and the console changes almost any of them, the way
  Source engine games do: `sv_ricochet 1`, `sv_ship_max_speed 40`, `sv_mine_time_max 0.4`, `cl_fov 90`. World rules
  are saved with each world (and owned by the server in multiplayer), preferences in `config.cfg`; `preset original`
  puts everything back, `exec` runs your own `.cfg` presets, and cheats such as `noclip`, `god` and `give` need
  `sv_cheats 1`. See the [guide](docs/guide.md#settings-console-variables).
- **Tested.** The content loader and the game rules live in plain C# libraries with 2,300+ automated tests; Godot only
  draws and takes input.
- **Backward compatibility & modding.** Loads original 2012 Corneroids `.wrl` SQLite 3 maps seamlessly alongside native
  `.ocworld` saves, discovers and loads mod packages directly from `.zip` archives in BYOA folders without manual
  extraction, and provides in-game import and export for Spacebox structure files (`.sbs`).

## Download and play

Grab the latest build for your system from the [**Releases page**](https://github.com/olekkut/open-corneroids/releases/latest).
Each download is the game with its data included, so there is nothing to install.

- **Windows:** unzip and run `OpenCorneroids.exe`.
- **Linux:** extract and run `OpenCorneroids.x86_64`.
- **macOS:** unzip, then right-click `Open Corneroids.app` and choose **Open** (the build isn't signed).

### Controls

| | |
|---|---|
| Move | `W` `A` `S` `D`, `Space` up, `Ctrl` down, `Shift` boost |
| Look and roll | mouse, `Z` / `X` roll, `L` level the view |
| Use what you hold | left mouse button (drill, shoot, place, consume, throw a torch); right button empties your hand |
| Hotbar | `1`–`8` or the mouse wheel |
| Turn the block to place | `R` or the middle mouse button |
| Use a block / edit it | `E` (consoles, crafting stations, doors, chests) / `F` (console binding & key setup, power network info) |
| Inventory / beacon tool | `C` / `B` |
| Flashlight / fixed camera aboard | `T` / `K` |
| Console | `` ` `` (any setting by name, `find`, `differences`, `preset`, `exec`, `mode`, `kill`, `respawn`, `creatures`, `spawnship`, `importship`, `exportship`, `connect`, `disconnect`, `status`, `kick`, `say`, `help`; with `sv_cheats 1` also `speed`, `tp`, `give`, `noclip`, `god`, `heal`, `kit`, `health`, `power`, `spawn`, `stress`; `help` lists them all) |
| Multiplayer chat / scoreboard | `Enter` (open chat) / hold `Tab` (scoreboard) |
| Game menu (Options, Save and exit) | `Esc` |
| Welcome window / debug readout / hide HUD / save | `F1` / `F3` / `F6` / `F5` |

Flying a ship: by default, bound console group keys fire their thrusters and cannons while held (`V` seat/camera or
chase view, `E` to stand up, gun consoles aim bound cannons with the mouse, the mouse turns a bound camera). Press `H` to toggle the optional flight
assistant (`W` `S` forward/back, `A` `D` strafe, `Space` `Ctrl` up/down, mouse pitch/yaw, `Z` `X` roll, `G` dampeners,
left mouse button to fire all guns).

## Multiplayer

Open Corneroids supports server-authoritative multiplayer over UDP (ENet):

- **Host & Play (listen server):** open **Multiplayer** from the main menu to host a world while playing, or launch
  with `--host` (optionally `--host=<port>`).
- **Headless dedicated server:** run with `--headless --path game -- --server` (optionally `--server=<port>`,
  `--load=<world>` or `--itemset=auto`).
- **Join a server:** open **Multiplayer** from the main menu and enter an IP address or hostname, pass
  `--connect=<addr[:port]>` on the command line, or run `connect <addr[:port]>` in the console.
- **Ports to open / forward:** open **UDP `25712`** on the host's firewall/router (configurable with `sv_port`,
  range `1024`–`65535`). Clients must run the same itemset as the server (checked automatically via content fingerprint).
- **Authority & rules:** the server owns all `sv_` world rules (synced to clients on join and on live changes) and
  owns the world save; `cl_` preferences (`cl_name`, `cl_interp`, graphics, controls, sound) remain per client.
  Containers follow the original's rules (pushed on open and on every change, no locking, last write wins).
- **In-game & options:** press **`Enter`** to chat, hold **`Tab`** to view the scoreboard, and open
  **Options → Network** to set your player name, default port, max players and interpolation delay. See the
  [guide](docs/guide.md#multiplayer) for console commands, cvars and CLI hooks.

## Building from source

You need [Godot 4.8 .NET](https://godotengine.org/download) and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/olekkut/open-corneroids.git
cd open-corneroids
dotnet test OpenCorneroids.sln          # the loader and simulation tests
dotnet build game/OpenCorneroids.csproj # the game itself
```

Then open `game/project.godot` in Godot and press Play. On Windows, `Play.cmd` builds and starts the game in one
double-click once the Godot .NET folder sits in the repository. The [guide](docs/guide.md) covers every command-line
option, the worlds folder and the test hooks.

## How it's built

```mermaid
flowchart LR
    byoa["byoa/<br/>itemset XML, atlases"] --> content["OpenCorneroids.Content<br/>packs, itemsets, atlases"]
    content --> sim["OpenCorneroids.Simulation<br/>mining, crafting, suit, ships,<br/>weapons, saves, multiplayer"]
    content --> game["game/ (Godot 4)<br/>rendering, input, UI"]
    sim --> game
    tests["tests/<br/>2,300+ xUnit tests"] -.-> content
    tests -.-> sim
```

| Folder | What it holds |
|---|---|
| `src/OpenCorneroids.Content` | Finds packs, parses itemsets, resolves texture atlases, reads `.xnb` models and textures. No Godot. |
| `src/OpenCorneroids.Simulation` | Game rules: inventory, crafting, mining, suit, ship physics and power, weapons, procedural sound synthesis, multiplayer protocol and sync, settings, console, save format. No Godot. |
| `game/` | The Godot project: voxel meshing, the player, ships, HUD and windows. |
| `tests/` | Tests for both libraries, including checks against the bundled real data. |
| `tools/` | A command-line dump of what the loader finds. |
| `docs/` | The [guide](docs/guide.md) and design notes. |

## Roadmap

- [x] Loading the original itemsets, mods and texture packs (including direct `.zip` mod loading)
- [x] Backward compatibility: loading original Corneroids `.wrl` SQLite 3 maps
- [x] Spacebox structure import/export bridge (`.sbs` GZIP NBT)
- [x] Survival: mining, drops, crafting, inventory, suit, equipment
- [x] Building with orientations, multi-blocks and doors
- [x] Ships: launching, piloting, power, collisions, riding along
- [x] Weapons and ship cannons
- [x] Console button binding and placing blocks in empty space, as the original builds ships
- [x] Console settings: the original's rules by default, nearly every one tunable, saved per world
- [x] Damage to the player, armor, death and respawn
- [x] Creatures: mineral parasites, swarm eggs and needles (scavengers optional)
- [x] The original's menus and Options (Gameplay, Graphics, Controls with key rebinding), welcome window, Game menu
- [x] Chests, thrown torches, beacons, camera blocks, the original's inventory and item clicks, faster drawing
- [x] Procedural sound: synthesised effects, 3D positional playback and Options → Sounds (the original has no audio)
- [x] Multiplayer: listen & headless dedicated servers, chunked world sync, chat, scoreboard and Options → Network

## Credits

Corneroids was created by **Mikko Pulkki**. The bundled mods are by **DarthNox** and **Chef Anon** (CADNR v21),
**Navar0nius** (Random Stuff) and **Sord213** (textures). The bundled game data and mods belong to their authors and
are not covered by this project's licence; they are included for preservation and will be removed on request. See
[CREDITS.md](CREDITS.md).

## License

The code is licensed under the [GNU General Public License v3.0](LICENSE).
