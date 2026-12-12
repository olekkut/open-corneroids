using Godot;
using OpenCorneroids.Content.Itemsets;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Items;
using OpenCorneroids.Simulation.Player;
using OpenCorneroids.Simulation.Shapes;
using OpenCorneroids.Simulation.Ships;
using Orientation = OpenCorneroids.Simulation.Shapes.Orientation;

namespace OpenCorneroids.Game.Player;

public partial class FlyCamera
{
    const float Reach = 8f;
    const float SelectorScale = 1.03f;

    /// <summary><c>sv_use_reach</c>: E and F reach 1.7 m from the eye to the block, as in the original.</summary>
    static float UseReach => Settings.GameSettings.Cvars.Float(Simulation.Settings.Cvars.UseReach);

    /// <summary>How far the aim ray looks: far enough to place blocks and for the use reach.</summary>
    static float AimReach => Math.Max(Reach, UseReach);

    /// <summary>Reach of the console binding tool, <c>sv_bind_distance</c>.</summary>
    static float BindReach => Settings.GameSettings.Cvars.Float(Simulation.Settings.Cvars.BindDistance);

    /// <summary>
    /// Whether E and F reach the aimed block (<see cref="UseReach"/>). A pinned aim, which the <c>--launch</c> and
    /// screenshot hooks set, always does.
    /// </summary>
    bool CanUseTarget => PlayerInteractionRules.CanUseTarget(_hasTarget, PinnedAim is not null, _aimDistance, UseReach);

    MeshInstance3D _highlight = null!;
    /// <summary>Ghost of the multi-block a placement would place: its footprint as a wire box, its model as the
    /// see-through textured model (so the player sees which way its faces point), tinted green when it fits and red
    /// when it doesn't.</summary>
    MeshInstance3D _ghostFootprint = null!, _ghostModel = null!;
    /// <summary>0.1 × 0.1 thick red attachment beam connecting a previewed block to the object it joins, as in the original.</summary>
    MeshInstance3D _attachLine = null!;
    /// <summary>Depth-tested 8-corner selector brackets drawn while holding a console's binding or camera tool.</summary>
    MeshInstance3D _bindOverlay = null!;
    ImmediateMesh _bindOverlayMesh = null!;
    StandardMaterial3D _bindOverlayMaterial = null!;
    ImageTexture _cornerTexture = null!;
    Material _ghostWireOk = null!, _ghostWireBad = null!;
    /// <summary>Ghost model materials by [placeable, cutout]: a cutout model (big window) keeps its holes.</summary>
    readonly ShaderMaterial[,] _ghostModelMaterials = new ShaderMaterial[2, 2];
    /// <summary>The block and orientation <see cref="_ghostModel"/>'s mesh was built for; rebuilt only when they change,
    /// not every time the aim moves (the mesh sits at origin zero and is moved).</summary>
    (ushort Block, Orientation Orientation)? _ghostMeshFor;
    MeshInstance3D? _facing;

    float _aimDistance = float.PositiveInfinity;
    bool _hasTarget;
    BlockTarget _target;
    Aim _aim;

    enum BindToolKind { Triggers, Camera }
    readonly record struct ActiveBindTool(BlockGrid Grid, Vector3I ConsoleCell, ConsoleComponent Component, BindToolKind Kind);
    ActiveBindTool? _bindTool;

    void SetupOverlays(VoxelWorld world)
    {
        _cornerTexture = CornerBracketTexture();
        _highlight = new MeshInstance3D
        {
            Mesh = SelectorBoxMesh(SelectorMaterial(_cornerTexture, new Color(1f, 1f, 1f, 0.9f))),
            Visible = false,
            TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_highlight);
        _ghostWireOk = SelectorMaterial(_cornerTexture, Colors.White);
        _ghostWireBad = SelectorMaterial(_cornerTexture, new Color(1f, 0.25f, 0.2f));
        var ghostShader = GD.Load<Shader>("res://shaders/ghost.gdshader");
        for (int placeable = 0; placeable < 2; placeable++)
        for (int cutout = 0; cutout < 2; cutout++)
        {
            var material = new ShaderMaterial { Shader = ghostShader };
            material.SetShaderParameter("albedo_atlas", world.Textures.Albedo);
            material.SetShaderParameter("cutout", cutout == 1);
            // Valid placements show natural block colours inside white corner brackets, as in the original; blocked ones tint red.
            material.SetShaderParameter("tint", placeable == 1 ? Colors.White : new Color(1f, 0.22f, 0.18f));
            material.SetShaderParameter("tint_amount", placeable == 1 ? 0f : 0.55f);
            _ghostModelMaterials[placeable, cutout] = material;
        }
        _ghostFootprint = new MeshInstance3D
        {
            Mesh = SelectorBoxMesh(_ghostWireOk), Visible = false, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _ghostModel = new MeshInstance3D
        {
            Visible = false, TopLevel = true, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _attachLine = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = Vector3.One },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(1f, 0.12f, 0.1f),
            },
            Visible = false,
            TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        _bindOverlayMesh = new ImmediateMesh();
        _bindOverlayMaterial = SelectorMaterial(_cornerTexture, Colors.White, vertexColors: true);
        _bindOverlay = new MeshInstance3D
        {
            Mesh = _bindOverlayMesh,
            Visible = false,
            TopLevel = true,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_ghostFootprint);
        AddChild(_ghostModel);
        AddChild(_attachLine);
        AddChild(_bindOverlay);
    }

