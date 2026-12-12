using System.Globalization;
using OpenCorneroids.Simulation.GameRules;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class InvariantParsingTests
{
    static void WithCulture(CultureInfo culture, Action body)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    static CultureInfo UnicodeMinusCommaCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "\u2212";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.DateTimeFormat.TimeSeparator = ".";
        culture.DateTimeFormat.DateSeparator = ".";
        return culture;
    }

    [Theory]
    [InlineData("sv-SE")]
    [InlineData("fi-FI")]
    [InlineData("pl-PL")]
    public void TryParseInt_NegativeAsciiUnderNonUsLocales_ParsesNegativeInteger(string cultureName)
    {
        WithCulture(CultureInfo.GetCultureInfo(cultureName), () =>
        {
            Assert.True(InvariantParsing.TryParseInt("-42", out int value));
            Assert.Equal(-42, value);
            Assert.True(InvariantParsing.TryParseInt("  2012  ", out int positive));
            Assert.Equal(2012, positive);
            Assert.False(InvariantParsing.TryParseInt("not-a-number", out _));
        });
    }

    [Fact]
    public void TryParseInt_IgnoresCurrentCultureNegativeSign()
    {
        var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        custom.NumberFormat.NegativeSign = "~";
        WithCulture(custom, () =>
        {
            Assert.False(int.TryParse("-42", out _));
            Assert.True(InvariantParsing.TryParseInt("-42", out int value));
            Assert.Equal(-42, value);
            Assert.False(InvariantParsing.TryParseInt("~42", out _));
        });

        WithCulture(UnicodeMinusCommaCulture(), () =>
        {
            Assert.True(InvariantParsing.TryParseInt("-42", out int value));
            Assert.Equal(-42, value);
            Assert.False(InvariantParsing.TryParseInt("\u221242", out _));
        });
    }

    [Fact]
    public void ParseSeed_NegativeNumberUnderSwedishAndUnicodeMinusCultures_ReturnsNumberNotHash()
    {
        int expectedKosmos = InvariantParsing.ParseSeed("kosmos", () => 0);

        foreach (var culture in new[] { CultureInfo.GetCultureInfo("sv-SE"), CultureInfo.GetCultureInfo("pl-PL"), UnicodeMinusCommaCulture() })
        {
            WithCulture(culture, () =>
            {
                Assert.Equal(-42, InvariantParsing.ParseSeed("-42", () => 999));
                Assert.Equal(-42, InvariantParsing.ParseSeed("  -42  ", () => 999));
                Assert.Equal(expectedKosmos, InvariantParsing.ParseSeed("kosmos", () => 999));
                Assert.Equal(12345, InvariantParsing.ParseSeed("   ", () => 12345));
            });
        }
    }

    [Fact]
    public void FormatSliderValue_UnderNonUsLocales_UsesAsciiDotAndMinus()
    {
        foreach (var culture in new[] { CultureInfo.GetCultureInfo("sv-SE"), CultureInfo.GetCultureInfo("pl-PL"), UnicodeMinusCommaCulture() })
        {
            WithCulture(culture, () =>
            {
                Assert.Equal("12.5", InvariantParsing.FormatSliderValue(12.5));
                Assert.Equal("-3.25", InvariantParsing.FormatSliderValue(-3.25));
                Assert.Equal("0", InvariantParsing.FormatSliderValue(0));
            });
        }
    }

    [Fact]
    public void FormatSavedTimestamp_UnderNonUsLocales_UsesIsoSeparators()
    {
        var stamp = new DateTime(2026, 4, 5, 11, 5, 0);
        foreach (var culture in new[] { CultureInfo.GetCultureInfo("fi-FI"), CultureInfo.GetCultureInfo("sv-SE"), CultureInfo.GetCultureInfo("pl-PL"), UnicodeMinusCommaCulture() })
        {
            WithCulture(culture, () =>
            {
                Assert.Equal("2026-04-05 11:05", InvariantParsing.FormatSavedTimestamp(stamp));
            });
        }
    }
}
