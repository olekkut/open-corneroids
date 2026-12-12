using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;

namespace OpenCorneroids.Simulation.Tests.Settings;

public sealed class SoundCvarsTests
{
    [Fact]
    public void Sound_cvars_exist_with_expected_names_types_defaults_and_ranges()
    {
        var store = new CvarStore();

        Assert.Equal(("cl_sound", CvarKind.Bool, CvarFlags.User, 1.0, 0.0, 1.0),
            (Cvars.Sound.Name, Cvars.Sound.Kind, Cvars.Sound.Flags, Cvars.Sound.Default, Cvars.Sound.Min, Cvars.Sound.Max));
        Assert.Equal(("cl_volume", CvarKind.Float, CvarFlags.User, 0.8, 0.0, 1.0),
            (Cvars.Volume.Name, Cvars.Volume.Kind, Cvars.Volume.Flags, Cvars.Volume.Default, Cvars.Volume.Min, Cvars.Volume.Max));
        Assert.Equal(("cl_volume_effects", CvarKind.Float, CvarFlags.User, 1.0, 0.0, 1.0),
            (Cvars.VolumeEffects.Name, Cvars.VolumeEffects.Kind, Cvars.VolumeEffects.Flags, Cvars.VolumeEffects.Default, Cvars.VolumeEffects.Min, Cvars.VolumeEffects.Max));
        Assert.Equal(("cl_volume_ui", CvarKind.Float, CvarFlags.User, 1.0, 0.0, 1.0),
            (Cvars.VolumeUi.Name, Cvars.VolumeUi.Kind, Cvars.VolumeUi.Flags, Cvars.VolumeUi.Default, Cvars.VolumeUi.Min, Cvars.VolumeUi.Max));
        Assert.Equal(("cl_sound_voices", CvarKind.Int, CvarFlags.User, 32.0, 4.0, 64.0),
            (Cvars.SoundVoices.Name, Cvars.SoundVoices.Kind, Cvars.SoundVoices.Flags, Cvars.SoundVoices.Default, Cvars.SoundVoices.Min, Cvars.SoundVoices.Max));

        Assert.True(store.Bool(Cvars.Sound));
        Assert.Equal(0.8f, store.Float(Cvars.Volume));
        Assert.Equal(1.0f, store.Float(Cvars.VolumeEffects));
        Assert.Equal(1.0f, store.Float(Cvars.VolumeUi));
        Assert.Equal(32, store.Int(Cvars.SoundVoices));

        foreach (var cvar in new[] { Cvars.Sound, Cvars.Volume, Cvars.VolumeEffects, Cvars.VolumeUi, Cvars.SoundVoices })
        {
            Assert.Contains(cvar, Cvars.All);
            Assert.Same(cvar, store.Find(cvar.Name));
            Assert.Contains("Ours:", cvar.Description, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("cl_sound", "0", 0)]
    [InlineData("cl_sound", "1", 1)]
    [InlineData("cl_sound", "off", 0)]
    [InlineData("cl_sound", "on", 1)]
    [InlineData("cl_volume", "0", 0)]
    [InlineData("cl_volume", "0.5", 0.5)]
    [InlineData("cl_volume", "0.8", 0.8)]
    [InlineData("cl_volume", "1", 1)]
    [InlineData("cl_volume_effects", "0", 0)]
    [InlineData("cl_volume_effects", "0.25", 0.25)]
    [InlineData("cl_volume_effects", "1", 1)]
    [InlineData("cl_volume_ui", "0", 0)]
    [InlineData("cl_volume_ui", "0.75", 0.75)]
    [InlineData("cl_volume_ui", "1", 1)]
    [InlineData("cl_sound_voices", "4", 4)]
    [InlineData("cl_sound_voices", "32", 32)]
    [InlineData("cl_sound_voices", "64", 64)]
    public void Sound_cvars_accept_valid_values_within_bounds(string name, string text, double expected)
    {
        var store = new CvarStore();
        var cvar = store.Find(name)!;
        Assert.True(store.TrySet(cvar, text, out var error), error);
        Assert.Equal(expected, store.Get(cvar));
    }

    [Theory]
    [InlineData("cl_sound", "2")]
    [InlineData("cl_sound", "loud")]
    [InlineData("cl_volume", "-0.01")]
    [InlineData("cl_volume", "1.01")]
    [InlineData("cl_volume", "NaN")]
    [InlineData("cl_volume", "Infinity")]
    [InlineData("cl_volume_effects", "-1")]
    [InlineData("cl_volume_effects", "1.5")]
    [InlineData("cl_volume_ui", "-0.1")]
    [InlineData("cl_volume_ui", "2")]
    [InlineData("cl_sound_voices", "3")]
    [InlineData("cl_sound_voices", "65")]
    [InlineData("cl_sound_voices", "16.5")]
    [InlineData("cl_sound_voices", "0")]
    [InlineData("cl_sound_voices", "NaN")]
    public void Sound_cvars_reject_out_of_range_and_malformed_text(string name, string text)
    {
        var store = new CvarStore();
        var cvar = store.Find(name)!;
        Assert.False(store.TrySet(cvar, text, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Equal(cvar.Default, store.Get(cvar));
    }

    [Fact]
    public void Sound_cvars_reject_out_of_range_and_non_finite_numeric_values()
    {
        var store = new CvarStore();

        Assert.False(store.TrySet(Cvars.Volume, -0.01, out _));
        Assert.False(store.TrySet(Cvars.Volume, 1.01, out _));
        Assert.False(store.TrySet(Cvars.Volume, double.NaN, out _));
        Assert.False(store.TrySet(Cvars.VolumeEffects, double.PositiveInfinity, out _));
        Assert.False(store.TrySet(Cvars.VolumeUi, -1.0, out _));
        Assert.False(store.TrySet(Cvars.SoundVoices, 3, out _));
        Assert.False(store.TrySet(Cvars.SoundVoices, 65, out _));
        Assert.False(store.TrySet(Cvars.SoundVoices, 16.5, out _));

        Assert.Equal(0.8, store.Get(Cvars.Volume));
        Assert.Equal(1.0, store.Get(Cvars.VolumeEffects));
        Assert.Equal(1.0, store.Get(Cvars.VolumeUi));
        Assert.Equal(32, store.Int(Cvars.SoundVoices));
    }

    [Fact]
    public void Sound_cvars_round_trip_through_user_config_and_stay_out_of_world_scope()
    {
        var store = new CvarStore();
        Assert.Equal("// header\n", store.WriteConfig(CvarFlags.User, "header"));

        store.Set(Cvars.Sound, false);
        store.Set(Cvars.Volume, 0.55);
        store.Set(Cvars.VolumeEffects, 0.65);
        store.Set(Cvars.VolumeUi, 0.25);
        store.Set(Cvars.SoundVoices, 16);

        Assert.Empty(store.Export(CvarFlags.World));

        var configText = store.WriteConfig(CvarFlags.User, "Open Corneroids preferences");
        Assert.Contains("cl_sound \"0\"", configText);
        Assert.Contains("cl_volume \"0.55\"", configText);
        Assert.Contains("cl_volume_effects \"0.65\"", configText);
        Assert.Contains("cl_volume_ui \"0.25\"", configText);
        Assert.Contains("cl_sound_voices \"16\"", configText);

        var reloaded = new CvarStore();
        var problems = reloaded.ApplyConfig(configText, CvarFlags.User);
        Assert.Empty(problems);
        Assert.False(reloaded.Bool(Cvars.Sound));
        Assert.Equal(0.55, reloaded.Get(Cvars.Volume), 6);
        Assert.Equal(0.65, reloaded.Get(Cvars.VolumeEffects), 6);
        Assert.Equal(0.25, reloaded.Get(Cvars.VolumeUi), 6);
        Assert.Equal(16, reloaded.Int(Cvars.SoundVoices));

        // Resetting world rules keeps sound preferences; resetting user prefs restores defaults.
        reloaded.ResetAll(CvarFlags.World);
        Assert.False(reloaded.Bool(Cvars.Sound));
        Assert.Equal(0.55, reloaded.Get(Cvars.Volume), 6);

        reloaded.ResetAll(CvarFlags.User);
        Assert.True(reloaded.Bool(Cvars.Sound));
        Assert.Equal(0.8, reloaded.Get(Cvars.Volume), 6);
        Assert.Equal(1.0, reloaded.Get(Cvars.VolumeEffects), 6);
        Assert.Equal(1.0, reloaded.Get(Cvars.VolumeUi), 6);
        Assert.Equal(32, reloaded.Int(Cvars.SoundVoices));
    }

    [Fact]
    public void Sound_slider_deferred_flush_updates_live_and_writes_once()
    {
        var store = new CvarStore();
        var batcher = new SettingsApplyBatcher();
        var flush = new DeferredConfigFlush();
        int writes = 0;
        int notifications = 0;
        bool suppress = false;

        store.Changed += (cvar, _) =>
        {
            notifications++;
            batcher.OnCvarChanged(cvar, () => writes++, () => { }, () => { }, allowConfigWrite: !suppress);
        };

        for (int i = 79; i >= 40; i--)
        {
            double rounded = Math.Clamp(Math.Round(i / 100.0, 2, MidpointRounding.AwayFromZero), Cvars.Volume.Min, Cvars.Volume.Max);
            if (Math.Abs(store.Get(Cvars.Volume) - rounded) <= 1e-9) continue;
            suppress = true;
            try { store.Set(Cvars.Volume, rounded); }
            finally { suppress = false; }
            flush.RecordLiveUpdate(valueChanged: true);
        }

        Assert.Equal(0.4, store.Get(Cvars.Volume), 6);
        Assert.Equal(40, notifications);
        Assert.Equal(0, writes);
        Assert.True(flush.IsDirty);

        Assert.True(flush.Flush(() => writes++));
        Assert.Equal(1, writes);
        Assert.False(flush.Flush(() => writes++));
        Assert.Equal(1, writes);
    }
}
