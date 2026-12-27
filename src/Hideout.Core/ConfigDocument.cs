using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Core;

public enum ConfigKind { Flag, Number, Text, Choice }

public sealed record ConfigEntry(string Id, string Section, string Key, ConfigKind Kind, string Value)
{
    public string? Description { get; init; }
    public string? Default { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public IReadOnlyList<string> Choices { get; init; } = [];
    internal int Start { get; init; }
    internal int Length { get; init; }
    internal bool InArray { get; init; }
    /// <summary>Bereiche über dem Wert, von außen nach innen.</summary>
    public IReadOnlyList<string> Path { get; init; } = [];

    // Lesbare Fassung, siehe ModLabels
    public string? Title { get; init; }
    public string Area { get; init; } = "";
    public string? Group { get; init; }
    /// <summary>Anzeigetexte zu <see cref="Choices"/>.</summary>
    public IReadOnlyDictionary<string, string>? Names { get; init; }
    /// <summary>Ohne diesen Schalter wirkt im ganzen Bereich nichts.</summary>
    public bool IsMaster { get; init; }
    /// <summary>Interne Kennung, zu der es keinen Namen gibt.</summary>
    public bool IsInternal { get; init; }
    /// <summary>Ganze Zahl verlangt, null heißt unbekannt.</summary>
    public bool? Whole { get; init; }
    public bool Multiline { get; init; }

    public bool IsDefault(string value) => Default is null || Default == value
        || (Kind == ConfigKind.Number && Number(Default, out var standard) && Number(value, out var number) && standard == number);

    /// <summary>Null, wenn der Wert passt, sonst der Grund.</summary>
    public string? Problem(string value) => Kind switch
    {
        ConfigKind.Flag => value is "true" or "false" ? null : "Nur an oder aus",
        ConfigKind.Choice => Choices.Contains(value) ? null : "Kein erlaubter Wert",
        ConfigKind.Number => !Number(value, out var number) ? "Keine gültige Zahl" : Whole == true && !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? "Nur ganze Zahlen" : number < Min || number > Max ? $"Erlaubt: {Min} bis {Max}" : null,
        _ => !Multiline && value.AsSpan().ContainsAny('\r', '\n') ? "Keine Zeilenumbrüche" : null,
    };

    public static bool Number(string text, out double number) =>
        double.TryParse(text, NumberStyles.Float & ~NumberStyles.AllowLeadingWhite & ~NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
}

/// <summary>
/// Liest JSON (auch mit Kommentaren) und BepInEx-Dateien als flache Liste. Beim Speichern wird nur der geänderte Wert
/// ersetzt, Kommentare, Reihenfolge und Formatierung bleiben Byte für Byte erhalten.
/// </summary>
public sealed class ConfigDocument
{
    private readonly byte[] _content;
    private readonly bool _json;
    public List<ConfigEntry> Entries { get; } = [];
    /// <summary>Name des Plugins aus dem Dateikopf von BepInEx.</summary>
    public string? Title { get; private set; }

    private ConfigDocument(byte[] content)
    {
        _content = content;
        var start = content.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        _json = content.Skip(start).FirstOrDefault(c => !char.IsWhiteSpace((char)c)) is (byte)'{' or (byte)'/';
        if (_json) ReadJson(start); else ReadBepInEx(start);
    }

    /// <summary>Ergänzt Angaben zu den Werten. Null blendet einen Wert aus.</summary>
    internal void Refine(Func<ConfigEntry, ConfigEntry?> change)
    {
        var refined = Entries.Select(change).OfType<ConfigEntry>().ToList();
        Entries.Clear();
        Entries.AddRange(refined);
    }

    public static ConfigDocument Parse(string text) => new(Encoding.UTF8.GetBytes(text));

    public static ConfigDocument Load(string path)
    {
        try { return new ConfigDocument(File.ReadAllBytes(path)); }
        catch (JsonException ex) { throw new HideoutException($"{Path.GetFileName(path)} ist kein gültiges JSON: {ex.Message}", ex); }
    }

    public string With(IReadOnlyDictionary<string, string> changes) => Encoding.UTF8.GetString(Apply(changes));

    public void Save(string path, IReadOnlyDictionary<string, string> changes)
    {
        var result = Apply(changes);
        if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(_content)) throw new HideoutException($"{Path.GetFileName(path)} wurde inzwischen von jemand anderem geändert. Bitte neu laden.");
        if (File.Exists(path)) File.Copy(path, path + ".bak", true);
        File.WriteAllBytes(path + ".tmp", result);
        File.Move(path + ".tmp", path, true);
    }

    /// <summary>Werte, die es hier genauso gibt und die in <paramref name="old"/> anders stehen. Listen bleiben außen vor, ihre Plätze verschieben sich zwischen Versionen.</summary>
    public Dictionary<string, string> Adopt(ConfigDocument old)
    {
        var known = old.Entries.Where(entry => !entry.InArray).GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.Last());
        return Entries.Where(entry => !entry.InArray && known.TryGetValue(entry.Id, out var before) && before.Value != entry.Value && entry.Problem(before.Value) is null
                && (before.Kind == entry.Kind || entry.Kind == ConfigKind.Choice))
            .DistinctBy(entry => entry.Id).ToDictionary(entry => entry.Id, entry => known[entry.Id].Value);
    }

