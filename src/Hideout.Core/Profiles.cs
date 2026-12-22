using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hideout.Core;

public sealed record ProfileInfo(string Id, string Login, string? Name, int Level, string? Side, string? Edition, bool WipePending, TimeSpan Played, DateTime Changed, long Size, bool Broken = false);

/// <summary>Verwaltet die Spielerprofile. Der laufende Server hält sie im Speicher und überschreibt die Dateien, Änderungen gehen deshalb nur ohne ihn.</summary>
public sealed class ProfileService(SptInstall install, int port, BackupService backups)
{
    public List<ProfileInfo> List() => !Directory.Exists(install.Profiles) ? [] : new DirectoryInfo(install.Profiles).GetFiles("*.json").Where(file => IsId(Path.GetFileNameWithoutExtension(file.Name)))
        .Select(Read).OrderBy(profile => profile.Name ?? profile.Login, StringComparer.OrdinalIgnoreCase).ToList();

    private static ProfileInfo Read(FileInfo file)
    {
        var id = Path.GetFileNameWithoutExtension(file.Name);
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            var info = document.RootElement.GetProperty("info");
            var pmc = Get(Get(Get(document.RootElement, "characters"), "pmc"), "Info");
            var played = Get(info, "totalInGame") is { ValueKind: JsonValueKind.Number } seconds && seconds.TryGetInt64(out var total) ? TimeSpan.FromSeconds(Math.Max(0, total)) : TimeSpan.Zero;
            var name = String(pmc, "Nickname");
            return new ProfileInfo(id, String(info, "username") ?? "?", string.IsNullOrEmpty(name) ? null : name, Get(pmc, "Level") is { ValueKind: JsonValueKind.Number } level ? level.GetInt32() : 0, String(pmc, "Side"),
                String(info, "edition"), Get(info, "wipe") is { ValueKind: JsonValueKind.True }, played, file.LastWriteTime, file.Length);
        }
        catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException or InvalidOperationException or FormatException) { return new ProfileInfo(id, id, null, 0, null, null, false, TimeSpan.Zero, file.LastWriteTime, file.Length, true); }
    }

    private static JsonElement Get(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
    private static string? String(JsonElement element, string name) => Get(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    /// <summary>Wie im SPT-Launcher: Das Profil bleibt mit Login und Edition bestehen, der Charakter wird beim nächsten Spielstart neu angelegt.</summary>
    public async Task Wipe(IReadOnlyList<string> ids, CancellationToken token = default)
    {
        await Prepare("vor-Wipe", token);
        foreach (var id in ids)
        {
            var path = PathOf(id);
            var root = JsonNode.Parse(await File.ReadAllTextAsync(path, token)) as JsonObject;
            if (root?["info"] is not JsonObject info) throw new HideoutException($"Das Profil {id} ist beschädigt und lässt sich nur löschen");
            info["wipe"] = true;
            await File.WriteAllTextAsync(path + ".tmp", root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), token);
            File.Move(path + ".tmp", path, true);
        }
    }

    public async Task Delete(string id, CancellationToken token = default)
    {
        await Prepare("vor-Profil-Loeschen", token);
        File.Delete(PathOf(id));
    }

    private async Task Prepare(string reason, CancellationToken token)
    {
        if (ServerController.PortInUse(port)) throw new HideoutException("Bitte erst den Server beenden, er würde die Änderung überschreiben");
        await backups.Create(reason, token);
    }

    private string PathOf(string id) => IsId(id) && Path.Combine(install.Profiles, id + ".json") is var path && File.Exists(path) ? path : throw new HideoutException("Das Profil gibt es nicht mehr");
    private static bool IsId(string id) => id.Length == 24 && id.All(char.IsAsciiHexDigit);
}
