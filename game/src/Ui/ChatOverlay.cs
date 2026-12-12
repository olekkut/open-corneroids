// Ours: in-game multiplayer chat feed and Enter-activated input bar (multiplayer only, as in the original).

using Godot;
using OpenCorneroids.Game.Multiplayer;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Game.Ui;

/// <summary>
/// Bottom-left multiplayer chat feed and Enter-activated input bar.
/// Inactive in single-player, as in the original. Recent chat lines fade smoothly after 10 seconds while closed and
/// stay fully visible while the chat input bar is open. Pressing Escape cancels without opening the Game menu.
/// </summary>
public partial class ChatOverlay : CanvasLayer
{
    static readonly Color PlayerTextColor = Colors.White;
    static readonly Color SystemTextColor = new(1f, 0.92f, 0.55f);

    readonly ChatFeedState _feed = new();
    readonly PanelContainer[] _rowPanels = new PanelContainer[ChatFeedState.DefaultMaxVisibleMessages];
    readonly Label[] _rowLabels = new Label[ChatFeedState.DefaultMaxVisibleMessages];

    MultiplayerWorldController? _network;
    Func<bool>? _shouldCaptureOnClose;

    Control _root = null!;
    Control _inputBar = null!;
    LineEdit _input = null!;
    double _clockSeconds;
    bool _feedDirty;

    /// <summary>True while the chat input box is open and capturing keyboard typing.</summary>
    public bool IsInputOpen { get; private set; }

    /// <summary>True when bound to an active multiplayer host or client session.</summary>
    public bool IsMultiplayerActive => _network is { IsMultiplayer: true };

    public void Setup(Func<bool>? shouldCaptureOnClose = null)
    {
        _shouldCaptureOnClose = shouldCaptureOnClose;
        Layer = 5; // Above HUD/GameWindows (Layer 2) and Scoreboard (Layer 4), below menus (6) and console (7).

        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var anchor = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Alignment = BoxContainer.AlignmentMode.End,
            AnchorLeft = 0f,
            AnchorRight = 0f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 18f,
            OffsetRight = 560f,
            OffsetTop = -370f,
            OffsetBottom = -126f,
        };
        anchor.AddThemeConstantOverride("separation", 6);
        _root.AddChild(anchor);

