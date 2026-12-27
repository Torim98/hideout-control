using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hideout.Core;

/// <summary>
/// Server Value Modifier. Die Mod liest ihre Werte aus einem Preset, das sonst nur ihr eigenes Programm anlegt. Standardwerte und Grenzen
/// stehen im Modell der Mod-DLL, von dort kommen sie passend zur installierten Version.
/// </summary>
public sealed class Svm
{
    private readonly record struct Rule(string Default, double? Min, double? Max, bool? Whole);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string _folder;
    private readonly Type? _model;
    private readonly Dictionary<string, Rule> _rules = [];

    private string Loader => Path.Combine(_folder, "Loader", "loader.json");
    private string Presets => Path.Combine(_folder, "Presets");
    public bool CanCreate => _model is not null;

    public static bool IsSvm(string? folder) => folder is not null && File.Exists(Path.Combine(folder, "ServerValueModifier.dll"));

    public Svm(string folder)
    {
        _folder = folder;
        try
        {
            // Aus dem Speicher geladen, sonst ließe sich die Mod nicht mehr aktualisieren
            using var file = new MemoryStream(File.ReadAllBytes(Path.Combine(folder, "ServerValueModifier.dll")));
            _model = new AssemblyLoadContext("SVM", true).LoadFromStream(file).GetType("Greed.Models.MainClass+MainConfig");
            if (_model is not null) Collect(Activator.CreateInstance(_model)!, "");
        }
        // Eine künftige Version kann anders aufgebaut sein, dann bleiben die Werte ohne Standard und Grenzen
        catch (Exception ex) when (ex is not OutOfMemoryException) { (_model, _rules) = (null, []); }
    }

    private void Collect(object model, string path)
    {
        foreach (var property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property is { CanRead: true, CanWrite: true }))
        {
            var (type, value, id) = (property.PropertyType, property.GetValue(model), path + property.Name);
            if (value is bool flag) _rules[id] = new Rule(flag ? "true" : "false", null, null, null);
            else if (value is string text) _rules[id] = new Rule(text, null, null, null);
            else if (value is int or double)
            {
                // Das Modell begrenzt selbst: Was von den Extremen übrig bleibt, sind die Grenzen
                double? Probe(object extreme)
                {
                    property.SetValue(model, extreme);
                    var kept = property.GetValue(model)!;
                    return kept.Equals(extreme) ? null : Convert.ToDouble(kept);
                }
                var whole = value is int;
                var (min, max) = (Probe(whole ? int.MinValue : (object)double.MinValue), Probe(whole ? int.MaxValue : (object)double.MaxValue));
                property.SetValue(model, value);
                _rules[id] = new Rule(JsonSerializer.Serialize(value), min, max, whole);
            }
            else if (value is not null && type.IsClass && !type.IsGenericType && !type.IsArray) Collect(value, id + "/");
        }
    }

    public void Apply(ConfigDocument document) => document.Refine(entry =>
        _rules.TryGetValue(entry.Id, out var rule) ? entry with { Default = rule.Default, Min = rule.Min, Max = rule.Max, Whole = rule.Whole } : entry);

    /// <summary>Name des Presets, das der Server lädt.</summary>
    public string? Active
    {
        get
        {
            try { return File.Exists(Loader) && JsonNode.Parse(File.ReadAllText(Loader))?["CurrentlySelectedPreset"]?.ToString() is { Length: > 0 } name && !name.Equals("null", StringComparison.OrdinalIgnoreCase) ? name : null; }
            catch (JsonException) { return null; }
        }
    }

    public void Activate(string preset)
    {
        JsonNode? node = null;
        try { node = File.Exists(Loader) ? JsonNode.Parse(File.ReadAllText(Loader)) : null; } catch (JsonException) { }
        var loader = node as JsonObject ?? [];
        loader["CurrentlySelectedPreset"] = preset;
        Directory.CreateDirectory(Path.GetDirectoryName(Loader)!);
        File.WriteAllText(Loader, loader.ToJsonString(Indented));
    }

    /// <summary>Legt ein Preset mit Standardwerten an und aktiviert es. Es ändert noch nichts, alle Hauptschalter sind aus.</summary>
    public string Create(string preset, string spt)
    {
        if (_model is null) throw new HideoutException("Diese SVM-Version ist anders aufgebaut. Bitte lege das Preset im SVM-Programm an.");
        var path = Path.Combine(Presets, preset + ".json");
        if (!File.Exists(path))
        {
            var model = JsonSerializer.SerializeToNode(Activator.CreateInstance(_model), _model, Indented)!;
            // SVM verwirft Presets anderer SPT-Generationen, für 5.0 verlangt es 50
            var version = VersionRange.Parse(spt);
            model["PresetVersion"] = version.Major * 10 + version.Minor;
            Directory.CreateDirectory(Presets);
            File.WriteAllText(path, model.ToJsonString(Indented));
        }
        Activate(preset);
        return path;
    }
}