    bool TryGetLiveTarget(out BlockTarget target, out ushort block)
    {
        if (TargetLiveness.TryResolveBlock(_hasTarget, _hasTarget ? _target.Grid : null, IsGridLive, g => g.BlockOf(_target), out block))
        {
            target = _target;
            return true;
        }
        _hasTarget = false;
        target = default;
        return false;
    }

    BlockTarget? LiveTarget() => TryGetLiveTarget(out var target, out _) ? target : null;

    Aim? LiveAim()
    {
        if (TargetLiveness.IsAimLive(_hasTarget, _hasTarget ? _aim.Grid : null, IsGridLive, g => g.IsSolid(_aim.Hit)))
            return _aim;
        _hasTarget = false;
        return null;
    }

    /// <summary>Places at the current aim (the pinned one, if any); <c>--place</c> uses it.</summary>
    public void PlaceAtAim()
    {
        if (PinnedAim is { } pin && TargetLiveness.IsAimLive(true, pin.Grid, IsGridLive, g => g.IsSolid(pin.Hit))) _mode.Place(GlobalPosition, pin);
        else if (_grids.Raycast(GlobalPosition, -GlobalTransform.Basis.Z, Reach, out var aim)) _mode.Place(GlobalPosition, aim);
        else _mode.PlaceInSpace(GlobalPosition);
    }

    /// <summary>E at the current aim (the pinned one, if any); <c>--launch</c> uses it on a console.</summary>
    public void InteractAtAim()
    {
        if (PinnedAim is { } pin && TargetLiveness.IsAimLive(true, pin.Grid, IsGridLive, g => g.IsSolid(pin.Hit)))
            (_hasTarget, _aim, _target) = (true, pin, pin.Grid.TargetAt(pin.Hit));
        Interact();
    }

    public void OpenInventory()
    {
        if (_windows is null || !_windows.HasSurvivalInventory)
        {
            _hud.Flash("Creative mode has no inventory", warning: true);
            return;
        }
        StopActions();
        _windows.OpenInventory();
    }

    /// <summary>Opens a station's blueprints. Also used by <c>--open=crafting</c>, which needs no aiming.</summary>
    public void OpenCrafting(CraftingStation station, string title)
    {
        if (_windows is null || !_windows.HasSurvivalInventory)
        {
            _hud.Flash("Crafting is off in creative mode", warning: true);
            return;
        }
        StopActions();
        _windows.OpenCrafting(station, title);
    }

    /// <summary>Ours: raised after the local player opens a block container (for multiplayer last-write-wins sync).</summary>
    public event Action<BlockGrid, Int3, Inventory>? ContainerOpened;

    /// <summary>Opens the chest at <paramref name="cell"/> of <paramref name="grid"/>, as E on it does.</summary>
    public void OpenContainer(BlockGrid grid, Int3 cell, ContainerComponent container)
    {
        // The mode, not only the panels: those stay after a switch from survival to creative.
        if (_windows is null || !_windows.HasSurvivalInventory || _mode is not SurvivalMode)
        {
            _hud.Flash("Containers are off in creative mode", warning: true);
            return;
        }
        var inventory = grid.OpenContainer(cell, container);
        OpenContainerWindow(inventory, ContainerRules.Size(container).Width,
            () => _grids.Contains(grid) && grid.Containers.TryGet(cell) == inventory);
        ContainerOpened?.Invoke(grid, cell, inventory);
    }

    /// <summary>
    /// Shows a chest's window. <paramref name="stillThere"/> closes it once the chest is gone; <c>--open=container</c>
    /// also uses this for a demo chest that belongs to no block.
    /// </summary>
    public void OpenContainerWindow(Inventory container, int width, Func<bool>? stillThere = null)
    {
        // The mode, not only the panels: those stay after a switch from survival to creative.
        if (_windows is null || !_windows.HasSurvivalInventory || _mode is not SurvivalMode)
        {
            _hud.Flash("Containers are off in creative mode", warning: true);
            return;
        }
        StopActions();
        _windows.OpenContainer(container, width, stillThere);
    }

    /// <summary>Equips <paramref name="consoleCell"/>'s trigger binding tool (deselecting the hotbar), as pressing F on it does.</summary>
    public void EquipConsoleBindTool(BlockGrid grid, Vector3I consoleCell, ConsoleComponent component)
    {
        grid.Consoles.GetOrCreate(consoleCell.ToInt3(), component.Buttons, component.GunsOnly);
        _mode.Deselect();
        _bindTool = new ActiveBindTool(grid, consoleCell, component, BindToolKind.Triggers);
    }

