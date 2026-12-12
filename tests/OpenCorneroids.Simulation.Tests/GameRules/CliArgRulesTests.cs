using OpenCorneroids.Simulation.GameRules;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class CliArgRulesTests
{
    [Theory]
    [InlineData("--record", "")]
    [InlineData("--record", "   ")]
    [InlineData("--screenshot", "")]
    [InlineData("--byoa-dir", "")]
    [InlineData("--load", "")]
    [InlineData("--load", null)]
    public void TryRequireValue_EmptyOrWhitespace_RejectedWithWarning(string flag, string? raw)
    {
        bool ok = CliArgRules.TryRequireValue(flag, raw, out var value, out var warning);

        Assert.False(ok);
        Assert.Equal("", value);
        Assert.NotNull(warning);
        Assert.Contains(flag, warning);
    }

    [Theory]
    [InlineData("--record", "/tmp/frames")]
    [InlineData("--screenshot", "shot.png")]
    [InlineData("--byoa-dir", "./packs")]
    [InlineData("--load", "Asteroid 1")]
    public void TryRequireValue_NonEmpty_AcceptedWithoutWarning(string flag, string raw)
    {
        bool ok = CliArgRules.TryRequireValue(flag, raw, out var value, out var warning);

        Assert.True(ok);
        Assert.Equal(raw, value);
        Assert.Null(warning);
    }

    [Fact]
    public void PlanStartupSave_NewWorldWithoutQuitAfterSave_SavesWhenAsyncLoadCompletes()
    {
        var interactive = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: null);
        var plan = CliArgRules.PlanStartupSave(hasNewWorld: true, interactive);

        Assert.False(plan.ImmediateSaveAndQuit);
        Assert.True(plan.SaveWhenAsyncNewWorldReady);
        Assert.False(plan.DeferredSaveAndQuit);
    }

    [Fact]
    public void PlanStartupSave_NewWorldWithScreenshotOrSecondsWithoutQuitAfterSave_SavesWhenAsyncLoadCompletes()
    {
        var withScreenshot = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: "out.png", quitAfterSave: false, recordDir: null);
        var planShot = CliArgRules.PlanStartupSave(hasNewWorld: true, withScreenshot);
        Assert.False(planShot.ImmediateSaveAndQuit);
        Assert.True(planShot.SaveWhenAsyncNewWorldReady);
        Assert.False(planShot.DeferredSaveAndQuit);

        var withSeconds = TimedRunPolicy.From(frames: null, seconds: 0.5f, screenshotPath: null, quitAfterSave: false, recordDir: null);
        var planSec = CliArgRules.PlanStartupSave(hasNewWorld: true, withSeconds);
        Assert.False(planSec.ImmediateSaveAndQuit);
        Assert.True(planSec.SaveWhenAsyncNewWorldReady);
        Assert.False(planSec.DeferredSaveAndQuit);
    }

    [Fact]
    public void PlanStartupSave_NewWorldWithQuitAfterSave_UsesImmediateOrDeferredSave()
    {
        var untimed = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: true, recordDir: null);
        var planUntimed = CliArgRules.PlanStartupSave(hasNewWorld: true, untimed);
        Assert.True(planUntimed.ImmediateSaveAndQuit);
        Assert.False(planUntimed.SaveWhenAsyncNewWorldReady);
        Assert.False(planUntimed.DeferredSaveAndQuit);

        var timed = TimedRunPolicy.From(frames: null, seconds: 1f, screenshotPath: null, quitAfterSave: true, recordDir: null);
        var planTimed = CliArgRules.PlanStartupSave(hasNewWorld: true, timed);
        Assert.False(planTimed.ImmediateSaveAndQuit);
        Assert.False(planTimed.SaveWhenAsyncNewWorldReady);
        Assert.True(planTimed.DeferredSaveAndQuit);
    }

    [Fact]
    public void PlanStartupSave_WithoutNewWorldOrQuitAfterSave_DoesNotSave()
    {
        var interactive = TimedRunPolicy.From(frames: null, seconds: null, screenshotPath: null, quitAfterSave: false, recordDir: null);
        var plan = CliArgRules.PlanStartupSave(hasNewWorld: false, interactive);

        Assert.False(plan.ImmediateSaveAndQuit);
        Assert.False(plan.SaveWhenAsyncNewWorldReady);
        Assert.False(plan.DeferredSaveAndQuit);
    }
}
