// Ours: 3D remote multiplayer astronaut avatar reusing the original astronaut model and texture with a billboard name tag.

using System.Text;
using Godot;
using OpenCorneroids.Content.Vfs;
using OpenCorneroids.Content.Xnb;
using OpenCorneroids.Game.World;
using OpenCorneroids.Simulation.Multiplayer;
using Num = System.Numerics;

namespace OpenCorneroids.Game.Multiplayer;

/// <summary>
/// Per-world astronaut mesh and material loaded from the game's original <c>Models/astronaut_final.xnb</c> and
/// <c>Textures/astronaut.xnb</c> assets (with a procedural capsule fallback when content is absent).
/// Kept as an instance resource owner rather than static fields so nothing leaks past engine exit.
/// </summary>
public sealed class AstronautVisualAssets : IDisposable
{
    public const string ModelPath = "Models/astronaut_final.xnb";
    public const string TexturePath = "Textures/astronaut.xnb";

    Mesh? _mesh;
    StandardMaterial3D? _material;
    ImageTexture? _texture;
    bool _disposed;

    AstronautVisualAssets(Mesh mesh, StandardMaterial3D material, ImageTexture? texture, bool loadedFromXnb)
    {
        _mesh = mesh;
        _material = material;
        _texture = texture;
        LoadedFromXnb = loadedFromXnb;
    }

    /// <summary>True when the original astronaut <c>.xnb</c> model was loaded rather than the fallback mesh.</summary>
    public bool LoadedFromXnb { get; }

    /// <summary>True after <see cref="Dispose"/> has released the Godot resources.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Astronaut mesh ready for a <see cref="MeshInstance3D"/>.</summary>
    public Mesh Mesh
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed || _mesh is null, this);
            return _mesh;
        }
    }

    /// <summary>Astronaut surface material ready for a <see cref="MeshInstance3D"/>.</summary>
    public StandardMaterial3D Material
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed || _material is null, this);
            return _material;
        }
    }

    /// <summary>
    /// Loads the astronaut model and texture from <paramref name="content"/>, falling back cleanly to a plain capsule
    /// mesh if the assets are unavailable or malformed.
    /// </summary>
    public static AstronautVisualAssets Load(IContentSource? content)
    {
        var material = new StandardMaterial3D
        {
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest,
        };
        Mesh? mesh = null;
        ImageTexture? texture = null;
        bool loadedFromXnb = false;

        try
        {
            if (TryOpenXnb(content, TexturePath) is { } texFile)
            {
                var tex = XnbTexture.Read(texFile);
                using var image = Image.CreateFromData(tex.Width, tex.Height, false, Image.Format.Rgba8, tex.Rgba);
                texture = ImageTexture.CreateFromImage(image);
                material.AlbedoTexture = texture;
            }

            if (TryOpenXnb(content, ModelPath) is { } modelFile)
            {
                mesh = BuildMesh(XnbModel.Read(modelFile));
                loadedFromXnb = true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException)
        {
            GD.PushWarning($"Astronaut visual load failed: {ex.Message}");
        }

        if (mesh is null)
        {
            // Fallback when running without original content packs: astronaut-sized capsule (~1.2 m tall).
            mesh = new CapsuleMesh { Radius = 0.28f, Height = 1.2f };
        }

        if (material.AlbedoTexture is null)
            material.AlbedoColor = new Color(0.84f, 0.87f, 0.92f);

        return new AstronautVisualAssets(mesh, material, texture, loadedFromXnb);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_material is not null && GodotObject.IsInstanceValid(_material))
        {
            _material.AlbedoTexture = null;
            _material.Dispose();
        }
        _material = null;

        if (_texture is not null && GodotObject.IsInstanceValid(_texture))
            _texture.Dispose();
        _texture = null;

        if (_mesh is not null && GodotObject.IsInstanceValid(_mesh))
            _mesh.Dispose();
        _mesh = null;
    }

    static XnbFile? TryOpenXnb(IContentSource? content, string path)
    {
        if (content is null || !content.TryOpen(path, out var stream))
            return null;
        using (stream)
            return XnbFile.Read(stream);
    }

    /// <summary>
    /// Builds a Godot <see cref="ArrayMesh"/> from an <see cref="XnbModel"/>.
    /// <c>Models/astronaut_final.xnb</c> is already oriented with +Y up, -Z visor forward, +X right, and clockwise
    /// front-face winding matching Godot's coordinate system.
    /// </summary>
    static ArrayMesh BuildMesh(XnbModel model)
    {
        var mesh = new ArrayMesh();
        foreach (var part in model.Parts)
        {
            var positions = new Vector3[part.Positions.Length];
            var normals = new Vector3[part.Normals.Length];
            var uvs = new Vector2[part.Uvs.Length];
            for (int i = 0; i < positions.Length; i++)
                positions[i] = part.Positions[i].ToGodot();
            for (int i = 0; i < normals.Length; i++)
                normals[i] = part.Normals[i].ToGodot();
            for (int i = 0; i < uvs.Length; i++)
                uvs[i] = new Vector2(part.Uvs[i].X, part.Uvs[i].Y);

            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.Normal] = normals;
            arrays[(int)Mesh.ArrayType.TexUV] = uvs;
            arrays[(int)Mesh.ArrayType.Index] = part.Indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }

        return mesh;
    }
}