    bool HasConsoleAt(BlockGrid grid, Vector3I consoleCell)
    {
        var obj = grid.ObjectAtOrigin(consoleCell) ?? grid.ObjectAt(consoleCell);
        var block = obj?.Block ?? grid.Get(consoleCell);
        return block != BlockPalette.Air && _grids.Palette.Item(block).Get<ConsoleComponent>() is not null;
    }

    /// <summary>Opens the "Control block" window for a console. Also used by <c>--open=console</c>.</summary>
    public void OpenConsoleWindow(BlockGrid grid, Vector3I consoleCell, ConsoleComponent component)
    {
        if (_windows is null) return;
        bool StillThere() => ConsoleWindowLiveness.IsConsoleAlive(grid, IsGridLive, g => HasConsoleAt(g, consoleCell));
        if (!StillThere()) return;
        StopActions();
        grid.Consoles.GetOrCreate(consoleCell.ToInt3(), component.Buttons, component.GunsOnly);
        if (_bindTool is null)
        {
            _mode.Deselect();
            _bindTool = new ActiveBindTool(grid, consoleCell, component, BindToolKind.Triggers);
        }
        _windows.OpenConsoleWindow(grid, consoleCell, component, onSetCamera: () =>
        {
            if (!StillThere()) return;
            _mode.Deselect();
            _bindTool = new ActiveBindTool(grid, consoleCell, component, BindToolKind.Camera);
        }, stillThere: StillThere);
    }

    /// <summary>Opens the "Power network" popup. Also used by <c>--open=power</c>.</summary>
    public void OpenPowerWindow(PowerNetworkInfo network)
    {
        if (_windows is null) return;
        StopActions();
        _windows.OpenPowerWindow(network);
    }

    /// <summary>Opens the F1 Help &amp; Controls window. Also used by <c>--open=help</c>.</summary>
    public void OpenHelp()
    {
        if (_windows is null) return;
        StopActions();
        _windows.OpenHelpWindow();
    }

    /// <summary>R/middle mouse. Multi-blocks and turnable single blocks (<see cref="BlockPalette.IsTurnable"/>) turn; with a
    /// plain cube or nothing selected the key says so instead of claiming a turn nobody can see.</summary>
    void Turn(Func<Orientation, Orientation> turn)
    {
        var selected = _mode.SelectedBlock;
        if (!_grids.Palette.IsObject(selected) && !_grids.Palette.IsTurnable(selected))
        {
            _hud.Flash(selected == BlockPalette.Air ? "Nothing selected to turn" : $"{_grids.Palette.Item(selected).Name} looks the same any way round");
            return;
        }
        var orientation = turn(_mode.Orientation);
        _mode.Orientation = orientation;
        _hud.Flash($"Orientation {orientation.Describe()}");
    }

    /// <summary>R and the middle button: cycles all 24 orientations via <see cref="OrientationCycle.Next"/>.</summary>
    static Orientation NextOrientation(Orientation o) => OrientationCycle.Next(o);

    /// <summary>
    /// E, within <c>sv_use_reach</c>: a door opens or closes (in either mode); a console of the static world launches its
    /// structure as a ship, a ship's console is for piloting; a chest opens; a crafting station, single-cell or
    /// multi-block, opens crafting.
    /// </summary>
    void Interact()
    {
        if (!CanUseTarget || !TryGetLiveTarget(out var target, out var block)) return;
        if (target.Object is { Door: not null } door)
        {
            target.Grid.ToggleDoor(door);
            return;
        }
        var item = _grids.Palette.Item(block);
        if (item.Get<ConsoleComponent>() is not null)
        {
            UseConsole(target);
            return;
        }
        if (item.Get<ContainerComponent>() is { } container)
        {
            OpenContainer(target.Grid, target.Object?.Origin ?? target.Cell.ToInt3(), container);
            return;
        }
        if (item.Get<CraftingStationComponent>() is not { } station)
        {
            _hud.Flash($"{item.Name} has no use");
            return;
        }
        OpenCrafting(station.Station, item.Name);
    }

    /// <summary>E on a console: launch from the world, pilot on a ship.</summary>
    void UseConsole(BlockTarget console)
    {
        if (console.Grid is ShipGrid ship)
        {
            Pilot(ship, console);
            return;
        }
        _bindTool = null;
        var (launched, message) = _grids.LaunchShip(console);
        _hud.Flash(message, warning: launched is null, seconds: 4);
        // The structure left the grid it was aimed in; aim again next frame rather than at a stale target.
        PinnedAim = null;
        _hasTarget = false;
    }

