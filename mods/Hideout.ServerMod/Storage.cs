using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hideout.Shared;
using SPTarkov.DI.Annotations;

namespace Hideout.ServerMod;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };
}

public sealed record AccessKeys(string Admin, string Join);

/// <summary>Alle Dateien der Mod unter user/mods/HideoutControl.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class Storage
{
    private readonly Lock _gate = new();

    public Storage()
    {
        Root = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
        Data = Path.Combine(Root, "data");
        Raids = Path.Combine(Data, "raids");
        SyncRoot = Path.Combine(Root, "sync");
        Directory.CreateDirectory(Raids);
        Directory.CreateDirectory(SyncRoot);
        Keys = LoadKeys();
    }

    public string Root { get; }
    public string Data { get; }
    public string Raids { get; }
    /// <summary>Spiegel des Spielordners: Was hier liegt, bekommen alle Mitspieler.</summary>
    public string SyncRoot { get; }
    public AccessKeys Keys { get; }

    public T? Read<T>(string path) where T : class
    {
        lock (_gate)
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) : null;
        }
    }

    public void Write<T>(string path, T value)
    {
        lock (_gate)
        {
            // Erst daneben schreiben: Ein Absturz mitten im Schreiben zerstört sonst die Rangliste
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(value, Json.Options));
            File.Move(temp, path, true);
        }
    }

    /// <summary>Hält ein Würfelergebnis zum Nachmessen fest. Steht absichtlich nicht im Log, damit der Host keinen Hinweis auf den Raid bekommt.</summary>
    public void Roll(object result)
    {
        lock (_gate) File.AppendAllText(Path.Combine(Data, "rolls.jsonl"), JsonSerializer.Serialize(result, JsonSerializerOptions.Web) + "\n");
    }

    public bool Allows(string? key, bool adminRequired)
    {
        if (string.IsNullOrEmpty(key)) return false;
        return Same(key, Keys.Admin) || (!adminRequired && Same(key, Keys.Join));
    }

    public bool IsAdmin(string? key) => !string.IsNullOrEmpty(key) && Same(key, Keys.Admin);

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private AccessKeys LoadKeys()
    {
        var path = Path.Combine(Data, "keys.json");
        var keys = Read<AccessKeys>(path);
        if (keys is { Admin.Length: > 20, Join.Length: > 20 }) return keys;
        keys = new AccessKeys(Convert.ToHexString(RandomNumberGenerator.GetBytes(24)), Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        Write(path, keys);
        return keys;
    }
}