        var feedBox = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.End,
        };
        feedBox.AddThemeConstantOverride("separation", 3);
        anchor.AddChild(feedBox);

        for (int i = 0; i < _rowPanels.Length; i++)
        {
            var panel = new PanelContainer
            {
                Visible = false,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            };
            panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color(0f, 0f, 0f, 0.45f),
                ContentMarginLeft = 8,
                ContentMarginRight = 10,
                ContentMarginTop = 3,
                ContentMarginBottom = 3,
            });
            var label = new Label
            {
                MouseFilter = Control.MouseFilterEnum.Ignore,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(0, 0),
            };
            label.AddThemeFontSizeOverride("font_size", 14);
            label.AddThemeColorOverride("font_color", PlayerTextColor);
            label.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, 0.75f));
            label.AddThemeConstantOverride("shadow_offset_x", 1);
            label.AddThemeConstantOverride("shadow_offset_y", 1);
            panel.AddChild(label);
            feedBox.AddChild(panel);
            _rowPanels[i] = panel;
            _rowLabels[i] = label;
        }

        // Classic bevelled input row shown only while typing (Enter to open, Enter to send, Esc to cancel).
        var inputWindow = ClassicWindow.Create("", bevel: 3, padLeft: 10, padTop: 8, padRight: 10, padBottom: 8);
        inputWindow.Visible = false;
        inputWindow.CustomMinimumSize = new Vector2(520, 44);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        inputWindow.AddChild(row);

        var prompt = ClassicUi.Label("Chat:", 15);
        prompt.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(prompt);

        _input = ClassicWidgets.TextBox("", maxLength: NetProtocol.MaxChatLength);
        _input.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _input.PlaceholderText = "Type message and press Enter (Esc to cancel)...";
        _input.CaretBlink = true;
        _input.TextSubmitted += OnTextSubmitted;
        row.AddChild(_input);

        anchor.AddChild(inputWindow);
        _inputBar = inputWindow;
    }

    /// <summary>Binds this overlay to an active multiplayer controller (or null to disable in single-player).</summary>
    public void Bind(MultiplayerWorldController? network)
    {
        if (ReferenceEquals(_network, network))
            return;

        UnbindNetwork();
        _network = network;
        _feed.Clear();

        if (_network is not null)
        {
            foreach (var msg in _network.ChatHistory)
                _feed.Add(msg, _clockSeconds);
            _network.ChatReceived += OnChatReceived;
            _feedDirty = true;
        }

        RefreshFeed();
    }

    /// <summary>Opens the chat input bar (Enter in play), releasing mouse capture and focusing the text box.</summary>
    public void OpenInput()
    {
        if (!IsMultiplayerActive || IsInputOpen)
            return;

        IsInputOpen = true;
        _inputBar.Visible = true;
        _input.Clear();
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _input.GrabFocus();
        _feedDirty = true;
        RefreshFeed();
    }

    /// <summary>Closes the chat input bar without sending and restores mouse capture when no other blocker is open.</summary>
    public void CloseInput()
    {
        if (!IsInputOpen)
            return;

        IsInputOpen = false;
        _input.ReleaseFocus();
        _input.Clear();
        _inputBar.Visible = false;
        _feedDirty = true;
        RefreshFeed();

        if (_shouldCaptureOnClose is null || _shouldCaptureOnClose())
            Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    public override void _Input(InputEvent @event)
    {
        if (!IsInputOpen)
            return;

        if (@event is InputEventKey { Pressed: true, Echo: false } key && GameInput.IsEscape(key))
        {
            CloseInput();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (!IsMultiplayerActive)
        {
            if (IsInputOpen) CloseInput();
            HideAllRows();
            return;
        }

        _clockSeconds += Math.Max(0.0, double.IsFinite(delta) ? delta : 0.0);
        if (_feed.Count > 0 || _feedDirty)
            RefreshFeed();
    }

    public override void _ExitTree()
    {
        UnbindNetwork();
        _shouldCaptureOnClose = null;
        _feed.Clear();
        base._ExitTree();
    }

    void OnTextSubmitted(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length > 0 && IsMultiplayerActive)
            _network?.SendChat(trimmed);
        CloseInput();
    }

    void OnChatReceived(ChatMessagePacket packet)
    {
        _feed.Add(packet, _clockSeconds);
        _feedDirty = true;
    }

    void RefreshFeed()
    {
        _feedDirty = false;
        var lines = _feed.GetVisibleLines(_clockSeconds, IsInputOpen, _rowPanels.Length);
        int count = lines.Count;
        for (int i = 0; i < _rowPanels.Length; i++)
        {
            if (i < count)
            {
                var line = lines[i];
                var panel = _rowPanels[i];
                var label = _rowLabels[i];
                label.Text = line.FormattedText;
                label.AddThemeColorOverride("font_color", line.IsSystem ? SystemTextColor : PlayerTextColor);
                panel.Modulate = new Color(1f, 1f, 1f, line.Alpha);
                panel.Visible = true;
            }
            else
            {
                _rowPanels[i].Visible = false;
            }
        }
    }

    void HideAllRows()
    {
        for (int i = 0; i < _rowPanels.Length; i++)
        {
            if (_rowPanels[i] is not null && _rowPanels[i].Visible)
                _rowPanels[i].Visible = false;
        }
    }

    void UnbindNetwork()
    {
        if (_network is not null)
        {
            _network.ChatReceived -= OnChatReceived;
            _network = null;
        }
    }
}
