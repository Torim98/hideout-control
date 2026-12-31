using Hideout.Shared;

namespace Hideout.Tests;

public class VoiceAndNameTests
{
    [Fact]
    public void Mikrofon_geht_von_selbst_auf_und_die_Sprechtaste_schaltet_stumm()
    {
        var mic = new OpenMic();
        Assert.False(mic.Step(MicState.Unavailable, 0));
        Assert.True(mic.Step(MicState.Ready, 1));
        Assert.False(mic.Step(MicState.Talking, 1.1));
        Assert.False(mic.Step(MicState.Talking, 300));

        // Sprechtaste gedrückt: Fika beendet das Sprechen
        Assert.False(mic.Step(MicState.Ready, 301)); Assert.True(mic.Muted);
        Assert.False(mic.Step(MicState.Ready, 302));

        // Lange halten spricht nur so lange, kurzes Tippen öffnet wieder
        mic.Step(MicState.Talking, 310);
        Assert.False(mic.Step(MicState.Ready, 313)); Assert.True(mic.Muted);
        mic.Step(MicState.Talking, 320);
        Assert.True(mic.Step(MicState.Ready, 320.2)); Assert.False(mic.Muted);
    }

    [Fact]
    public void Sprachchat_wird_eingeschaltet_ohne_den_Rest_anzufassen()
    {
        Assert.Equal("{\r\n  \"MusicOnRaidEnd\": false,\r\n  \"VoipEnabled\": true\r\n}", VoiceSettings.SwitchOn("{\r\n  \"MusicOnRaidEnd\": false,\r\n  \"VoipEnabled\": false\r\n}"));
        Assert.Equal("{\"VoipEnabled\":true}", VoiceSettings.SwitchOn("{\"VoipEnabled\":true}"));
    }

    [Theory]
    [InlineData(100, 200, 2f)]
    [InlineData(50, 200, 1f)]
    [InlineData(0, 500, 0f)]
    [InlineData(100, 9999, 5f)]
    public void Regler_und_Verstaerkung_ergeben_die_Lautstaerke(int slider, int boost, float gain) => Assert.Equal(gain, VoiceSettings.Gain(slider, boost), 3);

    [Theory]
    [InlineData("# Default value: false\nOpenMic = false\n", true)]
    [InlineData("# Default value: false\r\nOpenMic = false\r\n", true)]
    [InlineData("# Default value: false\nOpenMic = true\n", false)]
    [InlineData("# Default value: true\nOpenMic = false\n", false)]
    [InlineData("[Voice]\n\nOpenMic = false\n", false)]
    public void Nur_die_alte_Vorgabe_wird_auf_offenes_Mikrofon_umgestellt(string config, bool old) => Assert.Equal(old, OpenMic.HasOldDefault(config));

    [Fact]
    public void Nach_Aus_oder_Tod_oeffnet_das_Mikrofon_wieder()
    {
        var mic = new OpenMic();
        mic.Step(MicState.Ready, 0); mic.Step(MicState.Talking, 1);
        Assert.False(mic.Step(MicState.Unavailable, 2));
        Assert.True(mic.Step(MicState.Ready, 3));
    }

    [Fact]
    public void Eigene_Namen_werden_bereinigt_und_ergaenzen_oder_ersetzen()
    {
        var names = BotNameSettings.Parse(" Anna \r\n\r\nBert\nAnna\n<3Die<3\n" + new string('x', 41));
        Assert.Equal(["Anna", "Bert", "<3Die<3"], names);
        var settings = new BotNameSettings { Names = names };
        Assert.Equal(["Bert", "Cleo", "Anna", "<3Die<3"], BotNameSettings.Pool(settings, ["Bert", "Cleo"]));
        Assert.Equal(names, BotNameSettings.Pool(settings with { OnlyOwn = true }, ["Cleo"]));
        Assert.Equal(["Cleo"], BotNameSettings.Pool(new BotNameSettings { OnlyOwn = true }, ["Cleo"]));
        Assert.Empty(System.Text.Json.JsonSerializer.Deserialize<RoundSettings>("""{"botNames":{"names":null}}""", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) is { } old ? RoundLogic.Configure(new RoundState(), old).Settings.BotNames.Names : ["x"]);
    }
}