/// <summary>
/// In-world 3D visual representation of a remote multiplayer astronaut: renders the game's original astronaut model
/// oriented with the player's pose, displays a billboard <see cref="Label3D"/> name tag above the helmet within
/// readable range, shrinks/hides cleanly while dead, and releases all references in <see cref="_ExitTree"/>.
/// </summary>
public partial class RemotePlayerAvatar : Node3D
{
    /// <summary>Vertical offset above the astronaut body center (helmet top sits at +0.66 m).</summary>
    public const float NameTagHeight = 0.95f;

    /// <summary>Maximum distance in metres at which the floating name tag remains visible.</summary>
    public const float DefaultNameTagRange = 64f;

    /// <summary>Duration in seconds of the death shrink animation before hiding the mesh.</summary>
    public const float DeathShrinkSeconds = 0.25f;

    Node3D? _visualRoot;
    MeshInstance3D? _meshInstance;
    Label3D? _nameLabel;
    AstronautVisualAssets? _sharedAssets;
    AstronautVisualAssets? _ownedAssets;

    float _deathElapsed;
    bool _animatingDeath;

    /// <summary>Server-assigned player ID represented by this avatar (0 when unassigned).</summary>
    public int PlayerId { get; private set; }

    /// <summary>Current sanitized display name shown on the floating name tag.</summary>
    public string DisplayName { get; private set; } = string.Empty;

    /// <summary>Whether the remote player is currently dead (hidden/shrunk).</summary>
    public bool IsDead { get; private set; }

    /// <summary>
    /// Configures this avatar with caller-owned shared <see cref="AstronautVisualAssets"/> so all remote players in a
    /// world reuse one mesh and material without static resource caches.
    /// </summary>
    public void Setup(int playerId, string displayName, AstronautVisualAssets sharedAssets)
    {
        ArgumentNullException.ThrowIfNull(sharedAssets);
        PlayerId = playerId;
        ReleaseOwnedAssets();
        _sharedAssets = sharedAssets;
        EnsureNodesBuilt();
        ApplyVisualAssets();
        SetDisplayName(displayName);
        ApplyDeadVisualState(immediate: true);
    }

    /// <summary>
    /// Configures this avatar with its own <see cref="AstronautVisualAssets"/> loaded from <paramref name="content"/>
    /// (owned and disposed automatically in <see cref="_ExitTree"/>).
    /// </summary>
    public void Setup(int playerId, string displayName, IContentSource? content = null)
    {
        PlayerId = playerId;
        _sharedAssets = null;
        ReleaseOwnedAssets();
        _ownedAssets = AstronautVisualAssets.Load(content);
        EnsureNodesBuilt();
        ApplyVisualAssets();
        SetDisplayName(displayName);
        ApplyDeadVisualState(immediate: true);
    }

