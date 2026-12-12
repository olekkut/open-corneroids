// Ours: pure Godot-free rules for the multiplayer chat feed (expiry/fading/formatting) and Tab scoreboard formatting.

using System.Globalization;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.GameRules;

/// <summary>Single stored chat entry tracked by <see cref="ChatFeedState"/>.</summary>
public readonly record struct ChatFeedEntry(
    string SenderName,
    string Text,
    bool IsSystem,
    double ReceivedAtSeconds);

/// <summary>Formatted visible chat line ready for UI rendering with computed fade opacity.</summary>
public readonly record struct VisibleChatLine(
    string FormattedText,
    bool IsSystem,
    float Alpha);

/// <summary>
/// Bounded multiplayer chat feed model tracking recent messages, fade-out alpha after <see cref="FadeSeconds"/>,
/// and full-visibility retention while the chat input bar is open.
/// </summary>
public sealed class ChatFeedState
{
    public const double DefaultFadeSeconds = 10.0;
    public const double DefaultFadeOutWindowSeconds = 1.5;
    public const int DefaultMaxVisibleMessages = 8;
    public const int DefaultMaxStoredMessages = 64;

    readonly List<ChatFeedEntry> _entries = new();

    public ChatFeedState(
        double fadeSeconds = DefaultFadeSeconds,
        double fadeOutWindowSeconds = DefaultFadeOutWindowSeconds,
        int maxStoredMessages = DefaultMaxStoredMessages)
    {
        FadeSeconds = double.IsFinite(fadeSeconds) && fadeSeconds > 0.0 ? fadeSeconds : DefaultFadeSeconds;
        FadeOutWindowSeconds = double.IsFinite(fadeOutWindowSeconds)
            ? Math.Clamp(fadeOutWindowSeconds, 0.0, FadeSeconds)
            : Math.Min(DefaultFadeOutWindowSeconds, FadeSeconds);
        MaxStoredMessages = Math.Clamp(maxStoredMessages, 1, 512);
    }

    public double FadeSeconds { get; }

    public double FadeOutWindowSeconds { get; }

    public int MaxStoredMessages { get; }

    public int Count => _entries.Count;

    public IReadOnlyList<ChatFeedEntry> Entries => _entries;

    /// <summary>Appends a protocol <see cref="ChatMessagePacket"/> timestamped at <paramref name="nowSeconds"/>.</summary>
    public void Add(ChatMessagePacket packet, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(packet);
        Add(packet.SenderName, packet.Text, packet.IsSystem, nowSeconds);
    }

    /// <summary>Appends a chat line timestamped at <paramref name="nowSeconds"/>, trimming oldest entries past capacity.</summary>
    public void Add(string senderName, string text, bool isSystem, double nowSeconds)
    {
        string cleanText = NetSessionRules.SanitizeChatText(text);
        if (cleanText.Length == 0)
            return;

        string cleanSender = isSystem
            ? (string.IsNullOrWhiteSpace(senderName) ? "System" : senderName.Trim())
            : NetSessionRules.SanitizePlayerName(senderName);

        double timestamp = double.IsFinite(nowSeconds) && nowSeconds >= 0.0 ? nowSeconds : 0.0;
        if (_entries.Count >= MaxStoredMessages)
            _entries.RemoveAt(0);

        _entries.Add(new ChatFeedEntry(cleanSender, cleanText, isSystem, timestamp));
    }

