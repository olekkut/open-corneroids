using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class HudVisibilityRulesTests
{
    [Fact]
    public void DyingWhileHudHidden_KeepsDeathOverlayAndLayerVisible()
    {
        Assert.True(HudVisibilityRules.IsDeathOverlayVisible(deathShown: true, hudHidden: true));
        Assert.True(HudVisibilityRules.IsLayerVisible(deathShown: true, hudHidden: true));
        Assert.False(HudVisibilityRules.IsHudContentVisible(deathShown: true, hudHidden: true));
    }

    [Fact]
    public void AliveWithHudHidden_HidesLayerAndContentAndDeathOverlay()
    {
        Assert.False(HudVisibilityRules.IsDeathOverlayVisible(deathShown: false, hudHidden: true));
        Assert.False(HudVisibilityRules.IsLayerVisible(deathShown: false, hudHidden: true));
        Assert.False(HudVisibilityRules.IsHudContentVisible(deathShown: false, hudHidden: true));
    }

    [Fact]
    public void AliveWithHudVisible_ShowsHudContentAndHidesDeathOverlay()
    {
        Assert.False(HudVisibilityRules.IsDeathOverlayVisible(deathShown: false, hudHidden: false));
        Assert.True(HudVisibilityRules.IsLayerVisible(deathShown: false, hudHidden: false));
        Assert.True(HudVisibilityRules.IsHudContentVisible(deathShown: false, hudHidden: false));
    }

    [Fact]
    public void DyingWhileHudVisible_ShowsLayerContentAndDeathOverlay()
    {
        Assert.True(HudVisibilityRules.IsDeathOverlayVisible(deathShown: true, hudHidden: false));
        Assert.True(HudVisibilityRules.IsLayerVisible(deathShown: true, hudHidden: false));
        Assert.True(HudVisibilityRules.IsHudContentVisible(deathShown: true, hudHidden: false));
    }
}
