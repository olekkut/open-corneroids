using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Tests.Settings;

public sealed class MultiplayerCvarsTests
{
    [Fact]
    public void Multiplayer_cvars_exist_with_expected_names_types_defaults_and_ranges()
    {
        var store = new CvarStore();

        Assert.Equal(("sv_max_players", CvarKind.Int, CvarFlags.World, 8.0, 1.0, 32.0),
            (Cvars.MaxPlayers.Name, Cvars.MaxPlayers.Kind, Cvars.MaxPlayers.Flags, Cvars.MaxPlayers.Default, Cvars.MaxPlayers.Min, Cvars.MaxPlayers.Max));
        Assert.Equal(("sv_port", CvarKind.Int, CvarFlags.World, 25712.0, 1024.0, 65535.0),
            (Cvars.Port.Name, Cvars.Port.Kind, Cvars.Port.Flags, Cvars.Port.Default, Cvars.Port.Min, Cvars.Port.Max));
        Assert.Equal(("cl_name", CvarKind.String, CvarFlags.User, "Astronaut", 24),
            (Cvars.PlayerName.Name, Cvars.PlayerName.Kind, Cvars.PlayerName.Flags, Cvars.PlayerName.DefaultText, Cvars.PlayerName.MaxLength));
        Assert.Equal(("cl_interp", CvarKind.Float, CvarFlags.User, 0.1, 0.0, 0.5),
            (Cvars.Interp.Name, Cvars.Interp.Kind, Cvars.Interp.Flags, Cvars.Interp.Default, Cvars.Interp.Min, Cvars.Interp.Max));

        Assert.Equal(8, store.Int(Cvars.MaxPlayers));
        Assert.Equal(25712, store.Int(Cvars.Port));
        Assert.Equal("Astronaut", store.GetString(Cvars.PlayerName));
        Assert.Equal(0.1, store.Get(Cvars.Interp), 6);

        // Numeric cvars keep DefaultText empty and MaxLength 0.
        Assert.Equal("", Cvars.Port.DefaultText);
        Assert.Equal(0, Cvars.Port.MaxLength);

        foreach (var cvar in new[] { Cvars.MaxPlayers, Cvars.Port, Cvars.PlayerName, Cvars.Interp })
        {
            Assert.Contains(cvar, Cvars.All);
            Assert.Same(cvar, store.Find(cvar.Name));
            Assert.Contains("Ours:", cvar.Description, StringComparison.Ordinal);
            Assert.True(store.IsDefault(cvar));
        }
    }

    [Fact]
    public void String_cvar_definitions_validate_arguments()
    {
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", CvarKind.String, 0, CvarFlags.User, "wrong ctor"));
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", "", CvarFlags.User, "empty default"));
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", "   ", CvarFlags.User, "whitespace default"));
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", "ok", CvarFlags.User, "bad max", maxLength: 0));
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", "too_long", CvarFlags.User, "exceeds max", maxLength: 4));
        Assert.Throws<ArgumentException>(() => new Cvar("cl_bad", "ok", CvarFlags.World | CvarFlags.User, "both scopes"));

        var allowEmpty = new Cvar("cl_optional", "", CvarFlags.User, "optional text", maxLength: 16, allowEmpty: true);
        Assert.Equal("", allowEmpty.DefaultText);
        Assert.True(allowEmpty.TryParseString("   ", out var emptyValue, out var err), err);
        Assert.Equal("", emptyValue);
    }

    [Theory]
    [InlineData("Pilot", "Pilot")]
    [InlineData("  Space Ace  ", "Space Ace")]
    [InlineData("Bad;sv_cheats 1", "Badsv_cheats 1")]
    [InlineData("Quote\"Test\r\nLine\tTab", "QuoteTestLineTab")]
    [InlineData("123456789012345678901234567890", "123456789012345678901234")]
    [InlineData("12345678901234567890123  extra", "12345678901234567890123")]
    public void String_cvar_sanitizes_trims_and_clamps_length(string raw, string expected)
    {
        var store = new CvarStore();
        Assert.True(store.TrySetString(Cvars.PlayerName, raw, out var error), error);
        Assert.Equal(expected, store.GetString(Cvars.PlayerName));
        Assert.False(store.IsDefault(Cvars.PlayerName));
    }

