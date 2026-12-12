// Ours: client-side movement prediction reconciliation buffer and cl_interp-driven remote player interpolator (Godot-free).

using System.Numerics;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>Single client-predicted movement sample retained until acknowledged by the server.</summary>
public readonly record struct PredictedInputSample(
    uint Sequence,
    double TimestampSeconds,
    Vector3 Position,
    Quaternion LookOrientation,
    Vector3 Velocity,
    PlayerNetFlags Flags,
    int BoardedShipId);

/// <summary>Outcome of reconciling local client prediction against an authoritative server state.</summary>
public readonly record struct PredictionReconcileResult(
    bool Corrected,
    bool Snapped,
    float ErrorDistance,
    Vector3 ResolvedPosition,
    Quaternion ResolvedLookOrientation,
    Vector3 ResolvedVelocity,
    int BoardedShipId,
    int ReplayedInputCount);

/// <summary>
/// Buffers client-predicted <see cref="PlayerInputMessage"/> entries and reconciles local player state
/// when authoritative <see cref="PlayerNetState"/> updates arrive from the server.
/// </summary>
public sealed class ClientPredictionBuffer
{
    readonly List<PredictedInputSample> _pending = new();
    uint _nextSequence = 1;

    public ClientPredictionBuffer(
        float positionErrorThreshold = 0.15f,
        float snapThreshold = 4.0f,
        float smoothCorrectionFactor = 0.35f,
        int maxBufferedInputs = 128)
    {
        PositionErrorThreshold = Math.Max(0f, positionErrorThreshold);
        SnapThreshold = Math.Max(PositionErrorThreshold, snapThreshold);
        SmoothCorrectionFactor = Math.Clamp(smoothCorrectionFactor, 0.05f, 1.0f);
        MaxBufferedInputs = Math.Clamp(maxBufferedInputs, 8, 1024);
    }

    /// <summary>Minimum position error (metres) before a server correction is applied.</summary>
    public float PositionErrorThreshold { get; set; }

    /// <summary>Position error (metres) at or above which the client snaps immediately instead of smoothing.</summary>
    public float SnapThreshold { get; set; }

    /// <summary>Blend factor (0..1) applied for moderate server corrections below <see cref="SnapThreshold"/>.</summary>
    public float SmoothCorrectionFactor { get; set; }

    /// <summary>Maximum number of unacknowledged input samples kept in memory.</summary>
    public int MaxBufferedInputs { get; }

    public uint NextSequence => _nextSequence;

    public int BufferedCount => _pending.Count;

    /// <summary>Records a local predicted input sample and returns the corresponding wire message to send.</summary>
    public PlayerInputMessage RecordLocalInput(
        double timestampSeconds,
        Vector3 position,
        Quaternion lookOrientation,
        Vector3 velocity,
        PlayerNetFlags flags,
        int boardedShipId = 0)
    {
        Vector3 safePos = VectorMath.FiniteOrZero(position);
        Vector3 safeVel = VectorMath.FiniteOrZero(velocity);
        Quaternion safeLook = NormalizeOrIdentity(lookOrientation);
        double safeTime = double.IsFinite(timestampSeconds) ? timestampSeconds : 0.0;
        int safeShip = Math.Max(0, boardedShipId);

        uint seq = _nextSequence++;
        if (_nextSequence == 0) _nextSequence = 1;

        if (_pending.Count >= MaxBufferedInputs)
            _pending.RemoveAt(0);

        _pending.Add(new PredictedInputSample(seq, safeTime, safePos, safeLook, safeVel, flags, safeShip));
        return new PlayerInputMessage(seq, safePos, safeLook, safeVel, flags, safeShip);
    }

