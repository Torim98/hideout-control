using System.Text.Json.Nodes;
using Hideout.Core;

namespace Hideout.Tests;

public class SettingsTests
{
    private const string Json = "// Kopf\r\n{\r\n  \"fov\": 75, // Blickfeld\r\n  /* Tausch */\r\n  \"showBarter\": true,\r\n  \"name\": \"Größe \\\"A\\\"\",\r\n  \"tief\": { \"werte\": [1, 2.50, 3,], \"leer\": null },\r\n}\r\n";
    private const string Cfg = "## Settings file was created by plugin FOV Fix v2.1\n## Plugin GUID: x\n\n[1. Allgemein]\n\n## Höhe des Werts\n# Setting type: Int32\n# Default value: 75\n# Acceptable value range: From 1 to 150\nFOV Max = 75\n\n# Setting type: Boolean\n# Default value: true\nAn = true\n\n# Setting type: Stufe\n# Default value: Low\n# Acceptable values: Low, High\nQualität = Low\n\n# Setting type: KeyboardShortcut\n# Default value: \nTaste = \n";

    [Fact]
    public void Json_aendert_nur_den_einen_Wert()
    {
        var document = ConfigDocument.Parse(Json);
        Assert.Equal(["fov", "showBarter", "name", "tief/werte/[1]", "tief/werte/[2]", "tief/werte/[3]"], document.Entries.Select(entry => entry.Id));
        Assert.Equal(("Blickfeld", "Tausch"), (document.Entries[0].Description, document.Entries[1].Description));
        Assert.Equal(Json, document.With(new Dictionary<string, string>()));
        Assert.Equal(Json.Replace(": true", ": false").Replace("2.50", "9").Replace("Größe \\\"A\\\"", "ä\\\\b"), document.With(new Dictionary<string, string> { ["showBarter"] = "false", ["tief/werte/[2]"] = "9", ["name"] = "ä\\b" }));
        Assert.Throws<HideoutException>(() => document.With(new Dictionary<string, string> { ["fov"] = "75; x" }));
        Assert.Throws<HideoutException>(() => document.With(new Dictionary<string, string> { ["fov"] = "NaN" }));
    }

    [Fact]
    public void BepInEx_kennt_Typ_Bereich_und_Auswahl()
    {
        var document = ConfigDocument.Parse(Cfg);
        Assert.Equal("FOV Fix", document.Title);
        Assert.Equal([ConfigKind.Number, ConfigKind.Flag, ConfigKind.Choice, ConfigKind.Text], document.Entries.Select(entry => entry.Kind));
        Assert.Equal((1, 150, "75", "Höhe des Werts"), (document.Entries[0].Min, document.Entries[0].Max, document.Entries[0].Default, document.Entries[0].Description));
        var changed = document.With(new Dictionary<string, string> { ["1. Allgemein/FOV Max"] = "90", ["1. Allgemein/Qualität"] = "High", ["1. Allgemein/Taste"] = "F6" });
        Assert.Equal(Cfg.Replace("FOV Max = 75", "FOV Max = 90").Replace("Qualität = Low", "Qualität = High").Replace("Taste = \n", "Taste = F6\n"), changed);
        Assert.Throws<HideoutException>(() => document.With(new Dictionary<string, string> { ["1. Allgemein/FOV Max"] = "151" }));
        Assert.Throws<HideoutException>(() => document.With(new Dictionary<string, string> { ["1. Allgemein/Qualität"] = "Ultra" }));
    }

    [Fact]
    public void Alte_Datei_uebernimmt_nur_Passendes()
    {
        var adopted = ConfigDocument.Parse(Cfg).Adopt(ConfigDocument.Parse(Cfg.Replace("FOV Max = 75", "FOV Max = 90").Replace("Qualität = Low", "Qualität = Weg").Replace("An = true", "Gibtsnicht = true")));
        Assert.Equal([new("1. Allgemein/FOV Max", "90")], adopted);
        Assert.Equal(["fov"], ConfigDocument.Parse(Json).Adopt(ConfigDocument.Parse(Json.Replace("75", "90").Replace("2.50", "7"))).Keys);
    }

