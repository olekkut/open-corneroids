using OpenCorneroids.Simulation.Player;

namespace OpenCorneroids.Simulation.Tests.Player;

public sealed class HoldScriptPlayerTests
{
    [Fact]
    public void Enqueue_KeepsPrimaryAndKnownActionsAndReportsUnknownOnes()
    {
        var player = new HoldScriptPlayer();
        var unknown = new List<string>();

        player.Enqueue(
            [(["move_forward", HoldScriptPlayer.PrimaryAction, "bogus_action"], 1.0f)],
            isKnownAction: a => a == "move_forward",
            onUnknownAction: unknown.Add);

        Assert.True(player.HasPending);
        Assert.True(player.IsHeld("move_forward"));
        Assert.True(player.IsHeld(HoldScriptPlayer.PrimaryAction));
        Assert.False(player.IsHeld("bogus_action"));
        Assert.Equal(["bogus_action"], unknown);
    }

    [Fact]
    public void TryAdvance_HoldsUntilDurationAndCarriesOverElapsedTime()
    {
        var player = new HoldScriptPlayer();
        player.Enqueue(
            [
                (["move_forward"], 1.0f),
                (["move_back"], 0.5f),
            ],
            isKnownAction: _ => true);

        Assert.False(player.TryAdvance(0.6f, out _));
        Assert.True(player.IsHeld("move_forward"));

        // Total 1.2s completes the 1.0s step with 0.2s left over for the 0.5s step.
        Assert.True(player.TryAdvance(0.6f, out var first));
        Assert.Equal(1.0f, first.Seconds);
        Assert.Contains("move_forward", first.Actions);
        Assert.False(first.PrimaryReleased);
        Assert.True(player.IsHeld("move_back"));

        // 0.2s carried over + 0.3s reaches 0.5s.
        Assert.True(player.TryAdvance(0.3f, out var second));
        Assert.Equal(0.5f, second.Seconds);
        Assert.Contains("move_back", second.Actions);
        Assert.False(player.HasPending);
        Assert.False(player.TryAdvance(1.0f, out _));
    }

    [Fact]
    public void TryAdvance_ReportsPrimaryReleasedOnlyWhenNextStepDoesNotHoldPrimary()
    {
        var player = new HoldScriptPlayer();
        player.Enqueue(
            [
                ([HoldScriptPlayer.PrimaryAction, "move_forward"], 0.5f),
                ([HoldScriptPlayer.PrimaryAction], 0.5f),
                (["move_back"], 0.5f),
            ],
            isKnownAction: _ => true);

        Assert.True(player.TryAdvance(0.5f, out var step1));
        Assert.False(step1.PrimaryReleased);

        Assert.True(player.TryAdvance(0.5f, out var step2));
        Assert.True(step2.PrimaryReleased);

        Assert.True(player.TryAdvance(0.5f, out var step3));
        Assert.False(step3.PrimaryReleased);
    }
}