    private byte[] Apply(IReadOnlyDictionary<string, string> changes)
    {
        using var output = new MemoryStream(_content.Length + 256);
        var position = 0;
        foreach (var entry in Entries.OrderBy(entry => entry.Start))
        {
            if (!changes.TryGetValue(entry.Id, out var value) || value == entry.Value) continue;
            if (entry.Problem(value) is { } problem) throw new HideoutException($"{entry.Key}: {problem}");
            output.Write(_content, position, entry.Start - position);
            output.Write(Encoding.UTF8.GetBytes(_json && entry.Kind == ConfigKind.Text ? JsonSerializer.Serialize(Breaks(entry.Value, value), Relaxed) : value));
            position = entry.Start + entry.Length;
        }
        output.Write(_content, position, _content.Length - position);
        return output.ToArray();
    }

    // Mods trennen mehrzeilige Listen an ihrer eigenen Art von Zeilenumbruch, das Textfeld liefert die des Systems
    private static string Breaks(string before, string value) => value.Replace("\r\n", "\n") is var plain && before.Contains('\n') && !before.Contains("\r\n") ? plain : plain.Replace("\n", "\r\n");

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void ReadJson(int start)
    {
        var reader = new Utf8JsonReader(_content.AsSpan(start), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true, MaxDepth = 128 });
        string? comment = null;
        var lastEnd = -1;
        // Ebenen: Name und laufender Index, der Index ist -1 bei Objekten
        var path = new List<(string Name, int Index)>();
        string? property = null;
        while (reader.Read())
        {
            var at = start + (int)reader.TokenStartIndex;
            switch (reader.TokenType)
            {
                case JsonTokenType.Comment:
                    var text = reader.GetComment().Trim().Trim('*', '/').Trim();
                    // Steht der Kommentar noch in der Zeile des Werts, gehört er zu ihm
                    if (lastEnd >= 0 && Entries.Count > 0 && !_content.AsSpan(lastEnd, at - lastEnd).Contains((byte)'\n')) Entries[^1] = Entries[^1] with { Description = Entries[^1].Description ?? text };
                    else comment = comment is null ? text : comment + " " + text;
                    break;
                case JsonTokenType.PropertyName: property = reader.GetString(); break;
                case JsonTokenType.StartObject or JsonTokenType.StartArray:
                    path.Add((Name(), reader.TokenType == JsonTokenType.StartArray ? 0 : -1));
                    (property, comment, lastEnd) = (null, null, -1);
                    break;
                case JsonTokenType.EndObject or JsonTokenType.EndArray:
                    path.RemoveAt(path.Count - 1);
                    (comment, lastEnd) = (null, -1);
                    break;
                case JsonTokenType.Null: Name(); (property, comment, lastEnd) = (null, null, -1); break;
                default:
                    var key = Name();
                    var parents = path.Skip(1).Select(level => level.Name).ToList();
                    lastEnd = start + (int)reader.BytesConsumed;
                    var (kind, value) = reader.TokenType switch
                    {
                        JsonTokenType.String => (ConfigKind.Text, reader.GetString()!),
                        JsonTokenType.Number => (ConfigKind.Number, Encoding.UTF8.GetString(reader.ValueSpan)),
                        _ => (ConfigKind.Flag, reader.TokenType == JsonTokenType.True ? "true" : "false"),
                    };
                    Entries.Add(new ConfigEntry(string.Join('/', parents.Append(key)), string.Join(" › ", parents), key, kind, value)
                        { Description = comment, Start = at, Length = lastEnd - at, InArray = path.Any(level => level.Index >= 0), Path = parents, Multiline = kind == ConfigKind.Text });
                    (property, comment) = (null, null);
                    break;
            }
        }