    /// <summary>
    /// Returns up to <paramref name="maxVisible"/> recent lines ordered oldest-to-newest.
    /// While <paramref name="inputOpen"/> is true all returned lines render at alpha 1.0; otherwise lines older than
    /// <see cref="FadeSeconds"/> expire and lines inside the final <see cref="FadeOutWindowSeconds"/> fade smoothly.
    /// </summary>
    public IReadOnlyList<VisibleChatLine> GetVisibleLines(
        double nowSeconds,
        bool inputOpen,
        int maxVisible = DefaultMaxVisibleMessages)
    {
        if (_entries.Count == 0 || maxVisible <= 0)
            return [];

        double now = double.IsFinite(nowSeconds) ? nowSeconds : 0.0;
        var result = new List<VisibleChatLine>(Math.Min(_entries.Count, maxVisible));

        for (int i = _entries.Count - 1; i >= 0 && result.Count < maxVisible; i--)
        {
            var entry = _entries[i];
            float alpha = ComputeAlpha(now - entry.ReceivedAtSeconds, inputOpen);
            if (alpha <= 0f)
                continue;

            string formatted = FormatEntry(entry);
            result.Add(new VisibleChatLine(formatted, entry.IsSystem, alpha));
        }

        result.Reverse();
        return result;
    }

    /// <summary>Clears all stored messages.</summary>
    public void Clear() => _entries.Clear();

    float ComputeAlpha(double ageSeconds, bool inputOpen)
    {
        if (inputOpen)
            return 1f;

        if (!double.IsFinite(ageSeconds) || ageSeconds < 0.0)
            return 1f;

        if (ageSeconds >= FadeSeconds)
            return 0f;

        double fadeStart = FadeSeconds - FadeOutWindowSeconds;
        if (FadeOutWindowSeconds <= 1e-9 || ageSeconds <= fadeStart)
            return 1f;

        double remaining = (FadeSeconds - ageSeconds) / FadeOutWindowSeconds;
        return (float)Math.Clamp(remaining, 0.0, 1.0);
    }

    public static string FormatEntry(ChatFeedEntry entry) =>
        entry.IsSystem ? $"[System] {entry.Text}" : $"{entry.SenderName}: {entry.Text}";
}

/// <summary>Formatted row for the multiplayer Tab scoreboard table.</summary>
public readonly record struct ScoreboardRow(
    int PlayerId,
    string Name,
    string PingText,
    string BlocksText,
    string DeathsText);

/// <summary>Deterministic sorting and culture-invariant formatting helpers for the multiplayer Tab scoreboard.</summary>
public static class ScoreboardFormatter
{
    /// <summary>
    /// Orders scoreboard entries by blocks placed descending, deaths ascending, then player ID ascending, and formats
    /// each numeric column with invariant culture.
    /// </summary>
    public static IReadOnlyList<ScoreboardRow> FormatRows(IReadOnlyList<ScoreboardEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            return [];

        return entries
            .OrderByDescending(e => e.BlocksPlaced)
            .ThenBy(e => e.Deaths)
            .ThenBy(e => e.PlayerId)
            .Select(e => new ScoreboardRow(
                e.PlayerId,
                string.IsNullOrWhiteSpace(e.Name) ? NetProtocol.DefaultPlayerName : e.Name,
                FormattableString.Invariant($"{Math.Max(0, e.PingMs)} ms"),
                Math.Max(0, e.BlocksPlaced).ToString(CultureInfo.InvariantCulture),
                Math.Max(0, e.Deaths).ToString(CultureInfo.InvariantCulture)))
            .ToArray();
    }

    /// <summary>Formats the summary subtitle displayed at the top of the multiplayer Tab scoreboard.</summary>
    public static string FormatHeader(bool isHost, string endpoint, int port, int playerCount, int maxPlayers)
    {
        int safeCount = Math.Max(0, playerCount);
        if (isHost)
        {
            int safeMax = Math.Max(1, maxPlayers);
            return FormattableString.Invariant($"Hosting on UDP port {port}  ·  {safeCount}/{safeMax} remote players");
        }

        string safeEndpoint = string.IsNullOrWhiteSpace(endpoint) ? "server" : endpoint.Trim();
        string suffix = safeCount == 1 ? "player" : "players";
        return FormattableString.Invariant($"Connected to {safeEndpoint}  ·  {safeCount} {suffix}");
    }
}