    [Fact]
    public void Speichern_erkennt_fremde_Aenderung()
    {
        using var temp = new TempFolder();
        var path = temp.File("a.json", Json);
        var document = ConfigDocument.Load(path);
        document.Save(path, new Dictionary<string, string> { ["fov"] = "90" });
        Assert.Contains("\"fov\": 90, // Blickfeld", File.ReadAllText(path));
        Assert.Equal(Json, File.ReadAllText(path + ".bak"));
        Assert.Throws<HideoutException>(() => document.Save(path, new Dictionary<string, string> { ["fov"] = "91" }));
    }

    [Fact]
    public void Grenzen_mit_Komma_und_ganze_Zahlen()
    {
        var document = ConfigDocument.Parse("[A | B]\n\n# Setting type: Single\n# Default value: 1\n# Acceptable value range: From 0,5 to 1,5\nScale = 1\n\n# Setting type: Int32\n# Default value: 5\nZahl = 5\n");
        Assert.Equal((0.5, 1.5, false), (document.Entries[0].Min, document.Entries[0].Max, document.Entries[0].Whole));
        Assert.Null(document.Entries[0].Problem("1.25"));
        Assert.Equal("Nur ganze Zahlen", document.Entries[1].Problem("5.5"));
        Assert.True(document.Entries[0].IsDefault("1.0"));
    }

    [Theory]
    [InlineData("BadItemPerSlotMaxValue", "Bad item per slot max value")]
    [InlineData("enableUSECOnly", "Enable USEC only")]
    [InlineData("Health_blacked", "Health blacked")]
    [InlineData("IL2CPP", "IL2CPP")]
    [InlineData("tier1Chance", "Tier1 chance")]
    [InlineData("Show Feed", "Show Feed")]
    public void Schluessel_werden_lesbar(string key, string title) => Assert.Equal(title, ModLabels.Humanize(key));

    [Fact]
    public void Beschriftung_aendert_nur_die_Anzeige()
    {
        const string preset = "{\"PresetVersion\":50,\"Raids\":{\"EnableRaids\":false,\"Season\":2,\"RaidEvents\":{\"KillaFactory\":true}},\"Bots\":{\"Boss\":{\"ArmorMin\":85}},\"Namen\":\"a\\r\\nb\"}";
        var document = ConfigDocument.Parse(preset);
        ModLabels.Apply(document, "[SVM] Server Value Modifier", _ => null);
        var entries = document.Entries.ToDictionary(entry => entry.Id);
        Assert.False(entries.ContainsKey("PresetVersion"));
        Assert.True(entries["Raids/EnableRaids"].IsMaster);
        Assert.Equal((ConfigKind.Choice, "Winter"), (entries["Raids/Season"].Kind, entries["Raids/Season"].Names!["2"]));
        Assert.Equal(("Raids", "Ereignisse", "Killa auf Factory"), (entries["Raids/RaidEvents/KillaFactory"].Area, entries["Raids/RaidEvents/KillaFactory"].Group, entries["Raids/RaidEvents/KillaFactory"].Title));
        Assert.Equal(("Bots und Bosse", "Haltbarkeit: Boss", "Rüstung von"), (entries["Bots/Boss/ArmorMin"].Area, entries["Bots/Boss/ArmorMin"].Group, entries["Bots/Boss/ArmorMin"].Title));
        Assert.Equal(preset.Replace("\"Season\":2", "\"Season\":3").Replace("a\\r\\nb", "a\\r\\nc"), document.With(new Dictionary<string, string> { ["Raids/Season"] = "3", ["Namen"] = "a\nc" }));
    }

    [Fact]
    public void Listen_und_Kennungen_bekommen_Namen()
    {
        const string id = "5447a9cd4bdc2dbd208b4567";
        var document = ConfigDocument.Parse($$"""{"oben":[{"uid":"66a259bc0080c7eb925db101","name":"Jacke"}],"waffen":{"{{id}}":5},"ziel":"{{id}}"}""");
        ModLabels.Apply(document, "x", known => known == id ? "M4A1" : null);
        Assert.Equal(("Jacke", true), (document.Entries[0].Group, document.Entries[0].IsInternal));
        Assert.Equal("M4A1", document.Entries[2].Title);
        Assert.Equal(("M4A1", false), (document.Entries[3].Description, document.Entries[3].IsInternal));
    }