        string Name()
        {
            if (property is not null) return property;
            if (path.Count == 0) return "";
            var level = path[^1];
            path[^1] = level with { Index = level.Index + 1 };
            return $"[{level.Index + 1}]";
        }
    }

    private void ReadBepInEx(int start)
    {
        var section = "";
        var notes = new List<string>();
        for (var position = start; position < _content.Length;)
        {
            var end = Array.IndexOf(_content, (byte)'\n', position);
            var next = end < 0 ? _content.Length : end + 1;
            var line = Encoding.UTF8.GetString(_content, position, (end < 0 ? _content.Length : end) - position).TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.StartsWith('#')) notes.Add(trimmed);
            else if (trimmed.StartsWith('[') && trimmed.EndsWith(']')) { TakeTitle(); section = trimmed[1..^1]; notes.Clear(); }
            else if (trimmed.Length == 0) { TakeTitle(); notes.Clear(); }
            else if (line.IndexOf('=') is > 0 and var equals)
            {
                var raw = line[(equals + 1)..];
                var value = raw.Trim();
                var lead = raw.Length - raw.TrimStart().Length;
                Entries.Add(Describe(section, line[..equals].Trim(), value, notes) with
                    { Start = position + Encoding.UTF8.GetByteCount(line.AsSpan(0, equals + 1 + lead)), Length = Encoding.UTF8.GetByteCount(value) });
                notes.Clear();
            }
            position = next;
        }

        void TakeTitle() => Title ??= notes.Select(note => Regex.Match(note, @"created by plugin (.+?)( v[\d.]+\S*)?$")).FirstOrDefault(match => match.Success)?.Groups[1].Value;
    }

    private static ConfigEntry Describe(string section, string key, string value, List<string> notes)
    {
        string? Note(string label) => notes.Find(note => note.StartsWith("# " + label + ":", StringComparison.Ordinal))?[(label.Length + 3)..].Trim();
        var type = Note("Setting type");
        var multiple = notes.Any(note => note.StartsWith("# Multiple values", StringComparison.Ordinal));
        var choices = multiple ? [] : Note("Acceptable values")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        var range = Regex.Match(Note("Acceptable value range") ?? "", @"^From (\S+) to (\S+)$");
        var kind = type == "Boolean" && value is "true" or "false" ? ConfigKind.Flag
            : choices.Contains(value) ? ConfigKind.Choice
            : type is "Int32" or "Int64" or "UInt32" or "Int16" or "Byte" or "Single" or "Double" or "Decimal" && ConfigEntry.Number(value, out _) ? ConfigKind.Number : ConfigKind.Text;
        // BepInEx schreibt Grenzen in der Sprache des Systems, Werte dagegen immer mit Punkt
        double? Bound(int group) => range.Success && ConfigEntry.Number(range.Groups[group].Value.Replace(',', '.'), out var bound) ? bound : null;
        var description = string.Join(" ", notes.Where(note => note.StartsWith("##")).Select(note => note.TrimStart('#').Trim())).Trim();
        return new ConfigEntry($"{section}/{key}", section, key, kind, value)
        { Description = description.Length == 0 ? null : description, Default = Note("Default value"), Choices = kind == ConfigKind.Choice ? choices : [], Min = Bound(1), Max = Bound(2),
          Whole = type is null || kind != ConfigKind.Number ? null : type is not ("Single" or "Double" or "Decimal"), Path = section.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) };
    }
}

public sealed record ConfigFile(string Group, string Name, string Path)
{
    /// <summary>Ordner der Server-Mod, zu der die Datei gehört.</summary>
    public string? Folder { get; init; }
    public string ShortName => System.IO.Path.GetFileNameWithoutExtension(Name);
    public override string ToString() => $"{Group} · {Name}";
}

public static class ConfigFiles
{
    private const long MaxSize = 1 << 20;
    private static readonly string[] Ignored = ["package.json", "bundles.json"];

    /// <summary>Server-Mods. Ohne <paramref name="all"/> nur, was nach Einstellungen aussieht, viele Mods liefern hunderte Datendateien mit.</summary>
    public static List<ConfigFile> Server(SptInstall install, bool all = false)
    {
        if (!Directory.Exists(install.ServerMods)) return [];
        return Directory.GetDirectories(install.ServerMods).Where(folder => System.IO.Path.GetFileName(folder) != "HideoutControl")
            .SelectMany(folder => Files(folder, "*.json").Concat(Files(folder, "*.jsonc"))
                .Select(file => (file, relative: System.IO.Path.GetRelativePath(folder, file).Replace('\\', '/')))
                .Where(entry => !Ignored.Contains(System.IO.Path.GetFileName(entry.file)) && !entry.file.EndsWith(".deps.json") && !entry.relative.Contains("node_modules/") && !entry.relative.Contains("wwwroot/")
                    && (all || IsSetting(entry.relative)))
                .Select(entry => new ConfigFile(System.IO.Path.GetFileName(folder), entry.relative, entry.file) { Folder = folder }))
            .OrderBy(file => file.Group, StringComparer.OrdinalIgnoreCase).ThenBy(file => file.Name.Count(c => c == '/')).ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Vorlagen mit Standardwerten sehen aus wie Einstellungen, die Mod liest aber ihre Kopie
    private static bool IsSetting(string relative) => !relative.Contains("default", StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(relative, @"config|setting|option|^presets/[^/]+$", RegexOptions.IgnoreCase);

    /// <summary>Client-Mods. BepInEx legt diese Dateien erst beim ersten Spielstart mit der Mod an.</summary>
    public static List<ConfigFile> Client(string root, string group) => Files(System.IO.Path.Combine(root, "BepInEx", "config"), "*.cfg")
        .Select(file => new ConfigFile(group, Title(file), file)).OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static string Title(string file)
    {
        try { return ConfigDocument.Load(file).Title ?? System.IO.Path.GetFileNameWithoutExtension(file); }
        catch (Exception ex) when (ex is IOException or HideoutException) { return System.IO.Path.GetFileNameWithoutExtension(file); }
    }

    private static IEnumerable<string> Files(string folder, string pattern) => !Directory.Exists(folder) ? []
        : Directory.EnumerateFiles(folder, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Where(file => file.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && new FileInfo(file).Length <= MaxSize);
}
