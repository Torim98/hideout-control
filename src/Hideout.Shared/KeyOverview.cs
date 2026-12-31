using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Shared;

/// <summary>Wo eine Taste wirkt.</summary>
public enum KeyPlace { Everywhere, Raid, Items, Other }

/// <param name="Combo">Tasten in der Schreibweise des Spiels, sortiert. Dient dem Vergleich.</param>
/// <param name="Known">Mit eigener deutscher Beschreibung.</param>
public sealed record KeyLine(string Keys, string Action, string Source, KeyPlace Place, string Combo, bool Known)
{
    /// <summary>Andere Aktionen auf derselben Taste.</summary>
    public string? Clash { get; init; }
}

/// <summary>
/// Sammelt die Tasten der Mods und die unbekannteren von Tarkov aus den Einstellungsdateien. Das Spiel und Hideout Control nutzen dieselbe Liste,
/// sie stimmt deshalb auch nach Änderungen.
/// </summary>
public static class KeyOverview
{
    public const string OwnGuid = "io.github.torim98.hideoutcontrol", OwnSection = "Keys", OwnKey = "Overview", OwnDefault = "F1";
    private const string Tarkov = "Tarkov";

    // Kennung des Plugins und Name der Einstellung. Ohne Text wird die Taste ausgeblendet
    private static readonly Dictionary<string, (string? Action, KeyPlace Place)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [$"{OwnGuid}/{OwnKey}"] = ("Diese Übersicht", KeyPlace.Everywhere),
        ["com.bepis.bepinex.configurationmanager/Show config manager"] = ("Einstellungen aller Mods", KeyPlace.Everywhere),
        ["com.fika.core/Extract Key"] = ("Raid nach Tod oder Ausgang verlassen", KeyPlace.Raid),
        ["com.fika.core/Chat Key"] = ("Textchat", KeyPlace.Raid),
        ["com.fika.core/Ping Button"] = ("Stelle für das Team markieren", KeyPlace.Raid),
        ["com.fika.core/Free Camera Button"] = ("Freie Kamera, falls erlaubt", KeyPlace.Raid),
        ["com.fika.core/Give Up Key"] = ("Aufgeben, wenn du am Boden liegst (halten)", KeyPlace.Raid),
        ["com.lacyway.hanb/Reset Key"] = ("Hängende Hände lösen", KeyPlace.Raid),
        ["xyz.drakia.questtracker/Panel Toggle Key"] = ("Quest-Liste ein- und ausblenden", KeyPlace.Raid),
        ["com.Amanda.Graphics/GraphicsToggle"] = ("Grafik-Mod an und aus", KeyPlace.Raid),
        ["com.fums.satellite/Open the map"] = ("Satellite: Karte im Browser", KeyPlace.Everywhere),
        ["com.fums.satellite/Open the raid history"] = ("Satellite: alte Raids im Browser", KeyPlace.Everywhere),
        ["com.mybutthasarash.dynamicbackpacks/Fill demo key"] = (null, KeyPlace.Other),
        ["VIP.TommySoucy.MoreCheckmarks/Details key"] = ("Wofür braucht man das? (halten)", KeyPlace.Items),
        ["VIP.TommySoucy.MoreCheckmarks/Item page key"] = ("Alles über den Gegenstand", KeyPlace.Items),
        ["com.moddingstatshelper.spt/Key to switch to plain stats"] = ("Werte ohne Vergleich (halten)", KeyPlace.Items),
        ["com.tyfon.uifixes/Highlight Search Box"] = ("Ins Suchfeld springen", KeyPlace.Items),
        ["com.tyfon.uifixes/Inspect Shortcut"] = ("Untersuchen", KeyPlace.Items),
        ["com.tyfon.uifixes/Open Shortcut"] = ("Behälter öffnen", KeyPlace.Items),
        ["com.tyfon.uifixes/Examine/Interact Shortcut"] = ("Prüfen, falten, einschalten", KeyPlace.Items),
        ["com.tyfon.uifixes/Top Up Ammo Shortcut"] = ("Munitionsstapel auffüllen", KeyPlace.Items),
        ["com.tyfon.uifixes/Use Item Shortcut"] = ("Benutzen", KeyPlace.Items),
        ["com.tyfon.uifixes/Use Item (All) Shortcut"] = ("Ganz verbrauchen", KeyPlace.Items),
        ["com.tyfon.uifixes/Reload Weapon Shortcut"] = ("Waffe im Menü nachladen", KeyPlace.Items),
        ["com.tyfon.uifixes/Unload Mag/Ammo Shortcut"] = ("Magazin oder Waffe entladen", KeyPlace.Items),
        ["com.tyfon.uifixes/Install Mod Shortcut"] = ("Anbauteil anbringen", KeyPlace.Items),
        ["com.tyfon.uifixes/Uninstall Mod Shortcut"] = ("Anbauteil abnehmen", KeyPlace.Items),
        ["com.tyfon.uifixes/Unpack Shortcut"] = ("Auspacken", KeyPlace.Items),
        ["com.tyfon.uifixes/Filter by Item Shortcut"] = ("Auf dem Flohmarkt suchen", KeyPlace.Items),
        ["com.tyfon.uifixes/Linked Search Shortcut"] = ("Flohmarkt: passende Teile", KeyPlace.Items),
        ["com.tyfon.uifixes/Required Search Shortcut"] = ("Flohmarkt: Tausch dafür", KeyPlace.Items),
        ["com.tyfon.uifixes/Add Offer Shortcut"] = ("Auf dem Flohmarkt anbieten", KeyPlace.Items),
        ["com.tyfon.uifixes/Pin Item Shortcut"] = ("Anheften", KeyPlace.Items),
        ["com.tyfon.uifixes/Lock Item Shortcut"] = ("Sperren", KeyPlace.Items),
        ["com.tyfon.uifixes/Select All of Type"] = ("Alle gleichen auswählen", KeyPlace.Items),
        ["com.tyfon.uifixes/Transfer to/from Sorting Table"] = ("Zum Sortiertisch und zurück", KeyPlace.Items),
        ["com.tyfon.uifixes/Rotate Item"] = ("Beim Ziehen drehen", KeyPlace.Items),
        ["com.tyfon.uifixes/Selection Box Key"] = ("Mehrere auswählen (ziehen)", KeyPlace.Items),
        ["com.tyfon.uifixes/Snap Window Left shortcut"] = ("Fenster links andocken", KeyPlace.Items),
        ["com.tyfon.uifixes/Snap Window Right shortcut"] = ("Fenster rechts andocken", KeyPlace.Items),
        ["com.tyfon.uifixes/Purchase Dialog ALL Shortcut"] = ("Beim Kauf: alles", KeyPlace.Items),
    };

    // Nur, was man leicht vergisst. Laufen und Schießen stehen hier nicht
    private static readonly (string Name, string Action)[] Game =
    [
        ("PushToTalk", "Sprechen, bei offenem Mikrofon stumm schalten"), ("WatchTimerAndExits", "Restzeit und Ausgänge"), ("CheckAmmo", "Magazin prüfen"), ("CheckChamber", "Patronenlager prüfen"),
        ("CheckFireMode", "Feuermodus prüfen"), ("ChamberUnload", "Patronenlager entladen"), ("UnloadMagazine", "Magazin herausnehmen"), ("ExamineWeapon", "Waffe ansehen, Ladehemmung beheben"), ("FoldStock", "Schaft klappen"),
        ("WeaponMounting", "Waffe auflegen"), ("LeftStance", "Schulter wechseln"), ("NextTacticalDevice", "Modus von Lampe oder Laser"), ("ToggleHeadLight", "Helmlampe"), ("ToggleGoggles", "Visier oder Nachtsicht"), ("DropBackpack", "Rucksack abwerfen"),
    ];

    /// <param name="active">Ob das Plugin mit dieser Kennung noch installiert ist. Alte Einstellungsdateien bleiben sonst ewig liegen.</param>
    public static List<KeyLine> Read(string configFolder, string? controlIni, Func<string, bool> active)
    {
        var lines = new List<KeyLine>();
        if (Directory.Exists(configFolder))
            foreach (var file in Directory.GetFiles(configFolder, "*.cfg"))
                if (Text(file) is { } text) lines.AddRange(Plugin(text, active));
        // Vor dem ersten Start mit dieser Mod steht die Taste noch in keiner Datei
        if (active(OwnGuid) && !lines.Exists(line => line.Source == "Hideout Control")) lines.Add(Line([OwnDefault], $"{OwnGuid}/{OwnKey}", "", "Hideout Control")!);
        if (controlIni is not null && File.Exists(controlIni) && Text(controlIni) is { } bindings) lines.AddRange(Tarkovs(bindings));
        return Clashes(lines).OrderBy(line => line.Place).ThenBy(line => !line.Known).ThenBy(line => line.Source == Tarkov).ThenBy(line => line.Source, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Text(string file)
    {
        try { using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return reader.ReadToEnd(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static List<KeyLine> Plugin(string text, Func<string, bool> active)
    {
        var lines = new List<KeyLine>();
        if (Regex.Match(text, @"^## Plugin GUID: (\S+)", RegexOptions.Multiline) is not { Success: true } id || !active(id.Groups[1].Value)) return lines;
        var name = Regex.Match(text, @"^## Settings file was created by plugin (.+?)(?: v[\d.]+\S*)?\r?$", RegexOptions.Multiline) is { Success: true } title ? title.Groups[1].Value : id.Groups[1].Value;
        var isKey = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("# Setting type:", StringComparison.Ordinal)) isKey = line.EndsWith(" KeyboardShortcut", StringComparison.Ordinal) || line.EndsWith(" KeyCode", StringComparison.Ordinal);
            if (line.StartsWith('#') || line.IndexOf('=') is not (> 0 and var equals)) continue;
            if (isKey && Line(line[(equals + 1)..].Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries), $"{id.Groups[1].Value}/{line[..equals].Trim()}", line[..equals].Trim(), Tidy(name)) is { } found) lines.Add(found);
            isKey = false;
        }
        return lines;
    }

    internal static List<KeyLine> Tarkovs(string json)
    {
        var lines = new List<KeyLine>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var bindings = document.RootElement.GetProperty("keyBindings").EnumerateArray().ToDictionary(binding => binding.GetProperty("keyName").GetString() ?? "", binding => binding);
            foreach (var (name, action) in Game)
            {
                if (!bindings.TryGetValue(name, out var binding)) continue;
                var keys = binding.GetProperty("variants").EnumerateArray().Select(variant => variant.GetProperty("keyCode").EnumerateArray().Select(key => key.GetString() ?? "").ToArray()).FirstOrDefault(keys => keys.Length > 0);
                if (keys is null) continue;
                var twice = binding.TryGetProperty("pressType", out var press) && press.GetString() == "DoubleClick";
                // Doppelt getippt ist eine andere Eingabe als einmal
                lines.Add(new KeyLine((twice ? "2× " : "") + Show(keys), action, Tarkov, KeyPlace.Raid, (twice ? "2×" : "") + Combo(keys), true));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { }
        return lines;
    }

    private static KeyLine? Line(string[] keys, string id, string setting, string source)
    {
        if (keys.Length == 0 || keys is ["None"]) return null;
        if (!Known.TryGetValue(id, out var known)) return new KeyLine(Show(keys), setting, source, KeyPlace.Other, Combo(keys), false);
        return known.Action is null ? null : new KeyLine(Show(keys), known.Action, source, known.Place, Combo(keys), true);
    }

    /// <summary>Doppelt ist eine Taste nur, wenn beides zugleich wirken kann. Innerhalb einer Mod ist es Absicht.</summary>
    private static List<KeyLine> Clashes(List<KeyLine> lines) => lines.ConvertAll(line =>
        line with { Clash = string.Join(", ", lines.Where(other => other.Source != line.Source && other.Combo == line.Combo && Meet(line, other)).Select(other => $"{other.Action} ({other.Source})")) is { Length: > 0 } others ? others : null });

    private static bool Meet(KeyLine a, KeyLine b) => a.Place == b.Place || a.Place is KeyPlace.Everywhere or KeyPlace.Other || b.Place is KeyPlace.Everywhere or KeyPlace.Other
        // Im Raid ist auch das Inventar offen. Tarkov selbst trennt beides, Mods oft nicht
        || a.Source != Tarkov && b.Source != Tarkov;

    private static string Tidy(string plugin) => plugin switch { "Fika.Core" => "Fika", "Fums-Satellite" => "Satellite", "Tyfon.UIFixes" => "UI Fixes", "DrakiaXYZ-QuestTracker" => "Quest Tracker", _ => plugin };

    private static bool IsModifier(string key) => key is "LeftControl" or "RightControl" or "LeftShift" or "RightShift" or "LeftAlt" or "RightAlt" or "AltGr";
    private static string Combo(string[] keys) => string.Join('+', keys.Order(StringComparer.Ordinal));
    /// <summary>„M + LeftAlt“ wird „Alt + M“, so wie man es drückt.</summary>
    public static string Show(string[] keys) => string.Join(" + ", keys.OrderBy(key => !IsModifier(key)).Select(Name));

    private static string Name(string key) => key switch
    {
        "LeftControl" => "Strg", "RightControl" => "Strg rechts", "LeftShift" => "Umschalt", "RightShift" => "Umschalt rechts", "LeftAlt" => "Alt", "RightAlt" or "AltGr" => "Alt Gr",
        "End" => "Ende", "Home" => "Pos1", "Insert" => "Einfg", "Delete" => "Entf", "PageUp" => "Bild auf", "PageDown" => "Bild ab", "Space" => "Leertaste", "Return" => "Eingabe", "Backspace" => "Rücktaste",
        "CapsLock" => "Feststelltaste", "Escape" => "Esc", "SysReq" or "Print" => "Druck", "LeftArrow" => "Pfeil links", "RightArrow" => "Pfeil rechts", "UpArrow" => "Pfeil auf", "DownArrow" => "Pfeil ab",
        "Mouse0" => "Linke Maustaste", "Mouse1" => "Rechte Maustaste", "Mouse2" => "Mausrad", "BackQuote" => "^",
        // Unity nennt die Taste nach dem amerikanischen Layout
        "Semicolon" => "; (rechts neben L)",
        _ when key.StartsWith("Alpha", StringComparison.Ordinal) => key[5..], _ when key.StartsWith("Keypad", StringComparison.Ordinal) => "Num " + key[6..], _ when key.StartsWith("Mouse", StringComparison.Ordinal) => "Maustaste " + (key[5] - '0' + 1),
        _ => key,
    };

    public static string Title(KeyPlace place) => place switch { KeyPlace.Everywhere => "Überall", KeyPlace.Raid => "Im Raid", KeyPlace.Items => "Inventar, mit der Maus auf dem Gegenstand", _ => "Weitere Mods" };
}
