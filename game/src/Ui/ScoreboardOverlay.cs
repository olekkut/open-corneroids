// Ours: multiplayer Tab-held scoreboard overlay displaying server info and connected players (as in the original).

using Godot;
using OpenCorneroids.Game.Multiplayer;
using OpenCorneroids.Game.Settings;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Game.Ui;

/// <summary>
/// Classic bevelled multiplayer scoreboard displayed while <c>Tab</c> is held (and hidden immediately on release).
/// Inactive in single-player, as in the original, and never captures mouse input.
/// </summary>
public partial class ScoreboardOverlay : CanvasLayer
{
    const double RefreshIntervalSeconds = 0.25;

    MultiplayerWorldController? _network;
    Func<bool>? _canShow;

    Control _root = null!;
    Label _headerLabel = null!;
    VBoxContainer _rowsBox = null!;
    double _refreshElapsed;
    bool _showing;

    /// <summary>True while the Tab scoreboard is currently visible.</summary>
    public bool IsShowing => _showing;

    public void Setup(Func<bool>? canShow = null)
    {
        _canShow = canShow;
        Layer = 4; // Above HUD/GameWindows (Layer 2), below Chat input (5), menus (6), and console (7).

        _root = new Control { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var window = ClassicWindow.Create("Scoreboard", bevel: 5, padLeft: 20, padTop: 34, padRight: 20, padBottom: 16);
        window.CustomMinimumSize = new Vector2(560, 260);
        window.MouseFilter = Control.MouseFilterEnum.Ignore;
        center.AddChild(window);

        var body = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        body.AddThemeConstantOverride("separation", 10);
        window.AddChild(body);

        _headerLabel = ClassicUi.Label("", 14, new Color(1f, 1f, 1f, 0.85f));
        body.AddChild(_headerLabel);

        // Column headers
        body.AddChild(BuildRow("Player", "Ping", "Blocks", "Deaths", new Color(0.95f, 0.92f, 0.65f), fontSize: 15));

        var tableField = ClassicField.Create(8);
        tableField.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        tableField.MouseFilter = Control.MouseFilterEnum.Ignore;
        body.AddChild(tableField);

        _rowsBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _rowsBox.AddThemeConstantOverride("separation", 4);
        tableField.AddChild(_rowsBox);
    }

    /// <summary>Binds this overlay to an active multiplayer controller (or null to disable in single-player).</summary>
    public void Bind(MultiplayerWorldController? network)
    {
        _network = network;
        if (_network is null || !_network.IsMultiplayer)
            SetVisibleState(false);
    }

    public override void _Process(double delta)
    {
        bool wantShow = _network is { IsMultiplayer: true }
            && (_canShow is null || _canShow())
            && Input.IsKeyPressed(Key.Tab);

        if (!wantShow)
        {
            if (_showing) SetVisibleState(false);
            return;
        }

        if (!_showing)
        {
            SetVisibleState(true);
            RefreshRows();
            _refreshElapsed = 0.0;
            return;
        }

        _refreshElapsed += Math.Max(0.0, double.IsFinite(delta) ? delta : 0.0);
        if (_refreshElapsed >= RefreshIntervalSeconds)
        {
            _refreshElapsed = 0.0;
            RefreshRows();
        }
    }

    public override void _ExitTree()
    {
        _network = null;
        _canShow = null;
        base._ExitTree();
    }

    void SetVisibleState(bool visible)
    {
        _showing = visible;
        if (_root is not null && GodotObject.IsInstanceValid(_root))
            _root.Visible = visible;
    }

    void RefreshRows()
    {
        if (_network is null || !_network.IsMultiplayer)
            return;

        ClearRows();

        var entries = _network.Scoreboard;
        var rows = ScoreboardFormatter.FormatRows(entries);

        if (_network.IsHost && _network.ServerSession is { } server)
        {
            _headerLabel.Text = ScoreboardFormatter.FormatHeader(
                isHost: true,
                endpoint: string.Empty,
                port: server.Port,
                playerCount: server.PlayerCount,
                maxPlayers: server.MaxPlayers);

            string hostName = GameSettings.Cvars.GetString(Cvars.PlayerName);
            _rowsBox.AddChild(BuildRow($"{hostName} (Host)", "0 ms", "-", "-", new Color(0.8f, 0.96f, 1f), fontSize: 15));
        }
        else if (_network.ClientSession is { } client)
        {
            _headerLabel.Text = ScoreboardFormatter.FormatHeader(
                isHost: false,
                endpoint: _network.RemoteEndpoint,
                port: 0,
                playerCount: Math.Max(rows.Count, client.Players.Count),
                maxPlayers: 0);
        }

        int localId = _network.ClientSession?.LocalPlayerId ?? 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            Color rowColor = localId > 0 && r.PlayerId == localId ? new Color(0.8f, 0.96f, 1f) : Colors.White;
            _rowsBox.AddChild(BuildRow(r.Name, r.PingText, r.BlocksText, r.DeathsText, rowColor, fontSize: 15));
        }

        if (rows.Count == 0 && !_network.IsHost)
        {
            var empty = ClassicUi.Label("Waiting for scoreboard data...", 14, new Color(1f, 1f, 1f, 0.7f));
            _rowsBox.AddChild(empty);
        }
    }

    void ClearRows()
    {
        if (_rowsBox is null || !GodotObject.IsInstanceValid(_rowsBox))
            return;
        foreach (var child in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(child);
            child.Free();
        }
    }

    static HBoxContainer BuildRow(string player, string ping, string blocks, string deaths, Color color, int fontSize)
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);

        var nameLabel = ClassicUi.Label(player, fontSize, color);
        nameLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(nameLabel);

        row.AddChild(RightCell(ping, 76, color, fontSize));
        row.AddChild(RightCell(blocks, 72, color, fontSize));
        row.AddChild(RightCell(deaths, 72, color, fontSize));
        return row;
    }

    static Label RightCell(string text, float width, Color color, int fontSize)
    {
        var label = ClassicUi.Label(text, fontSize, color);
        label.CustomMinimumSize = new Vector2(width, 0);
        label.HorizontalAlignment = HorizontalAlignment.Right;
        return label;
    }
}
