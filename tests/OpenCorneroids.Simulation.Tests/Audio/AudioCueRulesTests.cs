// Ours: unit tests for pure audio cue trigger rules (doors, thrusters, low-health heartbeat).

using OpenCorneroids.Simulation.Audio;
using OpenCorneroids.Simulation.Shapes;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.Audio;

public sealed class AudioCueRulesTests
{
    [Fact]
    public void DoorMoveRules_TriggerOnEndpointStartAndMidTravelToggleWithoutDoubleTriggering()
    {
        var closed = DoorState.Closed;
        var openingStart = new DoorState(0.05f, Opening: true, HeldOpenMs: 0f);
        var midOpen = new DoorState(0.50f, Opening: true, HeldOpenMs: 0f);
        var midOpenNext = new DoorState(0.55f, Opening: true, HeldOpenMs: 0f);
        var fullOpen = new DoorState(1.0f, Opening: true, HeldOpenMs: 2000f);
        var closingStart = new DoorState(0.95f, Opening: false, HeldOpenMs: 0f);

        // Endpoint transitions fire on StepDoors, not on ToggleDoor.
        Assert.False(AudioCueRules.ShouldPlayDoorMoveOnToggle(closed));
        Assert.False(AudioCueRules.ShouldPlayDoorMoveOnToggle(fullOpen));
        Assert.True(AudioCueRules.ShouldPlayDoorMoveOnStep(closed, openingStart));
        Assert.True(AudioCueRules.ShouldPlayDoorMoveOnStep(fullOpen, closingStart));

        // Steady mid-travel step does not re-trigger; mid-travel toggle does.
        Assert.False(AudioCueRules.ShouldPlayDoorMoveOnStep(midOpen, midOpenNext));
        Assert.True(AudioCueRules.ShouldPlayDoorMoveOnToggle(midOpen));

        // Idle resting frames do not trigger.
        Assert.False(AudioCueRules.ShouldPlayDoorMoveOnStep(closed, closed));
        Assert.False(AudioCueRules.ShouldPlayDoorMoveOnStep(fullOpen, fullOpen));
    }

    [Fact]
    public void ThrusterRules_RespectPowerAvailabilityAndDeterministicOffsets()
    {
        Assert.Equal(0f, AudioCueRules.EffectiveThrusterThrottle(1f, lit: true, availability: 0f));
        Assert.Equal(0f, AudioCueRules.EffectiveThrusterThrottle(0f, lit: false, availability: 1f));
        Assert.Equal(AudioCueRules.ThrusterLitResidualThrottle, AudioCueRules.EffectiveThrusterThrottle(0f, lit: true, availability: 1f), 5);
        Assert.Equal(0.75f, AudioCueRules.EffectiveThrusterThrottle(0.75f, lit: true, availability: 1f), 5);

        float offset1 = AudioCueRules.ThrusterLoopPhaseOffset(1, 1.0f);
        float offset2 = AudioCueRules.ThrusterLoopPhaseOffset(2, 1.0f);
        Assert.InRange(offset1, 0f, 1.0f);
        Assert.InRange(offset2, 0f, 1.0f);
        Assert.NotEqual(offset1, offset2);

        float detune1 = AudioCueRules.ThrusterPitchDetune(1);
        float detune2 = AudioCueRules.ThrusterPitchDetune(2);
        Assert.InRange(detune1, 0.98f, 1.02f);
        Assert.InRange(detune2, 0.98f, 1.02f);
        Assert.NotEqual(detune1, detune2);
    }

    [Fact]
    public void HeartbeatTimer_TriggersAtLowHealthAcceleratesNearDeathAndStopsWhenHealedOrDead()
    {
        var timer = new HeartbeatTimer();

        // Healthy (80 / 100): never triggers.
        Assert.False(timer.Step(1.5, alive: true, vulnerable: true, health: 80, maxHealth: 100));
        Assert.False(float.IsFinite(AudioCueRules.HeartbeatIntervalSeconds(80, 100)));

        // Drops to 25 / 100: fires immediately upon entering low health.
        Assert.True(timer.Step(0.016, alive: true, vulnerable: true, health: 25, maxHealth: 100));
        Assert.False(timer.Step(0.5, alive: true, vulnerable: true, health: 25, maxHealth: 100));
        Assert.True(timer.Step(0.6, alive: true, vulnerable: true, health: 25, maxHealth: 100));

        // Lower health beats slightly faster than threshold health.
        float atThreshold = AudioCueRules.HeartbeatIntervalSeconds(30, 100);
        float nearDeath = AudioCueRules.HeartbeatIntervalSeconds(5, 100);
        Assert.InRange(atThreshold, 0.95f, 1.10f);
        Assert.InRange(nearDeath, 0.70f, 0.85f);
        Assert.True(nearDeath < atThreshold);

        // Healed or dead resets timer cleanly.
        Assert.False(timer.Step(1.0, alive: true, vulnerable: true, health: 60, maxHealth: 100));
        Assert.False(timer.Step(1.0, alive: false, vulnerable: true, health: 10, maxHealth: 100));
        Assert.False(timer.Step(1.0, alive: true, vulnerable: false, health: 10, maxHealth: 100));
    }
}
