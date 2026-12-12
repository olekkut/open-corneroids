using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Ours: pure parser and formatter for multiplayer server endpoints (<c>host</c>, <c>host:port</c>,
/// <c>[ipv6]</c>, <c>[ipv6]:port</c>) and server listen ports. Used by CLI hooks, console <c>connect</c> and UI.
/// </summary>
public static class NetEndpointParser
{
    /// <summary>Default UDP port for Open Corneroids multiplayer (<c>sv_port</c>).</summary>
    public const int DefaultPort = 25712;

    /// <summary>Lowest valid remote port when connecting to a server.</summary>
    public const int MinPort = 1;

    /// <summary>Lowest valid unprivileged listen port for hosting (<c>sv_port</c>).</summary>
    public const int MinListenPort = 1024;

    /// <summary>Highest valid UDP port.</summary>
    public const int MaxPort = 65535;

    /// <summary>
    /// Parses <paramref name="input"/> as <c>host</c>, <c>host:port</c>, <c>[ipv6]</c> or <c>[ipv6]:port</c>.
    /// Uses <paramref name="defaultPort"/> when no port is given; rejects empty hosts and ports outside 1..65535.
    /// </summary>
    public static bool TryParse(string? input, int defaultPort, out string host, out int port, out string? error)
    {
        host = "";
        port = 0;
        error = null;

        if (defaultPort < MinPort || defaultPort > MaxPort)
        {
            error = $"default port {defaultPort} is outside {MinPort}..{MaxPort}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "missing server address";
            return false;
        }

        foreach (var c in input)
        {
            if (char.IsControl(c))
            {
                error = "server address may not contain control characters";
                return false;
            }
        }

        var trimmed = input.Trim();
        foreach (var c in trimmed)
        {
            if (char.IsWhiteSpace(c))
            {
                error = $"invalid server address '{trimmed}'";
                return false;
            }
        }

        if (trimmed[0] == '[')
            return TryParseBracketedIpv6(trimmed, defaultPort, out host, out port, out error);

        if (trimmed.Contains('[') || trimmed.Contains(']'))
        {
            error = $"invalid server address '{trimmed}'";
            return false;
        }

        int firstColon = trimmed.IndexOf(':');
        int lastColon = trimmed.LastIndexOf(':');

        if (firstColon < 0)
        {
            if (!IsValidHostToken(trimmed))
            {
                error = $"invalid host '{trimmed}'";
                return false;
            }
            host = trimmed;
            port = defaultPort;
            return true;
        }

        if (firstColon == lastColon)
        {
            var hostPart = trimmed[..firstColon];
            var portPart = trimmed[(firstColon + 1)..];
            if (hostPart.Length == 0)
            {
                error = $"missing host in '{trimmed}'";
                return false;
            }
            if (!IsValidHostToken(hostPart))
            {
                error = $"invalid host '{hostPart}'";
                return false;
            }
            if (!TryParsePortNumber(portPart, MinPort, MaxPort, out int parsedPort, out error))
                return false;
            host = hostPart;
            port = parsedPort;
            return true;
        }

        // Multiple colons without brackets: accept only a valid bare IPv6 literal (with defaultPort).
        if (IPAddress.TryParse(trimmed, out var bareIpv6) && bareIpv6.AddressFamily == AddressFamily.InterNetworkV6)
        {
            host = trimmed;
            port = defaultPort;
            return true;
        }

        error = $"invalid server address '{trimmed}' (use [ipv6]:port for IPv6 addresses with a port)";
        return false;
    }

    /// <summary>Parses a server listen port in <see cref="MinListenPort"/>..<see cref="MaxPort"/> (1024..65535).</summary>
    public static bool TryParseListenPort(string? text, out int port, out string? error)
    {
        var trimmed = (text ?? "").Trim();
        return TryParsePortNumber(trimmed, MinListenPort, MaxPort, out port, out error);
    }

    /// <summary>Formats <paramref name="host"/> and <paramref name="port"/> as <c>host:port</c> or <c>[ipv6]:port</c>.</summary>
    public static string Format(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        bool needsBrackets = host.Contains(':') && !(host.StartsWith('[') && host.EndsWith(']'));
        return needsBrackets
            ? FormattableString.Invariant($"[{host}]:{port}")
            : FormattableString.Invariant($"{host}:{port}");
    }

    static bool TryParseBracketedIpv6(string trimmed, int defaultPort, out string host, out int port, out string? error)
    {
        host = "";
        port = 0;
        error = null;

        int close = trimmed.IndexOf(']');
        if (close < 0)
        {
            error = $"missing closing ']' in '{trimmed}'";
            return false;
        }

        var inner = trimmed[1..close];
        if (inner.Length == 0 || !IPAddress.TryParse(inner, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
        {
            error = $"'{inner}' is not a valid IPv6 address";
            return false;
        }

        var rest = trimmed[(close + 1)..];
        if (rest.Length == 0)
        {
            host = inner;
            port = defaultPort;
            return true;
        }

        if (rest[0] != ':')
        {
            error = $"expected ':port' after ']' in '{trimmed}'";
            return false;
        }

        if (!TryParsePortNumber(rest[1..], MinPort, MaxPort, out int parsedPort, out error))
            return false;

        host = inner;
        port = parsedPort;
        return true;
    }

    static bool TryParsePortNumber(string text, int min, int max, out int port, out string? error)
    {
        port = 0;
        error = null;
        if (text.Length == 0)
        {
            error = $"missing port (expected {min}..{max})";
            return false;
        }
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed < min || parsed > max)
        {
            error = $"invalid port '{text}' (expected {min}..{max})";
            return false;
        }
        port = parsed;
        return true;
    }

    static bool IsValidHostToken(string host)
    {
        if (host.Length == 0) return false;
        foreach (var c in host)
        {
            if (c is '/' or '\\' or '?' or '#' or '@' or ';' or '"' or '\'' or '[' or ']' or ':')
                return false;
        }
        return true;
    }
}