    /// <summary>Convenience overload for configuring display name and content source without an explicit player ID.</summary>
    public void Setup(string displayName, IContentSource? content = null) =>
        Setup(playerId: 0, displayName, content);

    /// <summary>Updates the floating billboard name tag above the astronaut's helmet.</summary>
    public void SetDisplayName(string name)
    {
        DisplayName = SanitizeDisplayName(name);
        EnsureNodesBuilt();
        if (_nameLabel is not null && GodotObject.IsInstanceValid(_nameLabel))
        {
            _nameLabel.Text = DisplayName;
            _nameLabel.Visible = !IsDead && DisplayName.Length > 0;
        }
    }

    /// <summary>Updates the avatar's world-space position and orientation, guarding against non-finite inputs.</summary>
    public void SetPose(Vector3 position, Quaternion orientation)
    {
        if (!IsFinite(position))
            return;

        Quaternion safeRot = NormalizeOrIdentity(orientation);
        var transform = new Transform3D(new Basis(safeRot), position);
        if (IsInsideTree())
            GlobalTransform = transform;
        else
            Transform = transform;
    }

    /// <summary>Updates the avatar's world-space pose directly from <see cref="System.Numerics"/> simulation types.</summary>
    public void SetPose(Num.Vector3 position, Num.Quaternion orientation) =>
        SetPose(position.ToGodot(), orientation.ToGodot());

    /// <summary>
    /// Marks the remote player as dead or alive. When dead, the name tag hides immediately and the astronaut mesh
    /// shrinks cleanly to zero and hides (or hides immediately when <paramref name="immediate"/> is true or off-tree).
    /// </summary>
    public void SetDead(bool dead, bool immediate = false)
    {
        bool changed = IsDead != dead;
        IsDead = dead;
        EnsureNodesBuilt();

        if (!dead)
        {
            _animatingDeath = false;
            _deathElapsed = 0f;
            SetProcess(false);
            ApplyDeadVisualState(immediate: true);
            return;
        }

        if (immediate || !IsInsideTree() || (!changed && !_animatingDeath))
        {
            _animatingDeath = false;
            _deathElapsed = DeathShrinkSeconds;
            SetProcess(false);
            ApplyDeadVisualState(immediate: true);
            return;
        }

        if (_nameLabel is not null && GodotObject.IsInstanceValid(_nameLabel))
            _nameLabel.Visible = false;

        _deathElapsed = 0f;
        _animatingDeath = true;
        SetProcess(true);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        EnsureNodesBuilt();
        if (_sharedAssets is null && _ownedAssets is null)
            _ownedAssets = AstronautVisualAssets.Load(content: null);
        ApplyVisualAssets();
        ApplyDeadVisualState(immediate: !_animatingDeath);
        SetProcess(_animatingDeath);
    }

    public override void _Process(double delta)
    {
        if (!_animatingDeath)
        {
            SetProcess(false);
            return;
        }

        _deathElapsed += (float)Math.Max(0.0, delta);
        float t = Math.Clamp(_deathElapsed / DeathShrinkSeconds, 0f, 1f);
        float scale = 1f - t;

        if (_visualRoot is not null && GodotObject.IsInstanceValid(_visualRoot))
        {
            if (scale <= 0.001f)
            {
                _visualRoot.Scale = Vector3.Zero;
                _visualRoot.Visible = false;
            }
            else
            {
                _visualRoot.Scale = new Vector3(scale, scale, scale);
                _visualRoot.Visible = true;
            }
        }

        if (t >= 1f)
        {
            _animatingDeath = false;
            SetProcess(false);
        }
    }