    /// <summary>
    /// F: edit the aimed block, as in the original. On a console, equips its colour-group binding tool (deselecting the
    /// hotbar), or if already holding that console's binding or camera tool, opens the "Control block" key-binding
    /// window. On any other powered block, opens the "Power network" status popup.
    /// </summary>
    void EditBlock()
    {
        ValidateBindTool();
        BlockTarget target = default;
        ushort block = BlockPalette.Air;
        bool hasUsableTarget = CanUseTarget && TryGetLiveTarget(out target, out block);
        if (hasUsableTarget && _grids.Palette.Item(block).Get<ConsoleComponent>() is { } consoleComp)
        {
            var consoleCell = target.Object is { } o ? o.Origin.ToGodot() : target.Cell;
            target.Grid.Consoles.GetOrCreate(consoleCell.ToInt3(), consoleComp.Buttons, consoleComp.GunsOnly);
            // Either of this console's tools in hand (triggers or camera): F opens its window, as in the original.
            if (_bindTool is { } bt && bt.Grid == target.Grid && bt.ConsoleCell == consoleCell)
            {
                OpenConsoleWindow(target.Grid, consoleCell, consoleComp);
                return;
            }
            EquipConsoleBindTool(target.Grid, consoleCell, consoleComp);
            return;
        }

        if (_bindTool is { } activeBt)
        {
            OpenConsoleWindow(activeBt.Grid, activeBt.ConsoleCell, activeBt.Component);
            return;
        }

        if (!hasUsableTarget) return;
        var item = _grids.Palette.Item(block);
        if (_grids.Palette.IsPowered(block) && target.Grid.Systems.NetworkOf(target) is { } network)
        {
            OpenPowerWindow(network);
            return;
        }

        _hud.Flash($"{item.Name} has nothing to edit");
    }

    void ApplyBindToolClick()
    {
        ValidateBindTool();
        if (_bindTool is not { } bt) return;
        if (!TryGetLiveTarget(out var target, out var targetBlock)) return;
        if (target.Grid != bt.Grid || _aimDistance > BindReach)
        {
            if (target.Grid == bt.Grid && _aimDistance > BindReach)
                _hud.Flash("Move closer (within 3 m) to bind blocks", warning: true);
            // Only blocks of the console's own ship or structure, triggers and cameras alike. For cameras that is Ours:
            // the original binds any camera block in reach, even on another object.
            else if (target.Grid != bt.Grid)
                _hud.Flash("Blocks can only be bound on the same ship or structure", warning: true);
            return;
        }

        var targetCell = target.Object is { } obj ? obj.Origin.ToGodot() : target.Cell;
        if (targetCell == bt.ConsoleCell) return;
        var targetItem = _grids.Palette.Item(targetBlock);
        bool isCamera = targetItem.Kind == "camera";
        bool isThruster = targetItem.Get<ThrusterComponent>() is not null;
        bool isGun = targetItem.Get<GunComponent>() is not null;

        if (bt.Kind == BindToolKind.Camera)
        {
            if (!PlayerInteractionRules.CanBindTarget(isCameraTool: true, bt.Component.GunsOnly, isCamera, isThruster, isGun))
            {
                _hud.Flash($"{targetItem.Name} is not a camera block", warning: true);
                return;
            }
            bool bound = bt.Grid.Consoles.ToggleCamera(bt.ConsoleCell.ToInt3(), bt.Component.Buttons, bt.Component.GunsOnly, targetCell.ToInt3());
            _hud.Flash(bound ? $"Bound {targetItem.Name} to console" : $"Unbound {targetItem.Name} from console");
            return;
        }

        if (!PlayerInteractionRules.CanBindTarget(isCameraTool: false, bt.Component.GunsOnly, isCamera, isThruster, isGun))
        {
            _hud.Flash(bt.Component.GunsOnly ? "Gun consoles can only bind cannons" : $"{targetItem.Name} cannot be bound to a console", warning: true);
            return;
        }

        int group = bt.Grid.Consoles.CycleTarget(bt.ConsoleCell.ToInt3(), bt.Component.Buttons, bt.Component.GunsOnly,
            targetCell.ToInt3(), isThruster, isGun);
        if (group < 0)
        {
            _hud.Flash($"Unbound {targetItem.Name}");
        }
        else
        {
            var state = bt.Grid.Consoles.GetOrCreate(bt.ConsoleCell.ToInt3(), bt.Component.Buttons, bt.Component.GunsOnly);
            _hud.Flash($"Bound {targetItem.Name} to {ConsoleBinding.ColorGroups[group].Name} (key: {state.Groups[group].Key})");
        }
    }

    void ValidateBindTool()
    {
        if (_bindTool is not { } bt) return;
        if (!IsInstanceValid(bt.Grid) || !_grids.Contains(bt.Grid))
        {
            _bindTool = null;
            return;
        }
        var obj = bt.Grid.ObjectAtOrigin(bt.ConsoleCell) ?? bt.Grid.ObjectAt(bt.ConsoleCell);
        var block = obj?.Block ?? bt.Grid.Get(bt.ConsoleCell);
        if (block == BlockPalette.Air || _grids.Palette.Item(block).Get<ConsoleComponent>() is null)
            _bindTool = null;
    }

