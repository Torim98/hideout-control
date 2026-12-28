using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Hideout.Shared;
using SPTarkov.DI.Annotations;

namespace Hideout.ServerMod;

public sealed record MapEntry(string Id, string Name);
public sealed record MapList(string? Next, List<MapEntry> Maps);
/// <param name="Height">Höhe in Metern, sagt der Seite, auf welcher Etage der Ausgang liegt.</param>
public sealed record MapExit(string Text, bool Scav, double[] At, double Height);
public sealed record MapZone(string Kind, double[][] Points);
/// <summary>Ortsname. <paramref name="Bottom"/> und <paramref name="Top"/> grenzen ihn auf Etagen in dieser Höhe ein.</summary>
public sealed record MapLabel(string Text, double[] At, int Size = 100, double? Bottom = null, double? Top = null);
/// <param name="Group">Tag, Nacht und Level-Varianten teilen sich Markierungen und Ortsnamen.</param>
/// <param name="Ground">Mittlere Höhe der Startpunkte.</param>
/// <param name="Buildings">Umrisse und Etagen der Gebäude, unverändert von Satellite.</param>
public sealed record MapInfo(string Id, string Name, string Group, long Version, double[] Min, double Tile, int Cols, int Rows, double Ground, JsonElement? Buildings, List<MapExit> Exits, List<MapZone> Zones, List<MapLabel> Labels, List<string> Tiles);

/// <summary>
/// Karte zum Planen auf dem zweiten Bildschirm, bewusst ohne jede Angabe aus dem laufenden Raid. Die Bilder stammen aus der
/// installierten Mod Satellite (Fums, CC BY-NC 4.0) und werden nur dort gelesen. Die Ortsnamen in labels.json kommen aus
/// tarkov.dev (MIT, Copyright (c) 2019 Oskar Risberg).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class MapService(Storage storage, RoundService rounds)
{
    public const string Missing = "Für die Karte muss die Mod Satellite installiert sein";
    private sealed record Pack(string File, Dictionary<string, (long Offset, int Length)> Tiles);
    private readonly ConcurrentDictionary<string, Pack> _packs = new();

    private string Folder => Path.Combine(Path.GetDirectoryName(storage.Root)!, "Satellite", "maps");

    private static readonly Dictionary<string, List<MapLabel>> Labels = JsonSerializer.Deserialize<Dictionary<string, List<MapLabel>>>(Resource("labels.json"), JsonSerializerOptions.Web)!;

    public static byte[] Page() => Resource("map.html");

    private static byte[] Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>Nur Ordner, die es wirklich gibt. Damit führt kein Name aus der Adresse aus dem Kartenordner heraus.</summary>
    private Dictionary<string, string> Folders() => !Directory.Exists(Folder) ? [] : Directory.GetDirectories(Folder).Where(folder => File.Exists(Path.Combine(folder, "meta.json")))
        .ToDictionary(folder => Path.GetFileName(folder).ToLowerInvariant(), folder => folder);

    public MapList? List()
    {
        var maps = Folders().Select(entry => (entry.Key, Name: NameOf(entry.Key, entry.Value))).OrderBy(entry => Maps.Names.ContainsKey(entry.Key) ? 0 : 1).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new MapEntry(entry.Key, entry.Name)).ToList();
        return maps.Count == 0 ? null : new MapList(rounds.State.Settings.RandomMap ? rounds.State.NextMap : null, maps);
    }

    public MapInfo? Info(string id)
    {
        if (!Folders().TryGetValue(id, out var folder)) return null;
        using var meta = Load(folder, "meta.json");
        using var places = Load(folder, "places.json");
        var root = meta.RootElement;
        var version = root.GetProperty("v").GetInt64();
        var group = GroupOf(id);
        var heights = Items(places.RootElement, "spawns").Select(spawn => Numbers(spawn.GetProperty("p"))[2]).Order().ToList();
        return new MapInfo(id, NameOf(id, folder), group, version, Numbers(root.GetProperty("min")), root.GetProperty("tile").GetDouble(),
            root.GetProperty("cols").GetInt32(), root.GetProperty("rows").GetInt32(), heights.Count > 0 ? heights[heights.Count / 2] : 0,
            root.TryGetProperty("floors", out var floors) && floors.ValueKind == JsonValueKind.Object && floors.TryGetProperty("buildings", out var buildings) ? buildings.Clone() : null,
            Items(places.RootElement, "exits").Select(exit => new MapExit(exit.GetProperty("text").GetString() ?? "", exit.GetProperty("scav").GetBoolean(), Numbers(exit.GetProperty("p"))[..2], Numbers(exit.GetProperty("p"))[2])).ToList(),
            Items(root, "zones").Select(zone => new MapZone(zone.GetProperty("k").GetString() ?? "", zone.GetProperty("p").EnumerateArray().Select(Numbers).ToArray())).ToList(),
            Labels.GetValueOrDefault(group.StartsWith("laboratory") ? "laboratory" : group) ?? [],
            Open(folder, version).Tiles.Keys.Where(name => !name.EndsWith("_s", StringComparison.Ordinal)).ToList());
    }

    private static string GroupOf(string id) => id.StartsWith("factory4") ? "factory4" : id is "sandbox" or "sandbox_high" ? "sandbox" : id;

    public byte[]? Tile(string id, string version, string name)
    {
        if (!Folders().TryGetValue(id, out var folder) || !long.TryParse(version, System.Globalization.NumberStyles.None, null, out var number) || !File.Exists(PackFile(folder, number))) return null;
        var pack = Open(folder, number);
        if (!pack.Tiles.TryGetValue(name, out var place)) return null;
        using var file = File.OpenRead(pack.File);
        file.Position = place.Offset;
        var bytes = new byte[place.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static string PackFile(string folder, long version) => Path.Combine(folder, version.ToString(), "tiles.pack");
    private Pack Open(string folder, long version) => _packs.GetOrAdd(PackFile(folder, version), ReadPack);

    /// <summary>Kennung SATTILE1, Anzahl, dann je Bild Name, Stelle und Länge.</summary>
    private static Pack ReadPack(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path), Encoding.UTF8);
        if (Encoding.ASCII.GetString(reader.ReadBytes(8)) != "SATTILE1") throw new InvalidDataException("Satellite speichert seine Karten inzwischen anders");
        var tiles = new Dictionary<string, (long, int)>();
        for (var left = reader.ReadInt32(); left > 0; left--)
        {
            var name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadByte()));
            var (offset, length) = (reader.ReadInt64(), reader.ReadInt32());
            if (offset < 0 || length < 0 || offset + length > reader.BaseStream.Length) throw new InvalidDataException("Eine Karte von Satellite ist beschädigt");
            tiles[Path.GetFileNameWithoutExtension(name)] = (offset, length);
        }
        return new Pack(path, tiles);
    }

    private static string NameOf(string id, string folder)
    {
        if (Maps.Names.TryGetValue(id, out var known)) return known;
        using var meta = Load(folder, "meta.json");
        var name = meta.RootElement.GetProperty("name").GetString() ?? id;
        return id switch { "sandbox_start" => $"{name} (Einführung)", "laboratory_dark" => $"{name} (Stromausfall)", _ => $"{name} (Event)" };
    }

    private static JsonDocument Load(string folder, string file) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, file)));
    private static double[] Numbers(JsonElement list) => list.EnumerateArray().Select(value => value.GetDouble()).ToArray();
    private static IEnumerable<JsonElement> Items(JsonElement root, string name) => root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
}