    /// <summary>
    /// Reconciles local predicted pose against <paramref name="authoritativeState"/>.
    /// Discards acknowledged inputs (&lt;= <c>LastAckedSeq</c>). When <paramref name="replayStep"/> is supplied,
    /// replays all remaining unacknowledged inputs from the authoritative pose; otherwise applies the authoritative
    /// correction delta smoothly (or snaps on large errors, ship changes, or death).
    /// </summary>
    public PredictionReconcileResult Reconcile(
        PlayerNetState authoritativeState,
        Vector3 currentPredictedPosition,
        Quaternion currentPredictedLook,
        Vector3 currentPredictedVelocity,
        Func<Vector3, Vector3, PredictedInputSample, (Vector3 Position, Vector3 Velocity)>? replayStep = null)
    {
        Vector3 safePredPos = VectorMath.FiniteOrZero(currentPredictedPosition);
        Vector3 safePredVel = VectorMath.FiniteOrZero(currentPredictedVelocity);
        Quaternion safePredLook = NormalizeOrIdentity(currentPredictedLook);

        Vector3 authPos = VectorMath.FiniteOrZero(authoritativeState.Position);
        Vector3 authVel = VectorMath.FiniteOrZero(authoritativeState.Velocity);
        Quaternion authLook = NormalizeOrIdentity(authoritativeState.LookOrientation);

        PredictedInputSample? ackedSample = null;
        int removeCount = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Sequence <= authoritativeState.LastAckedSeq)
            {
                ackedSample = _pending[i];
                removeCount = i + 1;
            }
            else
            {
                break;
            }
        }

        if (removeCount > 0)
            _pending.RemoveRange(0, removeCount);

        bool forceSnap =
            authoritativeState.Flags.HasFlag(PlayerNetFlags.Dead) ||
            (ackedSample is { } ack && ack.BoardedShipId != authoritativeState.BoardedShipId);

        // Compute target pose either by replaying unacked inputs or by shifting current pose by acked error.
        Vector3 targetPos;
        Vector3 targetVel;
        float error;
        int replayed = 0;

        if (replayStep is not null)
        {
            Vector3 simPos = authPos;
            Vector3 simVel = authVel;
            for (int i = 0; i < _pending.Count; i++)
            {
                var (nextPos, nextVel) = replayStep(simPos, simVel, _pending[i]);
                simPos = VectorMath.FiniteOrZero(nextPos);
                simVel = VectorMath.FiniteOrZero(nextVel);
                replayed++;
            }

            targetPos = simPos;
            targetVel = simVel;
            error = Vector3.Distance(safePredPos, targetPos);
        }
        else if (ackedSample is { } acked && !forceSnap)
        {
            Vector3 delta = authPos - acked.Position;
            error = delta.Length();
            targetPos = safePredPos + delta;
            targetVel = _pending.Count == 0 ? authVel : safePredVel + (authVel - acked.Velocity);
        }
        else
        {
            targetPos = authPos;
            targetVel = authVel;
            error = Vector3.Distance(safePredPos, targetPos);
        }

        if (!forceSnap && error <= PositionErrorThreshold)
        {
            return new PredictionReconcileResult(
                Corrected: false,
                Snapped: false,
                ErrorDistance: error,
                ResolvedPosition: safePredPos,
                ResolvedLookOrientation: safePredLook,
                ResolvedVelocity: safePredVel,
                BoardedShipId: authoritativeState.BoardedShipId,
                ReplayedInputCount: replayed);
        }

        bool snap = forceSnap || error >= SnapThreshold || replayStep is not null;
        Vector3 resolvedPos = snap
            ? targetPos
            : Vector3.Lerp(safePredPos, targetPos, SmoothCorrectionFactor);
        Vector3 resolvedVel = snap
            ? targetVel
            : Vector3.Lerp(safePredVel, targetVel, SmoothCorrectionFactor);

        if (forceSnap)
            _pending.Clear();

        return new PredictionReconcileResult(
            Corrected: true,
            Snapped: snap,
            ErrorDistance: error,
            ResolvedPosition: VectorMath.FiniteOrZero(resolvedPos),
            ResolvedLookOrientation: forceSnap ? authLook : safePredLook,
            ResolvedVelocity: VectorMath.FiniteOrZero(resolvedVel),
            BoardedShipId: authoritativeState.BoardedShipId,
            ReplayedInputCount: replayed);
    }

    public void Clear() => _pending.Clear();

    internal static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
            return Quaternion.Identity;
        float lenSq = q.LengthSquared();
        if (!float.IsFinite(lenSq) || lenSq < 1e-8f)
            return Quaternion.Identity;
        return Quaternion.Normalize(q);
    }
}