    string BuildCenterPrompt()
    {
        bool windowOpen = WindowOpen;
        bool seated = _seat is not null;
        bool hasCameraTool = _bindTool is { Kind: BindToolKind.Camera };
        bool hasTriggerTool = _bindTool is { Kind: BindToolKind.Triggers };
        if (windowOpen || seated || hasCameraTool || hasTriggerTool || _beaconTool)
        {
            return PlayerInteractionRules.BuildCenterPrompt(
                windowOpen, seated, hasCameraTool, hasTriggerTool,
                _beaconTool, _beaconTool ? BeaconPrompt() : "",
                showHints: false, canUseTarget: false,
                isConsole: false, canEditPowered: false, canUseBlock: false);
        }

        bool showHints = Rules.Bool(Simulation.Settings.Cvars.ShowHints);
        if (!showHints || !CanUseTarget || !TryGetLiveTarget(out var target, out var block)) return "";

        var item = _grids.Palette.Item(block);
        bool isConsole = item.Get<ConsoleComponent>() is not null;
        bool canEdit = !isConsole && _grids.Palette.IsPowered(block) && target.Grid.Systems.NetworkOf(target) is not null;
        bool canUse = !isConsole && (target.Object?.Door is not null || item.Get<CraftingStationComponent>() is not null
                                     || item.Get<ContainerComponent>() is not null);
        return PlayerInteractionRules.BuildCenterPrompt(
            windowOpen: false, seated: false, hasCameraBindTool: false, hasTriggerBindTool: false,
            hasBeaconTool: false, beaconPrompt: "", showHints: true, canUseTarget: true,
            isConsole, canEdit, canUse);
    }

    // ---- highlights, binding overlay and placement ghosts ----

    void ShowHighlight()
    {
        bool miningReady = _mode.SelectedBlock == BlockPalette.Air && (_mode.HeldItem?.Get<DrillComponent>() is not null || !_mode.HasInventory);
        _highlight.Visible = !WindowOpen && _hasTarget && _bindTool is null && !_beaconTool && miningReady;
        if (!_highlight.Visible) return;
        Transform3D local;
        if (_target.Object is { } obj)
        {
            var size = obj.RotatedSize.ToVector3().ToGodot();
            local = new Transform3D(Basis.Identity.Scaled(size * SelectorScale), obj.Origin.ToGodot() + size * 0.5f);
        }
        else
        {
            var cell = _target.Cell;
            local = new Transform3D(Basis.Identity.Scaled(Vector3.One * SelectorScale), new Vector3(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f));
        }
        _highlight.GlobalTransform = _target.Grid.GlobalTransform * local;
    }

    void ShowBindOverlay()
    {
        _bindOverlayMesh.ClearSurfaces();
        if (_bindTool is not { } bt || !IsInstanceValid(bt.Grid) || !_grids.Contains(bt.Grid))
        {
            _bindOverlay.Visible = false;
            return;
        }

        _bindOverlayMesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, _bindOverlayMaterial);
        bool any = false;

        void AddBox(BlockGrid grid, Vector3I cell, Color color, float scale = SelectorScale)
        {
            Transform3D worldTransform;
            if ((grid.ObjectAtOrigin(cell) ?? grid.ObjectAt(cell)) is { } obj)
            {
                var size = obj.RotatedSize.ToVector3().ToGodot();
                var center = obj.Origin.ToGodot() + size * 0.5f;
                worldTransform = grid.GlobalTransform * new Transform3D(Basis.Identity.Scaled(size * scale), center);
            }
            else
            {
                worldTransform = grid.GlobalTransform * new Transform3D(Basis.Identity.Scaled(Vector3.One * scale),
                    new Vector3(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f));
            }
            AppendSelectorBox(_bindOverlayMesh, worldTransform, color);
            any = true;
        }

        // Active console in Blue, as in the original.
        AddBox(bt.Grid, bt.ConsoleCell, Color.Color8(0, 48, 255), 1.04f);

        var state = bt.Grid.Consoles.GetOrCreate(bt.ConsoleCell.ToInt3(), bt.Component.Buttons, bt.Component.GunsOnly);
        if (bt.Kind == BindToolKind.Triggers)
        {
            for (int g = 0; g < state.GroupCount; g++)
            {
                var rgb = state.Groups[g].ColorGroup.Color;
                var color = new Color(rgb.R / 255f, rgb.G / 255f, rgb.B / 255f);
                foreach (var target in state.Groups[g].Targets)
                    AddBox(bt.Grid, target.ToGodot(), color, SelectorScale);
            }
        }
        // The bound camera in Magenta, only while choosing a camera, as in the original.
        if (bt.Kind == BindToolKind.Camera && state.Camera is { } cam)
            AddBox(bt.Grid, cam.ToGodot(), new Color(1f, 0f, 1f), SelectorScale);

