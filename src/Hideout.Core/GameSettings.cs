using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hideout.Core;

public sealed record GameField(string File, string Key, string Group, string Title, ConfigKind Kind, string Fallback, double? Min = null, double? Max = null, double Step = 1, string? Note = null)
{
    public string Id => $"{File}/{Key}";
    public ConfigEntry Entry(string value) => new(Id, Group, Title, Kind, value) { Description = Note, Min = Min, Max = Max };
}

/// <summary>
/// Spieleinstellungen von SPT. Trotz der Endung .ini ist es JSON. Das Spiel legt die Dateien beim ersten Start in seinem
/// eigenen Format an, vorher gespeicherte Werte warten deshalb und werden beim nächsten Start über Hideout Control eingetragen.
/// </summary>
public sealed class GameSettings(SptInstall install)
{
    public static readonly GameField[] Fields =
    [
        new("Control.ini", "MouseSensitivity", "Maus", "Empfindlichkeit", ConfigKind.Number, "0.5", 0.01, 5, 0.01),
        new("Control.ini", "MouseAimingSensitivity", "Maus", "Empfindlichkeit beim Zielen", ConfigKind.Number, "0.5", 0.01, 5, 0.01),
        new("Control.ini", "DoubleClickTimeout", "Maus", "Zeit für Doppelklick", ConfigKind.Number, "0.3", 0.1, 1, 0.05),
        new("Control.ini", "InvertedXAxis", "Maus", "X-Achse umkehren", ConfigKind.Flag, "false"),
        new("Control.ini", "InvertedYAxis", "Maus", "Y-Achse umkehren", ConfigKind.Flag, "false"),
        new("Game.ini", "FieldOfView", "Sicht", "Sichtfeld (FOV)", ConfigKind.Number, "60", 50, 75, 1, "Das Spiel selbst erlaubt höchstens 75. Mehr geht nur mit einer FOV-Mod."),
        new("Game.ini", "HeadBobbing", "Sicht", "Kopfwackeln", ConfigKind.Number, "0.2", 0.2, 1, 0.1),
        new("Game.ini", "MalfunctionVisability", "Sicht", "Ladehemmungen anzeigen", ConfigKind.Flag, "true"),
        new("Game.ini", "AutoEmptyWorkingSet", "Leistung", "Arbeitsspeicher automatisch leeren", ConfigKind.Flag, "false"),
        new("Game.ini", "SetAffinityToLogicalCores", "Leistung", "Nur physische Kerne nutzen", ConfigKind.Flag, "false"),
        new("Graphics.ini", "GameFramerate", "Leistung", "Bildrate im Raid", ConfigKind.Number, "144", 30, 360),
        new("Graphics.ini", "LobbyFramerate", "Leistung", "Bildrate im Menü", ConfigKind.Number, "60", 30, 240),
        new("Graphics.ini", "VSync", "Leistung", "VSync", ConfigKind.Flag, "false"),
        new("Graphics.ini", "OverallVisibility", "Grafik", "Sichtweite", ConfigKind.Number, "1000", 400, 3000, 50),
        new("Graphics.ini", "LodBias", "Grafik", "Objektdetails (LOD)", ConfigKind.Number, "2", 2, 4, 0.25),
        new("Graphics.ini", "Sharpen", "Grafik", "Schärfe", ConfigKind.Number, "0.5", 0, 2, 0.1),
        new("Graphics.ini", "GrassShadow", "Grafik", "Grasschatten", ConfigKind.Flag, "false"),
        new("Graphics.ini", "ChromaticAberrations", "Grafik", "Farbsäume", ConfigKind.Flag, "false"),
        new("Graphics.ini", "Noise", "Grafik", "Bildrauschen", ConfigKind.Flag, "false"),
        new("Graphics.ini", "ZBlur", "Grafik", "Tiefenunschärfe", ConfigKind.Flag, "false"),
        new("Graphics.ini", "HighQualityColor", "Grafik", "Hochwertige Farben", ConfigKind.Flag, "false"),
        new("Sound.ini", "OverallVolume", "Ton", "Gesamt", ConfigKind.Number, "50", 0, 100),
        new("Sound.ini", "InterfaceVolume", "Ton", "Oberfläche", ConfigKind.Number, "50", 0, 100),
        new("Sound.ini", "MusicVolume", "Ton", "Musik", ConfigKind.Number, "0", 0, 100),
        new("Sound.ini", "HideoutVolume", "Ton", "Hideout", ConfigKind.Number, "50", 0, 100),
        new("Sound.ini", "BinauralSound", "Ton", "Räumlicher Klang", ConfigKind.Flag, "false"),
        new("PostFx.ini", "EnablePostFx", "PostFX", "PostFX an", ConfigKind.Flag, "false"),
        new("PostFx.ini", "Brightness", "PostFX", "Helligkeit", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Saturation", "PostFX", "Sättigung", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Clarity", "PostFX", "Klarheit", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Colorfulness", "PostFX", "Farbigkeit", ConfigKind.Number, "0", -100, 100),
    ];

    private sealed record Waiting(Dictionary<string, string> Values, JsonObject? Bindings);

    public string Folder => Path.Combine(install.User, "sptSettings");
    private string WaitingPath => Path.Combine(install.State, "spieleinstellungen.json");
    public bool HasWaiting => File.Exists(WaitingPath);

    /// <summary>Aktuelle Werte. Fehlt ein Feld in einer vorhandenen Datei, kennt diese Spielversion es nicht und es entfällt.</summary>
    public List<ConfigEntry> Load()
    {
        var waiting = CoreJson.Load<Waiting>(WaitingPath)?.Values ?? [];
        var files = Fields.Select(field => field.File).Distinct().ToDictionary(file => file, file => Path.Combine(Folder, file) is var path && File.Exists(path) ? Values(path) : null);
        var result = new List<ConfigEntry>();
        foreach (var field in Fields)
        {
            var current = files[field.File];
            if (current is not null && !current.ContainsKey(field.Key)) continue;
            var entry = field.Entry(waiting.GetValueOrDefault(field.Id) ?? current?[field.Key] ?? field.Fallback);
            // Hat das Spiel selbst einen Wert außerhalb der Grenzen, weichen die Grenzen
            if (ConfigEntry.Number(entry.Value, out var number)) entry = entry with { Min = Math.Min(entry.Min ?? number, number), Max = Math.Max(entry.Max ?? number, number) };
            result.Add(entry);
        }
        return result;
    }

    /// <returns>true, wenn alles schon eingetragen ist, false, wenn Werte auf den ersten Spielstart warten.</returns>
    public bool Save(IReadOnlyDictionary<string, string> changes, string? bindingsFrom = null)
    {
        CheckGameClosed();
        var before = CoreJson.Load<Waiting>(WaitingPath);
        var values = before?.Values ?? [];
        foreach (var (id, value) in changes) values[id] = value;
        CoreJson.Save(WaitingPath, new Waiting(values, bindingsFrom is null ? before?.Bindings : ReadBindings(bindingsFrom)));
        return ApplyWaiting();
    }

    public bool ApplyWaiting()
    {
        if (CoreJson.Load<Waiting>(WaitingPath) is not { } waiting) return true;
        CheckGameClosed();
        var left = new Dictionary<string, string>();
        foreach (var group in waiting.Values.GroupBy(pair => pair.Key.Split('/')[0]))
        {
            var path = Path.Combine(Folder, group.Key);
            if (!File.Exists(path)) { foreach (var (id, value) in group) left[id] = value; continue; }
            var changes = group.ToDictionary(pair => pair.Key[(group.Key.Length + 1)..], pair => pair.Value);
            ConfigDocument.Load(path).Save(path, changes);
        }
        var control = Path.Combine(Folder, "Control.ini");
        var bindings = waiting.Bindings;
        if (bindings is not null && File.Exists(control)) { MergeBindings(control, bindings); bindings = null; }
        if (left.Count == 0 && bindings is null) { File.Delete(WaitingPath); return true; }
        CoreJson.Save(WaitingPath, new Waiting(left, bindings));
        return false;
    }

    /// <summary>Ordner mit alten Spieleinstellungen, auch Unterordner von Hand angelegter Sicherungen.</summary>
    public static List<string> FindOld()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Battlestate Games", "Escape from Tarkov", "Settings");
        return !Directory.Exists(root) ? [] : Directory.GetDirectories(root).Prepend(root).Where(folder => File.Exists(Path.Combine(folder, "Control.ini"))).ToList();
    }

