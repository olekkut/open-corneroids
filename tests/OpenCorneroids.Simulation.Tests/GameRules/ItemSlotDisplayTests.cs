using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ItemSlotDisplayTests
{
    [Fact]
    public void UnknownItemWithPositiveCount_ShowsQuestionMarkAndCount()
    {
        var display = ItemSlotDisplay.Format(itemBadge: null, hasItem: false, hasIcon: false, count: 5, placeholder: "");

        Assert.Equal("?", display.Badge);
        Assert.Equal(1f, display.BadgeAlpha);
        Assert.Equal("5", display.Count);
    }

    [Fact]
    public void UnknownItemInPlaceholderSlot_ShowsQuestionMarkInsteadOfPlaceholder()
    {
        var display = ItemSlotDisplay.Format(itemBadge: null, hasItem: false, hasIcon: false, count: 1, placeholder: "Trash");

        Assert.Equal("?", display.Badge);
        Assert.Equal(1f, display.BadgeAlpha);
        Assert.Equal("1", display.Count);
    }

    [Fact]
    public void EmptySlot_ShowsDimPlaceholderAndNoCount()
    {
        var display = ItemSlotDisplay.Format(itemBadge: null, hasItem: false, hasIcon: false, count: 0, placeholder: "Head");

        Assert.Equal("Head", display.Badge);
        Assert.Equal(0.55f, display.BadgeAlpha);
        Assert.Equal("", display.Count);
    }

    [Fact]
    public void KnownItemWithIcon_ShowsBlankBadgeAndCount()
    {
        var display = ItemSlotDisplay.Format(itemBadge: "IR", hasItem: true, hasIcon: true, count: 12, placeholder: "");

        Assert.Equal("", display.Badge);
        Assert.Equal(1f, display.BadgeAlpha);
        Assert.Equal("12", display.Count);
    }

    [Fact]
    public void KnownItemWithoutIcon_ShowsBadgeAndRespectsCountOverride()
    {
        var display = ItemSlotDisplay.Format(itemBadge: "DR", hasItem: true, hasIcon: false, count: 1, placeholder: "", countOverride: "");

        Assert.Equal("DR", display.Badge);
        Assert.Equal(1f, display.BadgeAlpha);
        Assert.Equal("", display.Count);
    }
}
