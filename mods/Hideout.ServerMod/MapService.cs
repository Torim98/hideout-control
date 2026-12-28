using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Hideout.Shared;
using SPTarkov.DI.Annotations;

namespace Hideout.ServerMod;

public sealed record MapEntry(string Id, string Name);
public sealed record MapList(string? Next, List<MapEntry> Maps);
public sealed record MapExit(string Text, bool Scav, double[] At);
public sealed record MapZone(string Kind, double[][] Points);
/// <param name="Group">Tag, Nacht und Level-Varianten teilen sich die Markierungen.</param>
public sealed record MapInfo(string Id, string Name, string Group, long Version, double[] Min, double Tile, int Cols, int Rows, int Floors, List<MapExit> Exits, List<MapZone> Zones, List<string> Tiles);

/// <summary>
/// Karte zum Planen auf dem zweiten Bildschirm, bewusst ohne jede Angabe aus dem laufenden Raid. Die Bilder stammen aus der
/// installierten Mod Satellite (Fums, CC BY-NC 4.0) und werden nur dort gelesen.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class MapService(Storage storage, RoundService rounds)
{
    public const string Missing = "Für die Karte muss die Mod Satellite installiert sein";
    private sealed record Pack(string File, Dictionary<string, (long Offset, int Length)> Tiles);
    private readonly ConcurrentDictionary<string, Pack> _packs = new();

    private string Folder => Path.Combine(Path.GetDirectoryName(storage.Root)!, "Satellite", "maps");

    public static byte[] Page()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("map.html")!;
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
        return new MapInfo(id, NameOf(id, folder), id.StartsWith("factory4") ? "factory4" : id is "sandbox" or "sandbox_high" ? "sandbox" : id, version, Numbers(root.GetProperty("min")), root.GetProperty("tile").GetDouble(),
            root.GetProperty("cols").GetInt32(), root.GetProperty("rows").GetInt32(), root.TryGetProperty("floors", out var floors) && floors.ValueKind == JsonValueKind.Object ? floors.GetProperty("n").GetInt32() : 0,
            Items(places.RootElement, "exits").Select(exit => new MapExit(exit.GetProperty("text").GetString() ?? "", exit.GetProperty("scav").GetBoolean(), Numbers(exit.GetProperty("p"))[..2])).ToList(),
            Items(root, "zones").Select(zone => new MapZone(zone.GetProperty("k").GetString() ?? "", zone.GetProperty("p").EnumerateArray().Select(Numbers).ToArray())).ToList(),
            Open(folder, version).Tiles.Keys.Where(name => !name.EndsWith("_s", StringComparison.Ordinal)).ToList());
    }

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