    /// <summary>
    /// Unbinds mesh and material references immediately so a caller disposing shared <see cref="AstronautVisualAssets"/>
    /// never races with deferred <see cref="Node.QueueFree"/> teardown.
    /// </summary>
    public void DetachVisualAssets()
    {
        if (_meshInstance is not null && GodotObject.IsInstanceValid(_meshInstance))
        {
            _meshInstance.Mesh = null;
            _meshInstance.MaterialOverride = null;
        }

        _sharedAssets = null;
        ReleaseOwnedAssets();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _sharedAssets = null;
            ReleaseOwnedAssets();
        }
        base._Notification(what);
    }

    public override void _ExitTree()
    {
        _animatingDeath = false;
        SetProcess(false);

        if (_meshInstance is not null && GodotObject.IsInstanceValid(_meshInstance))
        {
            _meshInstance.Mesh = null;
            _meshInstance.MaterialOverride = null;
        }

        if (_nameLabel is not null && GodotObject.IsInstanceValid(_nameLabel))
        {
            _nameLabel.Text = string.Empty;
            _nameLabel.Font = null;
        }

        _sharedAssets = null;
        ReleaseOwnedAssets();
        base._ExitTree();
    }

    void EnsureNodesBuilt()
    {
        if (_visualRoot is null || !GodotObject.IsInstanceValid(_visualRoot))
        {
            _visualRoot = new Node3D { Name = "VisualRoot" };
            AddChild(_visualRoot);
        }

        if (_meshInstance is null || !GodotObject.IsInstanceValid(_meshInstance))
        {
            _meshInstance = new MeshInstance3D { Name = "AstronautMesh" };
            _visualRoot.AddChild(_meshInstance);
        }

        if (_nameLabel is null || !GodotObject.IsInstanceValid(_nameLabel))
        {
            _nameLabel = new Label3D
            {
                Name = "NameTag",
                Position = new Vector3(0f, NameTagHeight, 0f),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = 0.005f,
                FontSize = 36,
                OutlineSize = 8,
                Modulate = Colors.White,
                OutlineModulate = new Color(0f, 0f, 0f, 0.9f),
                Shaded = false,
                DoubleSided = true,
                NoDepthTest = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
                VisibilityRangeEnd = DefaultNameTagRange,
                VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Disabled,
                Text = DisplayName,
                Visible = !IsDead && DisplayName.Length > 0,
            };
            AddChild(_nameLabel);
        }
    }

    void ApplyVisualAssets()
    {
        if (_meshInstance is null || !GodotObject.IsInstanceValid(_meshInstance))
            return;

        var assets = _sharedAssets ?? _ownedAssets;
        if (assets is null || assets.IsDisposed)
        {
            _meshInstance.Mesh = null;
            _meshInstance.MaterialOverride = null;
            return;
        }

        _meshInstance.Mesh = assets.Mesh;
        _meshInstance.MaterialOverride = assets.Material;
    }

    void ApplyDeadVisualState(bool immediate)
    {
        if (_nameLabel is not null && GodotObject.IsInstanceValid(_nameLabel))
            _nameLabel.Visible = !IsDead && DisplayName.Length > 0;

        if (_visualRoot is not null && GodotObject.IsInstanceValid(_visualRoot))
        {
            if (IsDead && immediate)
            {
                _visualRoot.Scale = Vector3.Zero;
                _visualRoot.Visible = false;
            }
            else if (!IsDead)
            {
                _visualRoot.Scale = Vector3.One;
                _visualRoot.Visible = true;
            }
        }
    }

    void ReleaseOwnedAssets()
    {
        if (_ownedAssets is null) return;
        _ownedAssets.Dispose();
        _ownedAssets = null;
    }

    static string SanitizeDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(raw.Length, NetProtocol.MaxPlayerNameLength));
        foreach (char c in raw.Trim())
        {
            if (char.IsControl(c))
                continue;
            sb.Append(c);
            if (sb.Length >= NetProtocol.MaxPlayerNameLength)
                break;
        }

        return sb.ToString().Trim();
    }

    static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
            return Quaternion.Identity;
        float lenSq = q.LengthSquared();
        if (!float.IsFinite(lenSq) || lenSq < 1e-8f)
            return Quaternion.Identity;
        return q.Normalized();
    }
}