        // White highlight on aimed bindable block within 3.0 units on the same grid, as in the original.
        if (!WindowOpen && _hasTarget && _target.Grid == bt.Grid && _aimDistance <= BindReach)
        {
            var aimedCell = _target.Object is { } ao ? ao.Origin.ToGodot() : _target.Cell;
            if (aimedCell != bt.ConsoleCell)
            {
                var aimedBlock = bt.Grid.BlockOf(_target);
                if (aimedBlock != BlockPalette.Air)
                {
                    var aimedItem = _grids.Palette.Item(aimedBlock);
                    bool valid = PlayerInteractionRules.CanBindTarget(
                        isCameraTool: bt.Kind == BindToolKind.Camera,
                        gunsOnlyConsole: bt.Component.GunsOnly,
                        targetIsCamera: aimedItem.Kind == "camera",
                        targetIsThruster: aimedItem.Get<ThrusterComponent>() is not null,
                        targetIsGun: aimedItem.Get<GunComponent>() is not null);
                    if (valid)
                        AddBox(bt.Grid, aimedCell, Colors.White, 1.055f);
                }
            }
        }

        _bindOverlayMesh.SurfaceEnd();
        _bindOverlay.Visible = any;
    }

    void HideGhost()
    {
        _ghostFootprint.Visible = _ghostModel.Visible = _attachLine.Visible = false;
        if (_facing is not null) _facing.Visible = false;
    }

    Vector3 ShowObjectGhostVisual(Transform3D frame, Vector3 localOrigin, ushort block, BlockShape shape, Orientation orientation, bool placeable)
    {
        var bounds = shape.RotatedSize(orientation).ToVector3().ToGodot();
        var boundsCenter = localOrigin + bounds * 0.5f;
        _ghostFootprint.GlobalTransform = frame * new Transform3D(Basis.Identity.Scaled(bounds * SelectorScale), boundsCenter);
        _ghostFootprint.MaterialOverride = placeable ? _ghostWireOk : _ghostWireBad;
        _ghostFootprint.Visible = true;

        if (_ghostMeshFor != (block, orientation))
        {
            _ghostModel.Mesh = _grids.World.ModelMesh(block, orientation, _ghostModelMaterials[1, 0]);
            _ghostMeshFor = (block, orientation);
        }
        var model = shape.ModelBox(Int3.Zero, orientation);
        var size = model.Size.ToGodot();
        var center = model.Center.ToGodot();
        var scale = new Vector3((size.X + 0.006f) / size.X, (size.Y + 0.006f) / size.Y, (size.Z + 0.006f) / size.Z);
        _ghostModel.GlobalTransform = frame * new Transform3D(Basis.Identity.Scaled(scale), localOrigin + center - center * scale);
        _ghostModel.MaterialOverride = _ghostModelMaterials[placeable ? 1 : 0, _grids.Palette.IsCutout(block) ? 1 : 0];
        _ghostModel.Visible = true;

        _facing ??= FacingArrow();
        _facing.GlobalTransform = ArrowTransform(frame, boundsCenter, localOrigin + center, size, orientation);
        _facing.Visible = true;
        return center;
    }

    Vector3 ShowSingleBlockGhostVisual(Transform3D frame, Vector3 localOrigin, ushort block, Orientation orientation, bool placeable)
    {
        var turn = _grids.Palette.IsTurnable(block) ? orientation : Orientation.Default;
        if (_ghostMeshFor != (block, turn))
        {
            _ghostModel.Mesh = ChunkMesher.SingleBlock(_grids.Palette, block, turn, _ghostModelMaterials[1, 0]);
            _ghostMeshFor = (block, turn);
        }
        const float grow = 1.006f;
        var center = new Vector3(0.5f, 0.5f, 0.5f);
        var blockCenter = localOrigin + center;
        _ghostFootprint.GlobalTransform = frame * new Transform3D(Basis.Identity.Scaled(Vector3.One * SelectorScale), blockCenter);
        _ghostFootprint.MaterialOverride = placeable ? _ghostWireOk : _ghostWireBad;
        _ghostFootprint.Visible = true;

        _ghostModel.GlobalTransform = frame * new Transform3D(Basis.Identity.Scaled(Vector3.One * grow), localOrigin + center - center * grow);
        _ghostModel.MaterialOverride = _ghostModelMaterials[placeable ? 1 : 0, _grids.Palette.IsCutout(block) ? 1 : 0];
        _ghostModel.Visible = true;

        _facing ??= FacingArrow();
        _facing.GlobalTransform = ArrowTransform(frame, blockCenter, blockCenter, Vector3.One, orientation);
        _facing.Visible = true;
        return blockCenter;
    }

    void ShowGhost()
    {
        if (WindowOpen || _bindTool is not null || _beaconTool)
        {
            HideGhost();
            return;
        }

        if (!_hasTarget)
        {
            ShowSpaceGhost();
            return;
        }

        var plan = _mode.PlanObject(GlobalPosition, _aim);
        if (plan is null)
        {
            _ghostFootprint.Visible = _ghostModel.Visible = false;
            ShowBlockGhost();
            return;
        }

        var p = plan.Value;
        var frame = p.Grid.GlobalTransform;
        var origin = p.Origin.ToGodot();
        var center = ShowObjectGhostVisual(frame, origin, p.Block, p.Shape, p.Orientation, p.Placeable);

        if (p.Grid is ShipGrid ship)
            ShowAttachmentLine(frame * (origin + center), ship.GlobalTransform * ship.Mass.CenterOfMass.ToGodot());
        else
            _attachLine.Visible = false;
    }

    void ShowSpaceGhost()
    {
        if (_mode.PlanSpacePlacement(GlobalPosition, -GlobalTransform.Basis.Z) is not { } sp)
        {
            HideGhost();
            return;
        }

        var frame = sp.TargetGrid?.GlobalTransform ?? new Transform3D(Basis.Identity, sp.WorldCenter);
        if (sp.Shape is { } shape)
        {
            var bounds = shape.RotatedSize(sp.Orientation).ToVector3().ToGodot();
            var localOrigin = sp.TargetGrid is not null ? (Vector3)sp.LocalOrigin : -bounds * 0.5f;
            ShowObjectGhostVisual(frame, localOrigin, sp.Block, shape, sp.Orientation, sp.Placeable);
        }
        else
        {
            var localOrigin = sp.TargetGrid is not null ? (Vector3)sp.LocalOrigin : new Vector3(-0.5f, -0.5f, -0.5f);
            ShowSingleBlockGhostVisual(frame, localOrigin, sp.Block, sp.Orientation, sp.Placeable);
        }

        if (sp.LineTargetWorld is { } targetWorld)
            ShowAttachmentLine(sp.WorldCenter, targetWorld);
        else
            _attachLine.Visible = false;
    }

    void ShowBlockGhost()
    {
        var block = _mode.SelectedBlock;
        if (!_hasTarget || WindowOpen || block == BlockPalette.Air || _grids.Palette.IsObject(block) || _aim.Hit == _aim.Before)
        {
            HideGhost();
            return;
        }
        bool fits = _mode.PlacementProblem(GlobalPosition, _aim.Grid, _aim.Before) is null;
        var blockCenter = ShowSingleBlockGhostVisual(_aim.Grid.GlobalTransform, _aim.Before, block, _mode.Orientation, fits);

        if (_aim.Grid is ShipGrid ship)
            ShowAttachmentLine(_aim.Grid.ToGlobal(blockCenter), ship.GlobalTransform * ship.Mass.CenterOfMass.ToGodot());
        else
            _attachLine.Visible = false;
    }

    /// <summary>Draws the 0.1 × 0.1 red attachment beam between <paramref name="from"/> and <paramref name="to"/>, as in the original.</summary>
    void ShowAttachmentLine(Vector3 from, Vector3 to)
    {
        var diff = to - from;
        float length = diff.Length();
        if (length < 0.05f)
        {
            _attachLine.Visible = false;
            return;
        }
        var forward = diff / length;
        var up = Mathf.Abs(forward.Y) < 0.99f ? Vector3.Up : Vector3.Right;
        var right = forward.Cross(up).Normalized();
        var orthoUp = right.Cross(forward).Normalized();
        var basis = new Basis(right * 0.1f, orthoUp * 0.1f, -forward * length);
        _attachLine.GlobalTransform = new Transform3D(basis, (from + to) * 0.5f);
        _attachLine.Visible = true;
    }

    static Transform3D ArrowTransform(Transform3D frame, Vector3 boundsCenter, Vector3 modelCenter, Vector3 modelSize, Orientation orientation)
    {
        var basis = TurnBasis(orientation);
        var up = basis.Y;
        float halfAlongUp = 0.5f * (Mathf.Abs(up.X) * modelSize.X + Mathf.Abs(up.Y) * modelSize.Y + Mathf.Abs(up.Z) * modelSize.Z);
        float modelTopFromBoundsCenter = (modelCenter - boundsCenter).Dot(up) + halfAlongUp;
        float shift = MathF.Max(0f, modelTopFromBoundsCenter - 0.5f);
        return frame * new Transform3D(basis, boundsCenter + up * shift);
    }

    static Basis TurnBasis(Orientation o) => new(
        o.Apply(System.Numerics.Vector3.UnitX).ToGodot(),
        o.Apply(System.Numerics.Vector3.UnitY).ToGodot(),
        o.Apply(System.Numerics.Vector3.UnitZ).ToGodot());

    MeshInstance3D FacingArrow()
    {
        static StandardMaterial3D Paint(Color c) => new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = c,
        };
        var mesh = new ArrayMesh();
        var shaft = new CylinderMesh { TopRadius = 0.08f, BottomRadius = 0.08f, Height = 1.0f, RadialSegments = 10 };
        var head = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.24f, Height = 0.45f, RadialSegments = 14 };
        var st = new SurfaceTool();
        st.AppendFrom(shaft, 0, new Transform3D(Basis.Identity, new Vector3(0, 0.5f, 0)));
        st.SetMaterial(Paint(new Color(0.95f, 0.08f, 0.06f)));
        st.Commit(mesh);
        st = new SurfaceTool();
        st.AppendFrom(head, 0, new Transform3D(Basis.Identity, new Vector3(0, 1.225f, 0)));
        st.SetMaterial(Paint(Colors.White));
        st.Commit(mesh);
        var arrow = new MeshInstance3D { Mesh = mesh, TopLevel = true, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        AddChild(arrow);
        return arrow;
    }

    // ---- 8-corner selector box (classic Corneroids squareCorners style) ----

    static readonly (Vector3 Normal, Vector3 Right, Vector3 Up)[] SelectorFaces =
    [
        (Vector3.Right, new(0, 0, -1), Vector3.Up),
        (Vector3.Left, new(0, 0, 1), Vector3.Up),
        (Vector3.Back, Vector3.Right, Vector3.Up),
        (Vector3.Forward, Vector3.Left, Vector3.Up),
        (Vector3.Up, Vector3.Right, Vector3.Forward),
        (Vector3.Down, Vector3.Right, Vector3.Back),
    ];

    static ImageTexture CornerBracketTexture()
    {
        const int size = 64, arm = 13, thick = 4;
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        img.Fill(new Color(0, 0, 0, 0));
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool xOuter = x < thick || x >= size - thick;
            bool yOuter = y < thick || y >= size - thick;
            bool xArm = x < arm || x >= size - arm;
            bool yArm = y < arm || y >= size - arm;
            if ((xOuter && yArm) || (yOuter && xArm))
                img.SetPixel(x, y, Colors.White);
        }
        return ImageTexture.CreateFromImage(img);
    }

    static StandardMaterial3D SelectorMaterial(Texture2D cornerTex, Color color, bool vertexColors = false) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
        AlphaScissorThreshold = 0.5f,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
        AlbedoTexture = cornerTex,
        AlbedoColor = color,
        VertexColorUseAsAlbedo = vertexColors,
    };

    static ArrayMesh SelectorBoxMesh(Material material)
    {
        var vertices = new Vector3[24];
        var uvs = new Vector2[24];
        var indices = new int[36];
        for (int f = 0; f < SelectorFaces.Length; f++)
        {
            var (n, right, up) = SelectorFaces[f];
            Vector3 c = n * 0.5f, r = right * 0.5f, u = up * 0.5f;
            int v = f * 4, idx = f * 6;
            vertices[v + 0] = c - r + u;
            vertices[v + 1] = c + r + u;
            vertices[v + 2] = c + r - u;
            vertices[v + 3] = c - r - u;
            uvs[v + 0] = new Vector2(0, 0);
            uvs[v + 1] = new Vector2(1, 0);
            uvs[v + 2] = new Vector2(1, 1);
            uvs[v + 3] = new Vector2(0, 1);
            indices[idx + 0] = v + 0;
            indices[idx + 1] = v + 1;
            indices[idx + 2] = v + 2;
            indices[idx + 3] = v + 0;
            indices[idx + 4] = v + 2;
            indices[idx + 5] = v + 3;
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, material);
        return mesh;
    }

    static void AppendSelectorBox(ImmediateMesh mesh, Transform3D transform, Color color)
    {
        mesh.SurfaceSetColor(color);
        for (int f = 0; f < SelectorFaces.Length; f++)
        {
            var (n, right, up) = SelectorFaces[f];
            Vector3 c = n * 0.5f, r = right * 0.5f, u = up * 0.5f;
            Vector3 v0 = transform * (c - r + u);
            Vector3 v1 = transform * (c + r + u);
            Vector3 v2 = transform * (c + r - u);
            Vector3 v3 = transform * (c - r - u);

            mesh.SurfaceSetUV(new Vector2(0, 0)); mesh.SurfaceAddVertex(v0);
            mesh.SurfaceSetUV(new Vector2(1, 0)); mesh.SurfaceAddVertex(v1);
            mesh.SurfaceSetUV(new Vector2(1, 1)); mesh.SurfaceAddVertex(v2);

            mesh.SurfaceSetUV(new Vector2(0, 0)); mesh.SurfaceAddVertex(v0);
            mesh.SurfaceSetUV(new Vector2(1, 1)); mesh.SurfaceAddVertex(v2);
            mesh.SurfaceSetUV(new Vector2(0, 1)); mesh.SurfaceAddVertex(v3);
        }
    }
}
