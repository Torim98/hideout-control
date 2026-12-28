using System.Text.Json;
using Hideout.Shared;

namespace Hideout.Core;

/// <summary>Rundeneinstellungen des Hosts: über die API, wenn der Server läuft, sonst direkt über seine Datei.</summary>
public sealed class RoundControl(SptInstall install, int port)
{
    private string StatePath => Path.Combine(install.ModRoot, "data", "round.json");

    public async Task<RoundState> Load() => await Online(client => client.Status()) is { } status ? status.Round
        : RoundLogic.EnsureMap(CoreJson.Load<RoundState>(StatePath) ?? new RoundState());

    /// <summary>Messwerte des laufenden Servers, null wenn er aus ist.</summary>
    public Task<WorldReport?> World() => Online(client => client.World());

    /// <summary>Kennwort des SPT-Benutzers der Weboberfläche. Das ändert nur der laufende Server, er hält die Zugangsdaten im Speicher.</summary>
    public async Task ChangePassword(string password, string repeated)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < PasswordChange.Shortest) throw new HideoutException($"Das Kennwort braucht mindestens {PasswordChange.Shortest} Zeichen");
        if (password != repeated) throw new HideoutException("Die beiden Kennwörter sind verschieden");
        if (!ServerController.PortInUse(port)) throw new HideoutException("Bitte zuerst den Server starten");
        using var client = HideoutClient.Local(install, port) ?? throw new HideoutException("Bitte den Server einmal starten");
        switch (await client.ChangePassword(password))
        {
            case PasswordResult.Starting: throw new HideoutException("Der Server hat abgelehnt. Das Startkennwort von SPT ist nicht erlaubt.");
            case PasswordResult.Invalid: throw new HideoutException("Der Server hat das Kennwort abgelehnt");
        }
    }

    public async Task<List<PlayerInfo>> Players() => await Online(client => client.Players()) ?? OfflinePlayers();

    public Task<RoundState> Configure(RoundSettings settings) => Change(client => client.Configure(settings), state => RoundLogic.Configure(state, settings));
    public Task<RoundState> DrawMap() => Change(client => client.DrawMap(), RoundLogic.DrawMap);
    public Task<RoundState> DrawTeams(List<string> players) => Change(client => client.DrawTeams(players), state => RoundLogic.DrawTeams(state, players));

    public async Task<List<RaidRecord>> Raids() => await Online(client => client.Raids()) ?? OfflineRaids();

    private async Task<RoundState> Change(Func<HideoutClient, Task<RoundState>> online, Func<RoundState, RoundState> offline)
    {
        if (await Online(online) is { } state) return state;
        state = offline(CoreJson.Load<RoundState>(StatePath) ?? new RoundState());
        CoreJson.Save(StatePath, state);
        return state;
    }

    private async Task<T?> Online<T>(Func<HideoutClient, Task<T>> action) where T : class
    {
        if (!ServerController.PortInUse(port)) return null;
        using var client = HideoutClient.Local(install, port);
        return client is null ? null : await action(client);
    }

    private List<PlayerInfo> OfflinePlayers()
    {
        if (!Directory.Exists(install.Profiles)) return [];
        var players = new List<PlayerInfo>();
        foreach (var file in Directory.GetFiles(install.Profiles, "*.json"))
        {
            try
            {
                using var profile = JsonDocument.Parse(File.ReadAllBytes(file));
                var info = profile.RootElement.GetProperty("characters").GetProperty("pmc").GetProperty("Info");
                var name = info.GetProperty("Nickname").GetString();
                if (string.IsNullOrEmpty(name) || name.StartsWith("headless_", StringComparison.OrdinalIgnoreCase)) continue;
                players.Add(new PlayerInfo(Path.GetFileNameWithoutExtension(file), name, info.TryGetProperty("Level", out var level) ? level.GetInt32() : 1, false));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* Profil ohne fertigen Charakter */ }
        }
        return players.OrderBy(player => player.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<RaidRecord> OfflineRaids()
    {
        var folder = Path.Combine(install.ModRoot, "data", "raids");
        return !Directory.Exists(folder) ? [] : Directory.GetFiles(folder, "*.json").Select(file => { try { return CoreJson.Load<RaidRecord>(file); } catch (JsonException) { return null; } })
            .OfType<RaidRecord>().OrderByDescending(raid => raid.Started).ToList();
    }
}
