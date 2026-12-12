using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class TimedRunPolicyTests
{
    [Fact]
    public void InteractiveRun_WithNoTimedFlags_DoesNotTickOrQuit()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: null);

        Assert.False(policy.ImmediateSaveAndQuit);
        Assert.False(policy.ShouldTick);
        Assert.False(policy.ShouldSave);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldRecord);
        Assert.False(policy.ShouldQuit);
        Assert.False(policy.ShouldLockInput);
        Assert.False(policy.IsDue(10_000, 1000.0));
    }

    [Fact]
    public void StandaloneSeconds_TicksAndQuitsWithoutSavingOrScreenshotting()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: 1.5f, screenshotPath: null, quitAfterSave: false, recordDir: null);

        Assert.False(policy.ImmediateSaveAndQuit);
        Assert.True(policy.ShouldTick);
        Assert.False(policy.ShouldSave);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldRecord);
        Assert.True(policy.ShouldQuit);
        Assert.Equal(1.5, policy.TargetSeconds);
        Assert.False(policy.IsDue(500, 1.49));
        Assert.True(policy.IsDue(10, 1.5));
    }

    [Fact]
    public void StandaloneFrames_TicksAndQuitsAtTargetFrame()
    {
        var policy = TimedRunPolicy.From(frames: 60, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: null);

        Assert.False(policy.ImmediateSaveAndQuit);
        Assert.True(policy.ShouldTick);
        Assert.False(policy.ShouldSave);
        Assert.False(policy.ShouldScreenshot);
        Assert.True(policy.ShouldQuit);
        Assert.Equal(60, policy.TargetFrames);
        Assert.Equal(15, policy.MeasureFromFrame);
        Assert.False(policy.IsDue(59, 99.0));
        Assert.True(policy.IsDue(60, 0.1));
    }

    [Fact]
    public void StandaloneSecondsWithRecord_TicksRecordsAndQuitsWithoutScreenshot()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: 3f, screenshotPath: null, quitAfterSave: false, recordDir: "/tmp/frames");

        Assert.True(policy.ShouldTick);
        Assert.True(policy.ShouldRecord);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldSave);
        Assert.True(policy.ShouldQuit);
    }

    [Fact]
    public void StandaloneRecordOnly_UsesDefaultFramesAndQuits()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: "/tmp/frames");

        Assert.True(policy.ShouldTick);
        Assert.True(policy.ShouldRecord);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldSave);
        Assert.True(policy.ShouldQuit);
        Assert.Equal(TimedRunPolicy.DefaultScreenshotFrame, policy.TargetFrames);
        Assert.False(policy.IsDue(239, 10.0));
        Assert.True(policy.IsDue(240, 10.0));
    }

    [Fact]
    public void QuitAfterSaveWithoutDuration_SavesImmediatelyAndDoesNotTick()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: true, recordDir: null);

        Assert.True(policy.ImmediateSaveAndQuit);
        Assert.False(policy.ShouldTick);
        Assert.False(policy.ShouldSave);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldQuit);
    }

    [Fact]
    public void QuitAfterSaveWithSeconds_TicksThenSavesAndQuits()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: 0.5f, screenshotPath: null, quitAfterSave: true, recordDir: null);

        Assert.False(policy.ImmediateSaveAndQuit);
        Assert.True(policy.ShouldTick);
        Assert.True(policy.ShouldSave);
        Assert.False(policy.ShouldScreenshot);
        Assert.True(policy.ShouldQuit);
    }

    [Fact]
    public void ScreenshotOnly_UsesDefaultFramesAndScreenshotting()
    {
        var policy = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: "shot.png", quitAfterSave: false, recordDir: null);

        Assert.False(policy.ImmediateSaveAndQuit);
        Assert.True(policy.ShouldTick);
        Assert.False(policy.ShouldSave);
        Assert.True(policy.ShouldScreenshot);
        Assert.True(policy.ShouldQuit);
        Assert.True(policy.ShouldLockInput);
        Assert.Equal(TimedRunPolicy.DefaultScreenshotFrame, policy.TargetFrames);
    }

    [Fact]
    public void SecondsWinsOverFrames_AndShortFrameRunClampsMeasureFromAtLeastOne()
    {
        var both = TimedRunPolicy.From(frames: 5, seconds: 2f, screenshotPath: null, quitAfterSave: false, recordDir: null);
        Assert.False(both.IsDue(100, 1.0));
        Assert.True(both.IsDue(1, 2.0));

        var tiny = TimedRunPolicy.From(frames: 2, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: null);
        Assert.Equal(1, tiny.MeasureFromFrame);
    }

    [Fact]
    public void NonPositiveOrNonFiniteDuration_IsIgnored()
    {
        var policy = TimedRunPolicy.From(frames: 0, seconds: float.NaN, screenshotPath: "   ", quitAfterSave: false, recordDir: "");

        Assert.False(policy.ShouldTick);
        Assert.False(policy.ShouldScreenshot);
        Assert.False(policy.ShouldRecord);
    }
}