    [Theory]
    [InlineData("")]
    [InlineData("    ")]
    [InlineData(";\"\"\r\n\t")]
    public void String_cvar_rejects_empty_text_after_sanitization(string raw)
    {
        var store = new CvarStore();
        Assert.False(store.TrySetString(Cvars.PlayerName, raw, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal("Astronaut", store.GetString(Cvars.PlayerName));
        Assert.True(store.IsDefault(Cvars.PlayerName));
    }

    [Fact]
    public void String_cvar_refuses_numeric_set_and_numeric_cvar_refuses_string_set()
    {
        var store = new CvarStore();

        Assert.False(store.TrySet(Cvars.PlayerName, 42, out var strNumError));
        Assert.NotNull(strNumError);
        Assert.False(Cvars.PlayerName.TryParse("42", out _, out _));

        Assert.False(store.TrySetString(Cvars.Port, "25712", out var numStrError));
        Assert.NotNull(numStrError);
        Assert.False(Cvars.Port.TryParseString("25712", out _, out _));
    }

    [Fact]
    public void String_cvar_fires_Changed_and_StringChanged_only_on_real_changes_and_resets()
    {
        var store = new CvarStore();
        var numericEvents = new List<string>();
        var stringEvents = new List<(string Name, string Value)>();
        store.Changed += (c, _) => numericEvents.Add(c.Name);
        store.StringChanged += (c, v) => stringEvents.Add((c.Name, v));

        store.SetString(Cvars.PlayerName, "Astronaut"); // already default
        Assert.Empty(numericEvents);
        Assert.Empty(stringEvents);

        store.SetString(Cvars.PlayerName, "Commander");
        store.SetString(Cvars.PlayerName, "Commander"); // unchanged
        store.Reset(Cvars.PlayerName);

        Assert.Equal(["cl_name", "cl_name"], numericEvents);
        Assert.Equal([("cl_name", "Commander"), ("cl_name", "Astronaut")], stringEvents);
        Assert.True(store.IsDefault(Cvars.PlayerName));
    }

    [Theory]
    [InlineData("sv_max_players", "1", 1)]
    [InlineData("sv_max_players", "16", 16)]
    [InlineData("sv_max_players", "32", 32)]
    [InlineData("sv_port", "1024", 1024)]
    [InlineData("sv_port", "25712", 25712)]
    [InlineData("sv_port", "65535", 65535)]
    [InlineData("cl_interp", "0", 0)]
    [InlineData("cl_interp", "0.1", 0.1)]
    [InlineData("cl_interp", "0.5", 0.5)]
    public void Multiplayer_numeric_cvars_accept_valid_values(string name, string text, double expected)
    {
        var store = new CvarStore();
        var cvar = store.Find(name)!;
        Assert.True(store.TrySet(cvar, text, out var error), error);
        Assert.Equal(expected, store.Get(cvar), 6);
    }

    [Theory]
    [InlineData("sv_max_players", "0")]
    [InlineData("sv_max_players", "33")]
    [InlineData("sv_max_players", "4.5")]
    [InlineData("sv_port", "0")]
    [InlineData("sv_port", "1023")]
    [InlineData("sv_port", "65536")]
    [InlineData("sv_port", "25712.5")]
    [InlineData("cl_interp", "-0.01")]
    [InlineData("cl_interp", "0.51")]
    [InlineData("cl_interp", "NaN")]
    public void Multiplayer_numeric_cvars_reject_invalid_values(string name, string text)
    {
        var store = new CvarStore();
        var cvar = store.Find(name)!;
        Assert.False(store.TrySet(cvar, text, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal(cvar.Default, store.Get(cvar));
    }

    [Fact]
    public void Multiplayer_cvars_round_trip_through_config_and_world_export()
    {
        var store = new CvarStore();
        store.SetString(Cvars.PlayerName, "Space Ace // 1");
        store.Set(Cvars.Interp, 0.15);
        store.Set(Cvars.Port, 25719);
        store.Set(Cvars.MaxPlayers, 16);

        var userConfig = store.WriteConfig(CvarFlags.User, "Open Corneroids preferences");
        Assert.Contains("cl_name \"Space Ace // 1\"", userConfig);
        Assert.Contains("cl_interp \"0.15\"", userConfig);
        Assert.DoesNotContain("sv_port", userConfig);
        Assert.DoesNotContain("sv_max_players", userConfig);

        var reloaded = new CvarStore();
        var userProblems = reloaded.ApplyConfig(userConfig, CvarFlags.User);
        Assert.Empty(userProblems);
        Assert.Equal("Space Ace // 1", reloaded.GetString(Cvars.PlayerName));
        Assert.Equal(0.15, reloaded.Get(Cvars.Interp), 6);
        Assert.Equal(25712, reloaded.Int(Cvars.Port));
        Assert.Equal(8, reloaded.Int(Cvars.MaxPlayers));

        var worldExport = store.Export(CvarFlags.World);
        Assert.Equal("25719", worldExport["sv_port"]);
        Assert.Equal("16", worldExport["sv_max_players"]);
        Assert.DoesNotContain("cl_name", worldExport.Keys);
        Assert.DoesNotContain("cl_interp", worldExport.Keys);

        var worldProblems = reloaded.Import(worldExport, CvarFlags.World);
        Assert.Empty(worldProblems);
        Assert.Equal(25719, reloaded.Int(Cvars.Port));
        Assert.Equal(16, reloaded.Int(Cvars.MaxPlayers));
        Assert.Equal("Space Ace // 1", reloaded.GetString(Cvars.PlayerName));

        // Empty string in config is rejected and reported as a line problem.
        var badProblems = reloaded.ApplyConfig("cl_name \"\"\ncl_interp 0.25 // inline comment\n", CvarFlags.User);
        Assert.Single(badProblems);
        Assert.StartsWith("line 1", badProblems[0]);
        Assert.Equal("Space Ace // 1", reloaded.GetString(Cvars.PlayerName));
        Assert.Equal(0.25, reloaded.Get(Cvars.Interp), 6);
    }

    [Fact]
    public void ServerRulesLocked_blocks_local_sv_edits_while_allowing_cl_prefs_and_ApplyServerCvars()
    {
        var store = new CvarStore();
        Assert.False(store.ServerRulesLocked);

        store.Set(Cvars.ShipMaxSpeed, 30);
        store.Set(Cvars.Port, 25720);
        store.ServerRulesLocked = true;

        // Local edits to sv_ cvars are refused.
        Assert.False(store.TrySet(Cvars.ShipMaxSpeed, 50, out var numErr));
        Assert.Equal(CvarStore.ServerRulesLockedError, numErr);
        Assert.Equal(30, store.Get(Cvars.ShipMaxSpeed));

        Assert.False(store.TrySet(Cvars.Port, "25725", out var textErr));
        Assert.Equal(CvarStore.ServerRulesLockedError, textErr);
        Assert.Equal(25720, store.Int(Cvars.Port));

        Assert.False(store.TryReset(Cvars.ShipMaxSpeed, out var resetErr));
        Assert.Equal(CvarStore.ServerRulesLockedError, resetErr);
        Assert.Equal(30, store.Get(Cvars.ShipMaxSpeed));

        Assert.Throws<InvalidOperationException>(() => store.Reset(Cvars.ShipMaxSpeed));

        // ResetAll respects lock on World rules while resetting User preferences.
        store.SetString(Cvars.PlayerName, "Guest");
        store.Set(Cvars.Interp, 0.25);
        Assert.Equal("Guest", store.GetString(Cvars.PlayerName));
        Assert.Equal(0.25, store.Get(Cvars.Interp), 6);

        store.ResetAll(CvarFlags.None);
        Assert.Equal("Astronaut", store.GetString(Cvars.PlayerName));
        Assert.Equal(0.1, store.Get(Cvars.Interp), 6);
        Assert.Equal(30, store.Get(Cvars.ShipMaxSpeed));
        Assert.Equal(25720, store.Int(Cvars.Port));

        // Server-authoritative updates still apply via ApplyServerCvars without touching cl_ prefs.
        store.SetString(Cvars.PlayerName, "Pilot");
        var problems = store.ApplyServerCvars(new Dictionary<string, string>
        {
            ["sv_ship_max_speed"] = "45",
            ["sv_max_players"] = "12",
            ["sv_cheats"] = "1",
            ["sv_player_speed_scale"] = "2",
            ["cl_name"] = "ServerOverrideAttempt",
        });

        Assert.Single(problems);
        Assert.Contains("cl_name", problems[0]);
        Assert.True(store.ServerRulesLocked);
        Assert.Equal(45, store.Get(Cvars.ShipMaxSpeed));
        Assert.Equal(12, store.Int(Cvars.MaxPlayers));
        Assert.Equal(25712, store.Int(Cvars.Port)); // omitted sv_ resets to default
        Assert.Equal(2, store.Get(Cvars.PlayerSpeedScale));
        Assert.Equal("Pilot", store.GetString(Cvars.PlayerName)); // cl_ stays per client
    }

    [Fact]
    public void Network_options_deferred_flush_coalesces_cl_name_and_cl_interp_writes()
    {
        var store = new CvarStore();
        var batcher = new SettingsApplyBatcher();
        var flush = new DeferredConfigFlush();
        int writes = 0;
        bool suppress = false;

        store.Changed += (cvar, _) =>
            batcher.OnCvarChanged(cvar, () => writes++, () => { }, () => { }, allowConfigWrite: !suppress);

        suppress = true;
        try
        {
            store.SetString(Cvars.PlayerName, "P");
            flush.RecordLiveUpdate(true);
            store.SetString(Cvars.PlayerName, "Pi");
            flush.RecordLiveUpdate(true);
            store.SetString(Cvars.PlayerName, "Pilot");
            flush.RecordLiveUpdate(true);
            store.Set(Cvars.Interp, 0.2);
            flush.RecordLiveUpdate(true);
        }
        finally
        {
            suppress = false;
        }

        Assert.Equal(0, writes);
        Assert.True(flush.Flush(() => writes++));
        Assert.Equal(1, writes);
        Assert.False(flush.Flush(() => writes++));
        Assert.Equal("Pilot", store.GetString(Cvars.PlayerName));
        Assert.Equal(0.2, store.Get(Cvars.Interp), 6);
    }
}