    /// <summary>Bekannte Werte aus einem alten Ordner. Unpassende Werte fallen weg.</summary>
    public static Dictionary<string, string> ReadOld(string folder)
    {
        var result = new Dictionary<string, string>();
        foreach (var group in Fields.GroupBy(field => field.File))
        {
            var path = Path.Combine(folder, group.Key);
            if (!File.Exists(path)) continue;
            var values = Values(path);
            foreach (var field in group) if (values.TryGetValue(field.Key, out var value) && field.Entry(value).Problem(value) is null) result[field.Id] = value;
        }
        return result.Count > 0 ? result : throw new HideoutException("In diesem Ordner liegen keine Tarkov-Einstellungen (Control.ini, Game.ini, …)");
    }

    private static Dictionary<string, string> Values(string path) => ConfigDocument.Load(path).Entries.Where(entry => entry.Section.Length == 0).DistinctBy(entry => entry.Key).ToDictionary(entry => entry.Key, entry => entry.Value);

    private static JsonObject? ReadBindings(string folder)
    {
        var path = Path.Combine(folder, "Control.ini");
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return null;
        var result = new JsonObject();
        foreach (var list in new[] { "keyBindings", "axisBindings" }) if (root[list] is JsonArray items) result[list] = items.DeepClone();
        return result.Count == 0 ? null : result;
    }

    /// <summary>Übernimmt Tasten nur für Aktionen, die es noch gibt. Neue Aktionen behalten ihre Vorgabe.</summary>
    private static void MergeBindings(string control, JsonObject bindings)
    {
        var root = JsonNode.Parse(File.ReadAllText(control))!.AsObject();
        foreach (var (list, name, keys) in new[] { ("keyBindings", "keyName", "variants"), ("axisBindings", "axisName", "pairs") })
        {
            var old = (bindings[list] as JsonArray ?? []).OfType<JsonObject>().Where(item => item[name] is not null && item[keys] is not null).GroupBy(item => item[name]!.ToString()).ToDictionary(group => group.Key, group => group.First());
            foreach (var item in (root[list] as JsonArray ?? []).OfType<JsonObject>())
                if (item[name]?.ToString() is { } action && item[keys] is not null && old.TryGetValue(action, out var before)) item[keys] = before[keys]!.DeepClone();
        }
        File.Copy(control, control + ".bak", true);
        File.WriteAllText(control, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    /// <summary>Das Spiel schreibt seine Einstellungen beim Beenden zurück und würde Änderungen überschreiben.</summary>
    public static void CheckGameClosed()
    {
        var running = Process.GetProcessesByName("EscapeFromTarkov");
        foreach (var process in running) process.Dispose();
        if (running.Length > 0) throw new HideoutException("Bitte zuerst das Spiel schließen, sonst überschreibt es die Einstellungen beim Beenden");
    }
}
