using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class NetEndpointParserTests
{
    [Theory]
    [InlineData("127.0.0.1", 25712, "127.0.0.1", 25712)]
    [InlineData("127.0.0.1:25719", 25712, "127.0.0.1", 25719)]
    [InlineData("localhost", 25712, "localhost", 25712)]
    [InlineData("localhost:25712", 25719, "localhost", 25712)]
    [InlineData("play.example.com:1", 25712, "play.example.com", 1)]
    [InlineData("play.example.com:65535", 25712, "play.example.com", 65535)]
    [InlineData("[::1]", 25712, "::1", 25712)]
    [InlineData("[::1]:25712", 25719, "::1", 25712)]
    [InlineData("[2001:db8::1]:25720", 25712, "2001:db8::1", 25720)]
    [InlineData("::1", 25712, "::1", 25712)]
    [InlineData("  127.0.0.1:25712  ", 25719, "127.0.0.1", 25712)]
    public void TryParse_ValidEndpoints_ReturnsHostAndPort(string input, int defaultPort, string expectedHost, int expectedPort)
    {
        bool ok = NetEndpointParser.TryParse(input, defaultPort, out var host, out var port, out var error);

        Assert.True(ok, error);
        Assert.Null(error);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(":25712")]
    [InlineData("127.0.0.1:")]
    [InlineData("127.0.0.1:0")]
    [InlineData("127.0.0.1:-1")]
    [InlineData("127.0.0.1:+25712")]
    [InlineData("127.0.0.1:65536")]
    [InlineData("127.0.0.1:9999999999")]
    [InlineData("127.0.0.1:abc")]
    [InlineData("[::1")]
    [InlineData("[]")]
    [InlineData("[]:25712")]
    [InlineData("[127.0.0.1]:25712")]
    [InlineData("[not-ipv6]:25712")]
    [InlineData("[::1]:")]
    [InlineData("[::1]:0")]
    [InlineData("[::1]:65536")]
    [InlineData("[::1]extra")]
    [InlineData("::1:25712")]
    [InlineData("127.0.0.1:25712:1")]
    [InlineData("http://127.0.0.1:25712")]
    [InlineData("bad host:25712")]
    [InlineData("127.0.0.1\n")]
    public void TryParse_InvalidEndpoints_RejectedWithError(string? input)
    {
        bool ok = NetEndpointParser.TryParse(input, NetEndpointParser.DefaultPort, out var host, out var port, out var error);

        Assert.False(ok);
        Assert.Equal("", host);
        Assert.Equal(0, port);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void TryParse_InvalidDefaultPort_Rejected(int badDefaultPort)
    {
        Assert.False(NetEndpointParser.TryParse("127.0.0.1", badDefaultPort, out _, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("1024", 1024)]
    [InlineData("25712", 25712)]
    [InlineData("65535", 65535)]
    [InlineData(" 25719 ", 25719)]
    public void TryParseListenPort_ValidPorts_Accepted(string text, int expected)
    {
        Assert.True(NetEndpointParser.TryParseListenPort(text, out var port, out var error), error);
        Assert.Equal(expected, port);
        Assert.Null(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("80")]
    [InlineData("1023")]
    [InlineData("65536")]
    [InlineData("-25712")]
    [InlineData("+25712")]
    [InlineData("abc")]
    public void TryParseListenPort_InvalidPorts_Rejected(string? text)
    {
        Assert.False(NetEndpointParser.TryParseListenPort(text, out var port, out var error));
        Assert.Equal(0, port);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("127.0.0.1", 25712, "127.0.0.1:25712")]
    [InlineData("localhost", 25719, "localhost:25719")]
    [InlineData("::1", 25712, "[::1]:25712")]
    [InlineData("[::1]", 25712, "[::1]:25712")]
    public void Format_ProducesExpectedEndpointText(string host, int port, string expected)
    {
        Assert.Equal(expected, NetEndpointParser.Format(host, port));
    }
}