    [Fact]
    public void Spieleinstellungen_warten_auf_den_ersten_Start()
    {
        using var temp = new TempFolder();
        var game = new GameSettings(new SptInstall(temp.Path));
        temp.File("alt/Control.ini", """{"MouseSensitivity":0.7,"keyBindings":[{"keyName":"Jump","variants":[{"keyCode":["J"]}]},{"keyName":"Weg","variants":[]}]}""");
        temp.File("alt/Game.ini", """{"FieldOfView":75,"HeadBobbing":9}""");
        var old = GameSettings.ReadOld(Path.Combine(temp.Path, "alt"));
        Assert.Equal(2, old.Count);
        Assert.False(game.Save(old, Path.Combine(temp.Path, "alt")));
        Assert.Equal("0.7", game.Load().Single(entry => entry.Id == "Control.ini/MouseSensitivity").Value);

        temp.File("SPT_Runtime/user/sptSettings/Control.ini", """{"Version":5,"MouseSensitivity":0.5,"keyBindings":[{"keyName":"Jump","variants":[{"keyCode":["Space"]}]},{"keyName":"Neu","variants":[{"keyCode":["N"]}]}]}""");
        Assert.False(game.ApplyWaiting());
        temp.File("SPT_Runtime/user/sptSettings/Game.ini", """{"Version":2,"FieldOfView":60}""");
        Assert.True(game.ApplyWaiting());
        Assert.False(game.HasWaiting);
        var control = JsonNode.Parse(File.ReadAllText(Path.Combine(game.Folder, "Control.ini")))!;
        Assert.Equal((5, 0.7, "J", "N"), (control["Version"]!.GetValue<int>(), control["MouseSensitivity"]!.GetValue<double>(), control["keyBindings"]![0]!["variants"]![0]!["keyCode"]![0]!.ToString(), control["keyBindings"]![1]!["variants"]![0]!["keyCode"]![0]!.ToString()));
        Assert.Equal(2, control["keyBindings"]!.AsArray().Count);
        Assert.Equal("""{"Version":2,"FieldOfView":75}""", File.ReadAllText(Path.Combine(game.Folder, "Game.ini")));
        Assert.DoesNotContain(game.Load(), entry => entry.Id == "Game.ini/HeadBobbing");
    }

    [Fact]
    public void Sprachchat_schreibt_ins_Spiel_und_in_die_eigene_Mod()
    {
        using var temp = new TempFolder();
        var game = new GameSettings(new SptInstall(temp.Path));
        temp.File("SPT_Runtime/user/sptSettings/Sound.ini", """{"VoipEnabled":false,"VoiceChatVolume":100}""");
        const string mic = GameSettings.OwnMod + "/Voice/OpenMic";
        Assert.Equal("true", game.Load().Single(entry => entry.Id == mic).Value);
        Assert.True(game.Save(new Dictionary<string, string> { [mic] = "true", ["Sound.ini/VoipEnabled"] = "true" }));
        Assert.Equal("""{"VoipEnabled":true,"VoiceChatVolume":100}""", File.ReadAllText(Path.Combine(game.Folder, "Sound.ini")));
        var path = Path.Combine(temp.Path, "BepInEx", "config", GameSettings.OwnMod);
        Assert.Equal("[Voice]\n\nOpenMic = true\nBoost = 200\n", File.ReadAllText(path));
        Assert.Equal("true", game.Load().Single(entry => entry.Id == mic).Value);

        // So schreibt BepInEx die Datei nach dem Spielstart
        File.WriteAllText(path, "[Voice]\n\n## Ohne Taste\n# Setting type: Boolean\n# Default value: false\nOpenMic = true\n\n");
        Assert.True(game.Save(new Dictionary<string, string> { [mic] = "false" }));
        Assert.Contains("# Default value: false\nOpenMic = false\n", File.ReadAllText(path));
    }

