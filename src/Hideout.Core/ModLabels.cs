using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Core;

/// <summary>Namen von Gegenständen, Quests und Händlern aus der Sprachdatei von SPT.</summary>
public sealed class GameNames
{
    private readonly Dictionary<string, string> _names = [];
    public string? this[string id] => _names.GetValueOrDefault(id);
    public static bool IsId(string text) => text.Length == 24 && text.All(char.IsAsciiHexDigitLower);

    public GameNames(SptInstall? install)
    {
        if (install is null) return;
        var folder = Path.Combine(install.Runtime, "SPT_Data", "database", "locales", "global");
        var file = new[] { "ge.json", "en.json" }.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        if (file is null) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (var text in document.RootElement.EnumerateObject())
                if (text.Name.Length > 25 && text.Name[24] == ' ' && text.Name[25..] is "Name" or "name" or "Nickname" && text.Value.GetString() is { Length: > 0 } name) _names[text.Name[..24]] = name;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { }
    }
}

/// <summary>Macht aus Schlüsseln wie „RemoveRaidRestr“ lesbare Einstellungen: Titel, Bereich und Gruppe, dazu Auswahltexte und Namen statt IDs.</summary>
public static partial class ModLabels
{
    private sealed record Label(string Title, string? Note, Dictionary<string, string>? Choices, bool Master, bool Hidden, string? Group);
    private sealed class LabelSet { public Dictionary<string, Label> Keys { get; } = []; public Dictionary<string, string> Areas { get; } = []; }

    private static readonly Lazy<Dictionary<string, LabelSet>> Sets = new(Read);
    public const string General = "Allgemein";

    private static Dictionary<string, LabelSet> Read()
    {
        using var reader = new StreamReader(typeof(ModLabels).Assembly.GetManifestResourceStream("labels.txt")!);
        var sets = new Dictionary<string, LabelSet>();
        var set = new LabelSet();
        string? group = null;
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == ';') continue;
            if (line[0] == '[') { sets[line[1..^1]] = set = new LabelSet(); group = null; continue; }
            if (line[0] == '>') { group = line[1..].Trim(); continue; }
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (line[0] == '#') { set.Areas[parts[0][1..].Trim()] = parts[1]; continue; }
            var texts = parts[1].Split('|', StringSplitOptions.TrimEntries);
            var choices = texts.Length < 3 ? null : texts[2].Split(',', StringSplitOptions.TrimEntries).Select(choice => choice.Split(':', 2)).ToDictionary(choice => choice[0], choice => choice[1]);
            set.Keys[parts[0].TrimStart('!', '-').Trim()] = new Label(texts[0], texts.Length > 1 && texts[1].Length > 0 ? texts[1] : null, choices, line[0] == '!', line[0] == '-', group);
        }
        return sets;
    }

    /// <summary>„enableUSECOnly“ wird „Enable USEC only“. Was schon Leerzeichen hat, bleibt.</summary>
    public static string Humanize(string key)
    {
        if (key.Contains(' ') || key.Length == 0) return key;
        var words = WordEnd().Split(key).Where(word => word.Length > 0).Select((word, index) => word.Length > 1 && word.All(c => char.IsUpper(c) || char.IsDigit(c)) ? word : index == 0 ? char.ToUpperInvariant(word[0]) + word[1..] : word.ToLowerInvariant());
        return string.Join(' ', words) is { Length: > 0 } text ? text : key;
    }

    /// <param name="mod">Ordner einer Server-Mod oder Name eines Plugins.</param>
    public static void Apply(ConfigDocument document, string mod, Func<string, string?> nameOf)
    {
        var sets = Sets.Value.Where(set => set.Key != "*" && mod.Contains(set.Key, StringComparison.OrdinalIgnoreCase)).Select(set => set.Value).Append(Sets.Value["*"]).ToList();
        // Listeneinträge heißen nach ihrem Namen, nicht nach ihrer Nummer
        var items = new Dictionary<string, string>();
        foreach (var entry in document.Entries)
            if (entry.Path.Count > 0 && entry.Path[^1].StartsWith('[') && entry.Kind == ConfigKind.Text && entry.Value.Length is > 0 and < 80 && entry.Key.ToLowerInvariant() is "name" or "title" or "id" or "_id")
            {
                var path = string.Join('/', entry.Path);
                if (GameNames.IsId(entry.Value)) { if (nameOf(entry.Value) is { } known) items.TryAdd(path, known); }
                else if (entry.Key.ToLowerInvariant() is "name" or "title") items[path] = entry.Value;
            }
        var titles = new Dictionary<string, string>();

        document.Refine(entry =>
        {
            var label = Find(entry);
            if (label is { Hidden: true }) return null;
            var id = entry.Kind == ConfigKind.Text && GameNames.IsId(entry.Value);
            var name = id ? nameOf(entry.Value) : null;
            var note = label?.Note ?? entry.Description;
            var refined = entry with
            {
                Title = label?.Title ?? Part(entry.Key), Description = name is null ? note : note is null ? name : $"{name} · {note}", IsMaster = label?.Master == true, IsInternal = id && name is null,
                Area = entry.Path.Count > 0 ? AreaTitle(entry.Path, 1) : General, Group = entry.Path.Count > 1 ? AreaTitle(entry.Path, entry.Path.Count) : label?.Group,
            };
            return label?.Choices is { } choices && choices.ContainsKey(entry.Value) ? refined with { Kind = ConfigKind.Choice, Choices = [.. choices.Keys], Names = choices } : refined;
        });

        Label? Find(ConfigEntry entry)
        {
            string[] all = [.. entry.Path, entry.Key];
            IEnumerable<string> names = Enumerable.Range(0, all.Length - 1).Select(skip => string.Join('/', all[skip..]));
            if (all.Length > 1) names = names.Append($"{all[0]}/{entry.Key}");
            names = names.Append(entry.Key).ToList();
            return sets.Select(set => names.Select(name => set.Keys.GetValueOrDefault(name)).FirstOrDefault(label => label is not null)).FirstOrDefault(label => label is not null);
        }

        string AreaTitle(IReadOnlyList<string> path, int depth)
        {
            var key = string.Join('/', path.Take(depth));
            if (titles.TryGetValue(key, out var known)) return known;
            for (var skip = 0; skip < depth; skip++)
                foreach (var set in sets)
                    if (set.Areas.TryGetValue(string.Join('/', path.Skip(skip).Take(depth - skip)), out var title)) return titles[key] = title;
            var own = items.GetValueOrDefault(key) ?? Part(path[depth - 1]);
            // Der Bereich steht schon in der Navigation, die Gruppe nennt nur, was darunter liegt
            return titles[key] = depth <= 2 ? own : $"{AreaTitle(path, depth - 1)} › {own}";
        }

        string Part(string key) => GameNames.IsId(key) && nameOf(key) is { } name ? name : key.StartsWith('[') && key.EndsWith(']') ? "Eintrag " + key[1..^1] : Humanize(key);
    }

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[0-9])(?=[A-Z][a-z])|(?<=[A-Z])(?=[A-Z][a-z])|_+")] private static partial Regex WordEnd();
}
