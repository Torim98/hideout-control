using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hideout.Core;

public sealed record GameField(string File, string Key, string Group, string Title, ConfigKind Kind, string Fallback, double? Min = null, double? Max = null, double Step = 1, string? Note = null)
{
    public string Id => $"{File}/{Key}";
    public ConfigEntry Entry(string value) => new(Id, Group, Title, Kind, value) { Description = Note, Min = Min, Max = Max };
}

/// <summary>Ordner mit alten Einstellungen.</summary>
public sealed record OldFolder(string Name, string Folder, DateTime Changed);

/// <summary>Ein alter Wert ohne eigenes Bedienelement.</summary>
public sealed record OldValue(string Id, JsonNode? Value, JsonNode? Current);

/// <summary>
/// Spieleinstellungen von SPT. Trotz der Endung .ini ist es JSON. Das Spiel legt die Dateien beim ersten Start in seinem
/// eigenen Format an, vorher gespeicherte Werte warten deshalb und werden beim nächsten Start über Hideout Control eingetragen.
/// </summary>
public sealed class GameSettings(SptInstall install)
{
    /// <summary>Einstellungen der eigenen Client-Mod. BepInEx ergänzt fehlende Werte selbst, die Datei darf also schon vor dem ersten Start entstehen.</summary>
    public const string OwnMod = "io.github.torim98.hideoutcontrol.cfg";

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
        new("Sound.ini", "VoipEnabled", "Sprachchat", "Sprachchat im Raid", ConfigKind.Flag, "true", Note: "Mitspieler hören dich aus deiner Richtung, je nach Entfernung und Wänden. Der Host des Raids muss dafür in Fika „Allow VOIP“ einschalten."),
        new(OwnMod, "Voice/OpenMic", "Sprachchat", "Ohne Sprechtaste sprechen", ConfigKind.Flag, "true", Note: "Dein Mikrofon ist im Raid offen und sendet, sobald du sprichst. Die Sprechtaste (Vorgabe K) schaltet stumm, noch einmal kurz tippen schaltet wieder frei."),
        new("Sound.ini", "VoiceChatVolume", "Sprachchat", "Lautstärke der Mitspieler", ConfigKind.Number, "100", 0, 100),
        new(OwnMod, "Voice/Boost", "Sprachchat", "Verstärkung der Mitspieler (%)", ConfigKind.Number, "200", 50, 500, 10, "Hebt die Stimmen über das hinaus an, was der Regler des Spiels erlaubt. Im Raid mit F12 unter „Hideout Control“ änderbar."),
        new("PostFx.ini", "EnablePostFx", "PostFX", "PostFX an", ConfigKind.Flag, "false"),
        new("PostFx.ini", "Brightness", "PostFX", "Helligkeit", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Saturation", "PostFX", "Sättigung", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Clarity", "PostFX", "Klarheit", ConfigKind.Number, "0", -100, 100),
        new("PostFx.ini", "Colorfulness", "PostFX", "Farbigkeit", ConfigKind.Number, "0", -100, 100),
    ];

    private sealed record Waiting(Dictionary<string, string> Values, JsonObject? Bindings, Dictionary<string, JsonNode?>? Extras = null);

    public string Folder => Path.Combine(install.User, "sptSettings");
    private string PathOf(string file) => file == OwnMod ? Path.Combine(install.Root, "BepInEx", "config", file) : Path.Combine(Folder, file);
    private string WaitingPath => Path.Combine(install.State, "spieleinstellungen.json");
    public bool HasWaiting => File.Exists(WaitingPath);

    /// <summary>Aktuelle Werte. Fehlt ein Feld in einer vorhandenen Datei, kennt diese Spielversion es nicht und es entfällt.</summary>
    public List<ConfigEntry> Load()
    {
        var waiting = CoreJson.Load<Waiting>(WaitingPath)?.Values ?? [];
        var files = Fields.Select(field => field.File).Distinct().ToDictionary(file => file, file => PathOf(file) is var path && File.Exists(path) ? Values(path) : null);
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
    public bool Save(IReadOnlyDictionary<string, string> changes, string? bindingsFrom = null, IEnumerable<OldValue>? extras = null)
    {
        CheckGameClosed();
        var before = CoreJson.Load<Waiting>(WaitingPath);
        var values = before?.Values ?? [];
        foreach (var (id, value) in changes) values[id] = value;
        var more = before?.Extras ?? [];
        foreach (var extra in extras ?? []) more[extra.Id] = extra.Value?.DeepClone();
        CoreJson.Save(WaitingPath, new Waiting(values, bindingsFrom is null ? before?.Bindings : ReadBindings(Resolve(bindingsFrom)), more));
        return ApplyWaiting();
    }

    public bool ApplyWaiting()
    {
        if (CoreJson.Load<Waiting>(WaitingPath) is not { } waiting) return true;
        CheckGameClosed();
        var (values, extras, bindings) = (new Dictionary<string, string>(waiting.Values), new Dictionary<string, JsonNode?>(waiting.Extras ?? []), waiting.Bindings);
        foreach (var file in values.Keys.Concat(extras.Keys).Select(id => id.Split('/')[0]).Append("Control.ini").Distinct().ToList())
        {
            var path = PathOf(file);
            if (file == OwnMod && !File.Exists(path)) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, OwnDefaults()); }
            if (!File.Exists(path)) continue;
            var before = File.ReadAllText(path);
            var own = values.Where(pair => pair.Key.StartsWith(file + "/", StringComparison.Ordinal)).ToDictionary(pair => pair.Key[(file.Length + 1)..], pair => pair.Value);
            var more = extras.Where(pair => pair.Key.StartsWith(file + "/", StringComparison.Ordinal)).ToDictionary(pair => pair.Key[(file.Length + 1)..], pair => pair.Value);
            var text = ConfigDocument.Load(path).With(own);
            if (more.Count > 0 || file == "Control.ini" && bindings is not null)
            {
                var root = JsonNode.Parse(text)!.AsObject();
                foreach (var (key, value) in more) if (root.ContainsKey(key) && Fits(key, value, root[key])) root[key] = value?.DeepClone();
                if (file == "Control.ini" && bindings is not null) { MergeBindings(root, bindings); bindings = null; }
                text = root.ToJsonString(Indented);
            }
            // Eine einzige Sicherung je Durchgang, sonst überschriebe der zweite Schritt den Stand davor
            if (text != before) { File.Copy(path, path + ".bak", true); File.WriteAllText(path + ".tmp", text); File.Move(path + ".tmp", path, true); }
            foreach (var key in own.Keys) values.Remove($"{file}/{key}");
            foreach (var key in more.Keys) extras.Remove($"{file}/{key}");
        }
        if (values.Count == 0 && extras.Count == 0 && bindings is null) { File.Delete(WaitingPath); return true; }
        CoreJson.Save(WaitingPath, new Waiting(values, bindings, extras));
        return false;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    // Verwaltet das Spiel selbst
    private static readonly string[] Internal = ["Version", "InApplyDisplaySettingsProcess"];
    // Leer heißt hier „eigene Einstellungen“ statt einer Voreinstellung
    private static readonly string[] Nullable = ["GraphicsQuality", "SDMode"];

    /// <summary>Ein Wert mit anderem Typ würde dem Spiel die ganze Datei unlesbar machen.</summary>
    private static bool Fits(string key, JsonNode? value, JsonNode? current)
    {
        if (value is null || current is null) return Nullable.Contains(key);
        static string Kind(JsonNode node) => node.GetValueKind() switch { JsonValueKind.True or JsonValueKind.False => "Flag", JsonValueKind.Number => node.ToJsonString().Contains('.') ? "Bruch" : "Ganz", var other => other.ToString() };
        var (from, to) = (Kind(value), Kind(current));
        return from == to || from == "Ganz" && to == "Bruch";
    }

    /// <summary>Alle übrigen einfachen Werte eines alten Ordners, die hier anders stehen. Auflösung und Monitor bleiben außen vor.</summary>
    public List<OldValue> Extras(string folder)
    {
        folder = Resolve(folder);
        var known = Fields.Select(field => field.Id).ToHashSet();
        var result = new List<OldValue>();
        foreach (var file in Fields.Select(field => field.File).Distinct())
        {
            if (ReadObject(Path.Combine(folder, file)) is not { } old) continue;
            var current = ReadObject(Path.Combine(Folder, file));
            foreach (var (key, value) in old)
            {
                if (value is JsonObject or JsonArray || Internal.Contains(key) || known.Contains($"{file}/{key}")) continue;
                if (current is not null && (!current.ContainsKey(key) || !Fits(key, value, current[key]) || Same(value, current[key]))) continue;
                result.Add(new OldValue($"{file}/{key}", value, current?[key]));
            }
        }
        return result;
    }

    /// <summary>Tastenbelegungen, die sich durch die Übernahme ändern. Ohne vorhandene Belegung null.</summary>
    public int? ChangedBindings(string folder)
    {
        if (ReadBindings(Resolve(folder)) is not { } old || ReadObject(Path.Combine(Folder, "Control.ini")) is not { } root) return null;
        return MergeBindings(root, old);
    }

    private static bool Same(JsonNode? one, JsonNode? two) => JsonNode.DeepEquals(one, two);
    private static JsonObject? ReadObject(string path) => File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;

    /// <summary>Alte Spieleinstellungen: ganze SPT-Installationen auf den Laufwerken und Sicherungen in AppData, neueste zuerst.</summary>
    public static List<OldFolder> FindOld(string? except = null)
    {
        var result = new List<OldFolder>();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Battlestate Games", "Escape from Tarkov", "Settings");
        if (Directory.Exists(root)) foreach (var folder in Directory.GetDirectories(root).Prepend(root)) if (Describe(folder, folder == root ? "Original-EFT" : Path.GetFileName(folder)) is { } found) result.Add(found);
        var starts = OperatingSystem.IsWindows() ? DriveInfo.GetDrives().Where(drive => drive is { DriveType: DriveType.Fixed, IsReady: true }).Select(drive => drive.RootDirectory.FullName) : [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];
        foreach (var start in starts) result.AddRange(FindInstalls(start, except));
        return result.OrderByDescending(old => old.Changed).ToList();
    }

    /// <summary>Sucht bis drei Ebenen tief, unterhalb der ersten nur in Ordnern, die nach Spielen klingen.</summary>
    public static List<OldFolder> FindInstalls(string start, string? except = null, int depth = 3)
    {
        var result = new List<OldFolder>();
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        List<string> folders;
        try { folders = Directory.EnumerateDirectories(start, "*", options).ToList(); } catch (IOException) { return result; }
        foreach (var folder in folders)
        {
            if (except is not null && Path.GetFullPath(folder).Equals(Path.GetFullPath(except), StringComparison.OrdinalIgnoreCase)) continue;
            if (Resolve(folder) is var settings && settings != folder) { if (Describe(settings, "SPT " + (OldVersion(folder) ?? Path.GetFileName(folder))) is { } found) result.Add(found); }
            else if (depth > 1 && System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(folder), "spt|aki|eft|tarkov|game|spiel", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) result.AddRange(FindInstalls(folder, except, depth - 1));
        }
        return result;
    }

    private static OldFolder? Describe(string folder, string name) => new FileInfo(Path.Combine(folder, "Control.ini")) is { Exists: true } file ? new OldFolder(name, folder, file.LastWriteTime) : null;

    private static string? OldVersion(string root)
    {
        foreach (var data in new[] { "SPT_Data", "Aki_Data" })
            try { if (ReadObject(Path.Combine(root, data, "Server", "configs", "core.json")) is { } core && (core["sptVersion"] ?? core["akiVersion"]) is { } version) return version.ToString(); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { /* dann eben der Ordnername */ }
        return null;
    }

    /// <summary>Nimmt auch den SPT-Ordner selbst an, die Einstellungen liegen je nach Version woanders.</summary>
    public static string Resolve(string folder) => new[] { Path.Combine("user", "sptSettings"), Path.Combine("user", "sptsettings"), Path.Combine("SPT_Runtime", "user", "sptSettings") }
        .Select(part => Path.Combine(folder, part)).FirstOrDefault(path => File.Exists(Path.Combine(path, "Control.ini"))) ?? folder;

    /// <summary>Bekannte Werte aus einem alten Ordner. Unpassende Werte fallen weg.</summary>
    public static Dictionary<string, string> ReadOld(string folder)
    {
        folder = Resolve(folder);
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

    private static string OwnDefaults() => string.Join("\n", Fields.Where(field => field.File == OwnMod).Select(field => (Path: field.Key.Split('/'), field.Fallback)).GroupBy(field => field.Path[0])
        .Select(section => $"[{section.Key}]\n\n{string.Concat(section.Select(field => $"{field.Path[1]} = {field.Fallback}\n"))}"));

    private static Dictionary<string, string> Values(string path) => ConfigDocument.Load(path).Entries.Where(entry => entry.Section.Length == 0 || path.EndsWith(".cfg", StringComparison.Ordinal))
        .Select(entry => (Key: entry.Section.Length == 0 ? entry.Key : entry.Id, entry.Value)).DistinctBy(entry => entry.Key).ToDictionary(entry => entry.Key, entry => entry.Value);

    private static JsonObject? ReadBindings(string folder)
    {
        var path = Path.Combine(folder, "Control.ini");
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return null;
        var result = new JsonObject();
        foreach (var list in new[] { "keyBindings", "axisBindings" }) if (root[list] is JsonArray items) result[list] = items.DeepClone();
        return result.Count == 0 ? null : result;
    }

    /// <summary>Übernimmt Tasten samt Druckart (Press, Continuous, …) nur für Aktionen, die es noch gibt. Neue Aktionen behalten ihre Vorgabe.</summary>
    /// <returns>Zahl der geänderten Aktionen.</returns>
    private static int MergeBindings(JsonObject root, JsonObject bindings)
    {
        var changed = 0;
        foreach (var (list, name, keys) in new[] { ("keyBindings", "keyName", "variants"), ("axisBindings", "axisName", "pairs") })
        {
            var old = (bindings[list] as JsonArray ?? []).OfType<JsonObject>().Where(item => item[name] is not null && item[keys] is not null).GroupBy(item => item[name]!.ToString()).ToDictionary(group => group.Key, group => group.First());
            foreach (var item in (root[list] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (item[name]?.ToString() is not { } action || !old.TryGetValue(action, out var before)) continue;
                var different = false;
                foreach (var part in new[] { keys, "pressType" })
                    if (item[part] is { } current && before[part] is { } value && !Same(current, value)) { item[part] = value.DeepClone(); different = true; }
                if (different) changed++;
            }
        }
        return changed;
    }

    /// <summary>Das Spiel schreibt seine Einstellungen beim Beenden zurück und würde Änderungen überschreiben.</summary>
    public static void CheckGameClosed()
    {
        var running = Process.GetProcessesByName("EscapeFromTarkov");
        foreach (var process in running) process.Dispose();
        if (running.Length > 0) throw new HideoutException("Bitte zuerst das Spiel schließen, sonst überschreibt es die Einstellungen beim Beenden");
    }
}