    [Fact]
    public void Alte_Einstellungen_kommen_vollstaendig_mit()
    {
        using var temp = new TempFolder();
        var game = new GameSettings(new SptInstall(Path.Combine(temp.Path, "neu")));
        temp.File("Games/Alt/SPT_Data/Server/configs/core.json", """{"sptVersion":"3.9.8"}""");
        temp.File("Games/Alt/user/sptsettings/Control.ini", """{"Version":3,"keyBindings":[{"keyName":"Sprint","variants":[{"keyCode":["LeftShift"]}],"pressType":"Continuous"},{"keyName":"LeanLockLeft","variants":[{"keyCode":["Q"]}],"pressType":"Press"},{"keyName":"Gleich","variants":[],"pressType":"Press"}]}""");
        temp.File("Games/Alt/user/sptsettings/Graphics.ini", """{"Version":5,"Stored":[],"GraphicsQuality":null,"TextureQuality":2,"Ssao":"FastPerformance","LodBias":4.0,"FSRMode":"Off","ShadowDistance":20.0,"SSR":3}""");
        temp.File("neu/SPT_Runtime/user/sptSettings/Control.ini", """{"Version":4,"keyBindings":[{"keyName":"Sprint","variants":[{"keyCode":["LeftShift"]}],"pressType":"Press"},{"keyName":"LeanLockLeft","variants":[{"keyCode":["Q"]}],"pressType":"Continuous"},{"keyName":"Gleich","variants":[],"pressType":"Press"},{"keyName":"Neu","variants":[],"pressType":"Release"}]}""");
        const string graphics = """{"Version":9,"Stored":[{"Index":0}],"GraphicsQuality":0,"TextureQuality":1,"Ssao":"Off","LodBias":2.0,"ShadowDistance":40.0,"SSR":"Low"}""";
        temp.File("neu/SPT_Runtime/user/sptSettings/Graphics.ini", graphics);

        var old = Assert.Single(GameSettings.FindInstalls(temp.Path, Path.Combine(temp.Path, "neu")));
        Assert.Equal("SPT 3.9.8", old.Name);
        var folder = Path.Combine(temp.Path, "Games", "Alt");
        Assert.Equal(2, game.ChangedBindings(folder));
        var extras = game.Extras(folder);
        Assert.Equal(["GraphicsQuality", "TextureQuality", "Ssao", "ShadowDistance"], extras.Select(extra => extra.Id.Split('/')[1]));

        Assert.True(game.Save(GameSettings.ReadOld(folder), folder, extras.Where(extra => !extra.Id.EndsWith("Ssao"))));
        var control = JsonNode.Parse(File.ReadAllText(Path.Combine(game.Folder, "Control.ini")))!;
        Assert.Equal(["Continuous", "Press", "Press", "Release"], control["keyBindings"]!.AsArray().Select(item => item!["pressType"]!.ToString()));
        var written = JsonNode.Parse(File.ReadAllText(Path.Combine(game.Folder, "Graphics.ini")))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"Version":9,"Stored":[{"Index":0}],"GraphicsQuality":null,"TextureQuality":2,"Ssao":"Off","LodBias":4.0,"ShadowDistance":20.0,"SSR":"Low"}"""), written), written.ToJsonString());
        Assert.Equal(graphics, File.ReadAllText(Path.Combine(game.Folder, "Graphics.ini.bak")));
        Assert.Equal(0, game.ChangedBindings(folder));
    }

    [Fact]
    public async Task Profile_wipen_und_loeschen_mit_Backup()
    {
        using var temp = new TempFolder();
        const string id = "6789abcdef0123456789abcd", other = "0123456789abcdef01234567";
        temp.File($"SPT_Runtime/user/profiles/{id}.json", """{"info":{"id":"6789abcdef0123456789abcd","username":"tom","wipe":false,"edition":"Standard","totalInGame":7200},"characters":{"pmc":{"Info":{"Nickname":"Jäger","Level":12,"Side":"Usec"},"Zahl":1.50}}}""");
        temp.File($"SPT_Runtime/user/profiles/{other}.json", "kaputt");
        temp.File($"SPT_Runtime/user/profiles/{id}-corrupt.json");
        var backups = new BackupService(new SptInstall(temp.Path), Path.Combine(temp.Path, "backups"), 5);
        var service = new ProfileService(new SptInstall(temp.Path), 6998, backups);
        Assert.Equal(2, service.List().Count);
        var profile = service.List().Single(entry => entry.Id == id);
        Assert.Equal(("Jäger", 12, "Standard", false, 2.0), (profile.Name, profile.Level, profile.Edition, profile.WipePending, profile.Played.TotalHours));
        Assert.True(service.List().Single(entry => entry.Id == other).Broken);

        await service.Wipe([id]);
        Assert.True(service.List().Single(entry => entry.Id == id).WipePending);
        var text = File.ReadAllText(Path.Combine(temp.Path, "SPT_Runtime/user/profiles", id + ".json"));
        Assert.Contains("1.50", text); Assert.Contains("Jäger", text);
        await service.Delete(other);
        Assert.Single(service.List());
        Assert.Equal(2, backups.List().Count);
        await Assert.ThrowsAsync<HideoutException>(() => service.Delete("../../x"));
    }

    [Fact]
    public void Eigene_Modliste_bleibt_getrennt_vom_Katalog()
    {
        List<CatalogMod> catalog = [new("Fika", 1, null, true, false, null, []), new("SAIN", 2, null, false, false, null, [])];
        var changes = new CatalogChanges { Hidden = ["Fika", "SAIN"], Added = [new("Neu", 9, null, false, false, null, [])], Optional = new() { ["Neu"] = true } };
        var list = changes.Apply(catalog);
        Assert.Equal(["Fika", "Neu"], list.Select(mod => mod.Name));
        Assert.True(list[1].Optional);
        var real = ReadinessService.Catalog().First(mod => !mod.Required && mod.ForgeId is not null);
        var removed = new CatalogChanges().Remove(real);
        Assert.DoesNotContain(removed.Apply(ReadinessService.Catalog()), mod => mod.Name == real.Name);
        Assert.Contains(removed.Add(new ForgeMod(real.ForgeId!.Value, "Anders", null, null, null, null, null, null)).Apply(ReadinessService.Catalog()), mod => mod.Name == real.Name);
    }

    [Fact]
    public async Task Verbindungstest_nennt_die_Stufe()
    {
        var invite = new Invite("S", "https://127.0.0.1:6997", "k", new string('A', 64));
        Assert.Contains("läuft gerade kein Server", (await ConnectionTest.Player(invite)).Text);
        using var temp = new TempFolder();
        Assert.True((await ConnectionTest.Host(new SptInstall(temp.Path), 6997, "127.0.0.1")).ServerOff);

        // Nimmt an und schweigt, wie ein Server mitten im Start
        var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 6997);
        silent.Start();
        try { Assert.Contains("antwortet aber nicht", (await ConnectionTest.Player(invite)).Text); }
        finally { silent.Stop(); }
    }

    [Fact]
    public void Einladung_traegt_das_Netzwerk_und_alte_Codes_gelten_weiter()
    {
        var invite = new Invite("S", "https://10.147.18.2:6969", "k", new string('A', 64), "0123456789abcdef");
        Assert.Equal(invite, Invite.Decode(invite.Encode()));
        Assert.Throws<HideoutException>(() => Invite.Decode((invite with { Network = "0123456789abcdef\" & calc" }).Encode()));
        var old = "HC1-" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($$"""{"Name":"S","Url":"https://10.0.0.1:1","Key":"k","Fingerprint":"{{new string('A', 64)}}"}""")).TrimEnd('=');
        Assert.Null(Invite.Decode(old).Network);
        var network = new ZeroTierNetwork(null, "10.147.18.217", 24);
        Assert.True(network.Contains("10.147.18.3")); Assert.False(network.Contains("10.147.19.3")); Assert.False(network.Contains("host.example"));
        Assert.Null(ZeroTier.Find("0123456789abcdef", "10.147.18.3", [network with { Id = "ffffffffffffffff" }]));
        Assert.NotNull(ZeroTier.Find("0123456789abcdef", "10.147.18.3", [network]));
        var card = network with { Id = "0123456789abcdef" };
        Assert.Equal([card], ZeroTier.Distinct([card with { Address = null, Prefix = 0 }, card, card with { Address = null, Prefix = 0 }]));
    }
}
