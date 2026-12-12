using OpenCorneroids.Simulation.Creatures;
using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class DynamicLightRulesTests
{
    [Fact]
    public void HasDynamicLight_OnlyScavengerCarriesDynamicLight()
    {
        Assert.True(DynamicLightRules.HasDynamicLight(CreatureKind.Scavenger));
        Assert.False(DynamicLightRules.HasDynamicLight(CreatureKind.MineralParasite));
        Assert.False(DynamicLightRules.HasDynamicLight(CreatureKind.SwarmEgg));
        Assert.False(DynamicLightRules.HasDynamicLight(CreatureKind.Needle));
    }

    [Fact]
    public void RegisterLight_WhenLightingDisabled_JoinsDynamicLightsGroupAndStartsHidden()
    {
        var cvars = new CvarStore();
        cvars.Set(Cvars.Lighting, false);
        string? group = null;
        bool? visible = null;

        DynamicLightRules.RegisterLight(cvars, g => group = g, v => visible = v);

        Assert.Equal(DynamicLightRules.LightGroup, group);
        Assert.False(visible);
    }

    [Fact]
    public void RegisterLight_WhenLightingEnabled_JoinsDynamicLightsGroupAndStartsVisible()
    {
        var cvars = new CvarStore();
        cvars.Set(Cvars.Lighting, true);
        string? group = null;
        bool? visible = null;

        DynamicLightRules.RegisterLight(cvars, g => group = g, v => visible = v);

        Assert.Equal(DynamicLightRules.LightGroup, group);
        Assert.True(visible);
    }
}
