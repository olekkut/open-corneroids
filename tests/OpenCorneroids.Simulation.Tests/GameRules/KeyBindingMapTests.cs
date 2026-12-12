using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class KeyBindingMapTests
{
    [Fact]
    public void Rebind_OntoSecondaryKeyOfOtherAction_RemovesSecondaryAndKeepsPrimary()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["toggle_inventory"] = ["C", "I"],
            ["toggle_flashlight"] = ["T"],
            ["edit_block"] = ["F"],
        };

        KeyBindingMap.Rebind(map, "toggle_flashlight", "I");

        Assert.Equal(["C"], map["toggle_inventory"]);
        Assert.Equal(["I"], map["toggle_flashlight"]);
        Assert.Equal(["F"], map["edit_block"]);
    }

    [Fact]
    public void Rebind_OntoPrimaryKeyOfMultiKeyAction_RemovesPrimaryOnly()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["toggle_inventory"] = ["C", "I"],
            ["edit_block"] = ["F"],
        };

        KeyBindingMap.Rebind(map, "edit_block", "C");

        Assert.Equal(["I"], map["toggle_inventory"]);
        Assert.Equal(["C"], map["edit_block"]);
    }

    [Fact]
    public void Rebind_OntoSingleKeyAction_ClearsConflictingAction()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["move_forward"] = ["W"],
            ["edit_block"] = ["F"],
        };

        KeyBindingMap.Rebind(map, "edit_block", "W");

        Assert.Empty(map["move_forward"]);
        Assert.Equal(["W"], map["edit_block"]);
    }

    [Fact]
    public void Rebind_ToNone_ClearsTargetWithoutAffectingOtherActions()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["toggle_inventory"] = ["C", "I"],
            ["toggle_flashlight"] = ["T"],
        };

        KeyBindingMap.Rebind(map, "toggle_flashlight", null);

        Assert.Equal(["C", "I"], map["toggle_inventory"]);
        Assert.Empty(map["toggle_flashlight"]);
    }

    [Fact]
    public void Rebind_CaseInsensitiveMatch_ClearsConflictingSecondaryKey()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["toggle_inventory"] = ["C", "I"],
            ["beacon_tool"] = ["B"],
        };

        KeyBindingMap.Rebind(map, "beacon_tool", "i");

        Assert.Equal(["C"], map["toggle_inventory"]);
        Assert.Equal(["i"], map["beacon_tool"]);
    }

    [Fact]
    public void Rebind_MultiKeyTarget_ReplacesAllOfTargetsExistingKeys()
    {
        var map = new Dictionary<string, List<string>>
        {
            ["toggle_inventory"] = ["C", "I"],
        };

        KeyBindingMap.Rebind(map, "toggle_inventory", "Tab");

        Assert.Equal(["Tab"], map["toggle_inventory"]);
    }
}