/// <summary>Interpolated remote astronaut pose sampled by <see cref="RemotePlayerInterpolator"/>.</summary>
public readonly record struct RemotePlayerPose(
    int PlayerId,
    Vector3 Position,
    Quaternion LookOrientation,
    Vector3 Velocity,
    float Health,
    float Power,
    PlayerNetFlags Flags,
    int BoardedShipId);

/// <summary>
/// Buffers timestamped <see cref="PlayerNetState"/> snapshots per remote player and samples smooth poses
/// delayed by <see cref="InterpolationDelaySeconds"/> (<c>cl_interp</c>), with bounded extrapolation and
/// NaN-proof guards so remote astronauts never jitter or explode on packet loss.
/// </summary>
public sealed class RemotePlayerInterpolator
{
    const int MaxSnapshotsPerPlayer = 32;
    const float TeleportSnapDistance = 50.0f;

    readonly record struct SnapshotEntry(
        double TimeSeconds,
        Vector3 Position,
        Quaternion LookOrientation,
        Vector3 Velocity,
        float Health,
        float Power,
        PlayerNetFlags Flags,
        int BoardedShipId);

    readonly Dictionary<int, List<SnapshotEntry>> _buffers = new();

    double _interpolationDelaySeconds;
    double _maxExtrapolationSeconds;

    public RemotePlayerInterpolator(double interpolationDelaySeconds = 0.1, double maxExtrapolationSeconds = 0.25)
    {
        InterpolationDelaySeconds = interpolationDelaySeconds;
        MaxExtrapolationSeconds = maxExtrapolationSeconds;
    }

    /// <summary>Interpolation delay in seconds (driven by <c>cl_interp</c>, clamped to 0..0.5 s).</summary>
    public double InterpolationDelaySeconds
    {
        get => _interpolationDelaySeconds;
        set => _interpolationDelaySeconds = double.IsFinite(value) ? Math.Clamp(value, 0.0, 0.5) : 0.1;
    }

    /// <summary>Maximum dead-reckoning extrapolation window when updates stall (clamped to 0..1.0 s).</summary>
    public double MaxExtrapolationSeconds
    {
        get => _maxExtrapolationSeconds;
        set => _maxExtrapolationSeconds = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.25;
    }

    public int TrackedPlayerCount => _buffers.Count;

    /// <summary>Appends a timestamped snapshot for <c>state.PlayerId</c>, ignoring stale or non-finite samples.</summary>
    public void PushSnapshot(double receivedTimeSeconds, PlayerNetState state)
    {
        if (state.PlayerId <= 0 || !double.IsFinite(receivedTimeSeconds))
            return;
        if (!VectorMath.IsFinite(state.Position) || !VectorMath.IsFinite(state.Velocity))
            return;

        Quaternion safeLook = ClientPredictionBuffer.NormalizeOrIdentity(state.LookOrientation);
        float safeHealth = float.IsFinite(state.Health) ? MathF.Max(0f, state.Health) : 0f;
        float safePower = float.IsFinite(state.Power) ? MathF.Max(0f, state.Power) : 0f;

        var entry = new SnapshotEntry(
            receivedTimeSeconds,
            state.Position,
            safeLook,
            state.Velocity,
            safeHealth,
            safePower,
            state.Flags,
            Math.Max(0, state.BoardedShipId));

        if (!_buffers.TryGetValue(state.PlayerId, out var list))
        {
            list = new List<SnapshotEntry>(8);
            _buffers[state.PlayerId] = list;
        }

        if (list.Count > 0)
        {
            var last = list[^1];
            if (receivedTimeSeconds < last.TimeSeconds)
                return; // ignore out-of-order stale unreliable snapshot
            if (Math.Abs(receivedTimeSeconds - last.TimeSeconds) < 1e-9)
            {
                list[^1] = entry;
                return;
            }
        }

        list.Add(entry);
        if (list.Count > MaxSnapshotsPerPlayer)
            list.RemoveAt(0);
    }

