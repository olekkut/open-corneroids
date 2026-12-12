using OpenCorneroids.Simulation.GameRules;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class SpaceMarkerRulesTests
{
    [Fact]
    public void TryAlpha_SmallShipUsingLocalExtentRadius_IsVisibleAtShortRange()
    {
        // A small ship inside a 64^3 (half-size 32) or 128^3 (half-size 64) grid has LocalExtent.Radius ~ 4 m.
        bool visible = SpaceMarkerRules.TryAlpha(distance: 10f, bodyRadius: 4f, behindCamera: false, fadeNear: true, out float alpha);

        Assert.True(visible);
        Assert.InRange(alpha, 0.25f, 0.26f);
    }

    [Fact]
    public void TryAlpha_InsideBodyRadiusOrBehindCamera_ReturnsFalse()
    {
        Assert.False(SpaceMarkerRules.TryAlpha(distance: 3.5f, bodyRadius: 4f, behindCamera: false, fadeNear: true, out float insideAlpha));
        Assert.Equal(0f, insideAlpha);

        Assert.False(SpaceMarkerRules.TryAlpha(distance: 100f, bodyRadius: 4f, behindCamera: true, fadeNear: true, out float behindAlpha));
        Assert.Equal(0f, behindAlpha);
    }

    [Fact]
    public void TryAlpha_BeaconWithoutNearFade_ShowsFullAlphaNearby()
    {
        bool visible = SpaceMarkerRules.TryAlpha(distance: 1f, bodyRadius: 0f, behindCamera: false, fadeNear: false, out float alpha);

        Assert.True(visible);
        Assert.Equal(SpaceMarkerRules.MaxAlpha, alpha, 4);
    }

    [Fact]
    public void TryAlpha_VeryFarTarget_ClampsToMinAlpha()
    {
        bool visible = SpaceMarkerRules.TryAlpha(distance: 10_000f, bodyRadius: 4f, behindCamera: false, fadeNear: true, out float alpha);

        Assert.True(visible);
        Assert.Equal(SpaceMarkerRules.MinAlpha, alpha, 4);
    }
}
