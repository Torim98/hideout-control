using Hideout.Shared;

namespace Hideout.Tests;

public class KeyOverviewTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hideout-keys-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static string Config(string name, string guid, params (string Key, string Value)[] keys) => $"## Settings file was created by plugin {name} v1.2.3\r\n## Plugin GUID: {guid}\r\n\r\n[Tasten]\r\n\r\n"
        + string.Concat(keys.Select(key => $"## Hinweis = mit Gleichheitszeichen\r\n# Setting type: KeyboardShortcut\r\n# Default value: F\r\n{key.Key} = {key.Value}\r\n\r\n")) + "# Setting type: Boolean\r\n# Default value: true\r\nAktiv = true\r\n";

    private List<KeyLine> Read(string? control = null, Func<string, bool>? active = null)
    {
        var ini = Path.Combine(_folder, "Control.ini");
        if (control is not null) File.WriteAllText(ini, control);
        return KeyOverview.Read(_folder, ini, active ?? (_ => true));
    }

    [Fact]
    public void Liest_nur_belegte_Tasten_installierter_Mods()
    {
        File.WriteAllText(Path.Combine(_folder, "a.cfg"), Config("Fika.Core", "com.fika.core", ("Extract Key", "F7"), ("Chat Key", "")));
        File.WriteAllText(Path.Combine(_folder, "b.cfg"), Config("Weg", "weg", ("Taste", "F5")));
        File.WriteAllText(Path.Combine(_folder, "c.cfg"), Config("Neu", "neu", ("Open thing", "M + LeftAlt"), ("Nichts", "None")));
        var lines = Read(active: guid => guid != "weg");
        Assert.Equal([("F1", "Diese Übersicht"), ("F7", "Raid nach Tod oder Ausgang verlassen"), ("Alt + M", "Open thing")], lines.Select(line => (line.Keys, line.Action)));
        Assert.Equal(["Hideout Control", "Fika", "Neu"], lines.Select(line => line.Source));
        Assert.All(lines, line => Assert.Null(line.Clash));
    }

    [Fact]
    public void Doppelbelegung_zaehlt_nur_zwischen_Mods_die_zugleich_wirken()
    {
        File.WriteAllText(Path.Combine(_folder, "a.cfg"), Config("Tyfon.UIFixes", "com.tyfon.uifixes", ("Inspect Shortcut", "I"), ("Rotate Item", "R"), ("Reload Weapon Shortcut", "R"), ("Open Shortcut", "T")));
        File.WriteAllText(Path.Combine(_folder, "b.cfg"), Config("DrakiaXYZ-QuestTracker", "xyz.drakia.questtracker", ("Panel Toggle Key", "I")));
        File.WriteAllText(Path.Combine(_folder, "c.cfg"), Config("Fika.Core", "com.fika.core", ("Chat Key", "K")));
        var lines = Read("""{"keyBindings":[{"keyName":"PushToTalk","variants":[{"keyCode":["K"]},{"keyCode":[]}],"pressType":"Continuous"},{"keyName":"CheckAmmo","variants":[{"keyCode":["T"]}],"pressType":"Press"},{"keyName":"DropBackpack","variants":[{"keyCode":["Z"]}],"pressType":"DoubleClick"},{"keyName":"FoldStock","variants":[{"keyCode":[]}],"pressType":"Press"}]}""");
        Assert.Equal("Quest-Liste ein- und ausblenden (Quest Tracker)", lines.Single(line => line.Action == "Untersuchen").Clash);
        Assert.Equal(["Untersuchen", "Quest-Liste ein- und ausblenden", "Textchat", "Sprechen, bei offenem Mikrofon stumm schalten"], lines.Where(line => line.Clash is not null).Select(line => line.Action).OrderBy(action => action is "Untersuchen" ? 0 : action.StartsWith("Quest") ? 1 : action == "Textchat" ? 2 : 3));
        Assert.Equal("2× Z", lines.Single(line => line.Action == "Rucksack abwerfen").Keys);
        Assert.DoesNotContain(lines, line => line.Action == "Schaft klappen");
    }

    [Fact]
    public void Kaputte_oder_fehlende_Dateien_stoeren_nicht()
    {
        File.WriteAllText(Path.Combine(_folder, "a.cfg"), "Unsinn = \n[");
        Assert.Single(Read("{ kaputt"));
        Assert.Empty(KeyOverview.Read(Path.Combine(_folder, "fehlt"), null, _ => false));
    }

    [Theory]
    [InlineData("LeftControl", "Strg"), InlineData("End", "Ende"), InlineData("Alpha4", "4"), InlineData("Mouse4", "Maustaste 5"), InlineData("F12", "F12"), InlineData("Keypad7", "Num 7")]
    public void Tasten_heissen_wie_auf_der_deutschen_Tastatur(string key, string name) => Assert.Equal(name, KeyOverview.Show([key]));
}