    /// <summary>Samples the interpolated (or boundedly extrapolated) pose of <paramref name="playerId"/> at <paramref name="nowSeconds"/>.</summary>
    public bool TrySample(int playerId, double nowSeconds, out RemotePlayerPose pose)
    {
        pose = default;
        if (!double.IsFinite(nowSeconds) || !_buffers.TryGetValue(playerId, out var list) || list.Count == 0)
            return false;

        double renderTime = nowSeconds - _interpolationDelaySeconds;

        // Before or at oldest snapshot
        if (list.Count == 1 || renderTime <= list[0].TimeSeconds)
        {
            var first = list[0];
            pose = new RemotePlayerPose(
                playerId, first.Position, first.LookOrientation, first.Velocity,
                first.Health, first.Power, first.Flags, first.BoardedShipId);
            return true;
        }

        // After newest snapshot -> bounded linear extrapolation
        var newest = list[^1];
        if (renderTime >= newest.TimeSeconds)
        {
            double extraDt = Math.Clamp(renderTime - newest.TimeSeconds, 0.0, _maxExtrapolationSeconds);
            Vector3 extrapPos = newest.Flags.HasFlag(PlayerNetFlags.Dead) || extraDt <= 0.0
                ? newest.Position
                : newest.Position + newest.Velocity * (float)extraDt;

            if (!VectorMath.IsFinite(extrapPos))
                extrapPos = newest.Position;

            pose = new RemotePlayerPose(
                playerId, extrapPos, newest.LookOrientation, newest.Velocity,
                newest.Health, newest.Power, newest.Flags, newest.BoardedShipId);
            return true;
        }

        // Bracket [a, b] enclosing renderTime
        for (int i = 0; i < list.Count - 1; i++)
        {
            var a = list[i];
            var b = list[i + 1];
            if (renderTime >= a.TimeSeconds && renderTime <= b.TimeSeconds)
            {
                // Snap across ship coordinate space changes, death transitions, or large teleports
                bool snap =
                    a.BoardedShipId != b.BoardedShipId ||
                    a.Flags.HasFlag(PlayerNetFlags.Dead) != b.Flags.HasFlag(PlayerNetFlags.Dead) ||
                    Vector3.DistanceSquared(a.Position, b.Position) > TeleportSnapDistance * TeleportSnapDistance;

                if (snap)
                {
                    pose = new RemotePlayerPose(
                        playerId, b.Position, b.LookOrientation, b.Velocity,
                        b.Health, b.Power, b.Flags, b.BoardedShipId);
                    return true;
                }

                double span = b.TimeSeconds - a.TimeSeconds;
                float t = span > 1e-9 ? (float)Math.Clamp((renderTime - a.TimeSeconds) / span, 0.0, 1.0) : 1f;

                Vector3 pos = Vector3.Lerp(a.Position, b.Position, t);
                Quaternion rot = ClientPredictionBuffer.NormalizeOrIdentity(Quaternion.Slerp(a.LookOrientation, b.LookOrientation, t));
                Vector3 vel = Vector3.Lerp(a.Velocity, b.Velocity, t);

                pose = new RemotePlayerPose(
                    playerId,
                    VectorMath.IsFinite(pos) ? pos : b.Position,
                    rot,
                    VectorMath.IsFinite(vel) ? vel : b.Velocity,
                    b.Health,
                    b.Power,
                    b.Flags,
                    b.BoardedShipId);
                return true;
            }
        }

        pose = new RemotePlayerPose(
            playerId, newest.Position, newest.LookOrientation, newest.Velocity,
            newest.Health, newest.Power, newest.Flags, newest.BoardedShipId);
        return true;
    }

    public void RemovePlayer(int playerId) => _buffers.Remove(playerId);

    public void Clear() => _buffers.Clear();
}
