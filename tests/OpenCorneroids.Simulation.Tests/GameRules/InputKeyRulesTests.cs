using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class InputKeyRulesTests
{
    const long KeyNone = 0;
    const long KeyEscape = 4194305;
    const long KeyCapslock = 4194329;
    const long KeyW = 87;
    const long KeyZ = 90;

    [Fact]
    public void IsEscapeKey_AcceptsSwappedCapslockLogicalEscape()
    {
        Assert.True(InputKeyRules.IsEscapeKey(keycode: KeyEscape, physicalKeycode: KeyCapslock, escapeKeycode: KeyEscape));
    }

    [Fact]
    public void IsEscapeKey_AcceptsPhysicalEscapeWhenLogicalIsNone()
    {
        Assert.True(InputKeyRules.IsEscapeKey(keycode: KeyNone, physicalKeycode: KeyEscape, escapeKeycode: KeyEscape));
    }

    [Fact]
    public void IsEscapeKey_ReturnsFalseForOtherKeys()
    {
        Assert.False(InputKeyRules.IsEscapeKey(keycode: KeyW, physicalKeycode: KeyW, escapeKeycode: KeyEscape));
        Assert.False(InputKeyRules.IsEscapeKey(keycode: KeyCapslock, physicalKeycode: KeyCapslock, escapeKeycode: KeyEscape));
    }

    [Fact]
    public void PreferredBindKey_PrefersPhysicalOverLogicalOnNonUsLayouts()
    {
        Assert.Equal(KeyW, InputKeyRules.PreferredBindKey(physicalKeycode: KeyW, logicalKeycode: KeyZ, noneKeycode: KeyNone));
    }

    [Fact]
    public void PreferredBindKey_FallsBackToLogicalWhenPhysicalIsNone()
    {
        Assert.Equal(KeyZ, InputKeyRules.PreferredBindKey(physicalKeycode: KeyNone, logicalKeycode: KeyZ, noneKeycode: KeyNone));
        Assert.Equal(KeyNone, InputKeyRules.PreferredBindKey(physicalKeycode: KeyNone, logicalKeycode: KeyNone, noneKeycode: KeyNone));
    }
}
