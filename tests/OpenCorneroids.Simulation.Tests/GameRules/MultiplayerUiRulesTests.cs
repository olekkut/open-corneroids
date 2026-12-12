// Ours: unit tests for multiplayer chat feed expiry/fading and Tab scoreboard sorting/formatting.

using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Multiplayer;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class MultiplayerUiRulesTests
{
    [Fact]
    public void ChatFeed_FormatsPlayerAndSystemMessages_AndFadesAfterTenSeconds()
    {
        var feed = new ChatFeedState(fadeSeconds: 10.0, fadeOutWindowSeconds: 2.0);
        feed.Add(new ChatMessagePacket(1, "Alice", "Hello space", IsSystem: false), nowSeconds: 1.0);
        feed.Add(new ChatMessagePacket(0, "Server", "Bob joined", IsSystem: true), nowSeconds: 3.0);

        // At t = 8.0: Alice age 7s (full), System age 5s (full)
        var full = feed.GetVisibleLines(nowSeconds: 8.0, inputOpen: false);
        Assert.Equal(2, full.Count);
        Assert.Equal("Alice: Hello space", full[0].FormattedText);
        Assert.False(full[0].IsSystem);
        Assert.Equal(1f, full[0].Alpha, 3);
        Assert.Equal("[System] Bob joined", full[1].FormattedText);
        Assert.True(full[1].IsSystem);
        Assert.Equal(1f, full[1].Alpha, 3);

        // At t = 10.0: Alice age 9s -> halfway through 2s fade window (alpha 0.5)
        var fading = feed.GetVisibleLines(nowSeconds: 10.0, inputOpen: false);
        Assert.Equal(2, fading.Count);
        Assert.Equal(0.5f, fading[0].Alpha, 3);
        Assert.Equal(1f, fading[1].Alpha, 3);

        // At t = 11.5: Alice age 10.5s -> expired when input closed; System age 8.5s -> still visible
        var afterExpiry = feed.GetVisibleLines(nowSeconds: 11.5, inputOpen: false);
        Assert.Single(afterExpiry);
        Assert.Equal("[System] Bob joined", afterExpiry[0].FormattedText);

        // When chat input is open, expired messages remain visible at full alpha
        var withInputOpen = feed.GetVisibleLines(nowSeconds: 25.0, inputOpen: true);
        Assert.Equal(2, withInputOpen.Count);
        Assert.All(withInputOpen, line => Assert.Equal(1f, line.Alpha, 3));
    }

    [Fact]
    public void ChatFeed_EnforcesStoredAndVisibleCaps_AndIgnoresBlankMessages()
    {
        var feed = new ChatFeedState(maxStoredMessages: 5);
        feed.Add("Alice", "   ", isSystem: false, nowSeconds: 0.0);
        Assert.Equal(0, feed.Count);

        for (int i = 1; i <= 7; i++)
            feed.Add("Alice", $"msg {i}", isSystem: false, nowSeconds: i);

        Assert.Equal(5, feed.Count);
        var visible = feed.GetVisibleLines(nowSeconds: 8.0, inputOpen: true, maxVisible: 3);
        Assert.Equal(3, visible.Count);
        Assert.Equal("Alice: msg 5", visible[0].FormattedText);
        Assert.Equal("Alice: msg 6", visible[1].FormattedText);
        Assert.Equal("Alice: msg 7", visible[2].FormattedText);
    }

    [Fact]
    public void ScoreboardFormatter_SortsByBlocksDescThenDeathsAscThenIdAsc()
    {
        var entries = new[]
        {
            new ScoreboardEntry(PlayerId: 3, Name: "Charlie", PingMs: 42, BlocksPlaced: 5, Deaths: 1),
            new ScoreboardEntry(PlayerId: 1, Name: "Alice", PingMs: 12, BlocksPlaced: 12, Deaths: 2),
            new ScoreboardEntry(PlayerId: 2, Name: "Bob", PingMs: -5, BlocksPlaced: 5, Deaths: 0),
            new ScoreboardEntry(PlayerId: 4, Name: "Dana", PingMs: 18, BlocksPlaced: 5, Deaths: 1),
        };

        var rows = ScoreboardFormatter.FormatRows(entries);
        Assert.Equal(4, rows.Count);
        Assert.Equal((1, "Alice", "12 ms", "12", "2"), (rows[0].PlayerId, rows[0].Name, rows[0].PingText, rows[0].BlocksText, rows[0].DeathsText));
        Assert.Equal((2, "Bob", "0 ms", "5", "0"), (rows[1].PlayerId, rows[1].Name, rows[1].PingText, rows[1].BlocksText, rows[1].DeathsText));
        Assert.Equal((3, "Charlie", "42 ms", "5", "1"), (rows[2].PlayerId, rows[2].Name, rows[2].PingText, rows[2].BlocksText, rows[2].DeathsText));
        Assert.Equal((4, "Dana", "18 ms", "5", "1"), (rows[3].PlayerId, rows[3].Name, rows[3].PingText, rows[3].BlocksText, rows[3].DeathsText));
    }

    [Fact]
    public void ScoreboardFormatter_FormatsHostAndClientHeaders()
    {
        Assert.Equal(
            "Hosting on UDP port 25712  ·  2/8 remote players",
            ScoreboardFormatter.FormatHeader(isHost: true, endpoint: "", port: 25712, playerCount: 2, maxPlayers: 8));

        Assert.Equal(
            "Connected to 127.0.0.1:25712  ·  1 player",
            ScoreboardFormatter.FormatHeader(isHost: false, endpoint: "127.0.0.1:25712", port: 0, playerCount: 1, maxPlayers: 0));

        Assert.Equal(
            "Connected to 127.0.0.1:25712  ·  3 players",
            ScoreboardFormatter.FormatHeader(isHost: false, endpoint: "127.0.0.1:25712", port: 0, playerCount: 3, maxPlayers: 0));
    }
}
