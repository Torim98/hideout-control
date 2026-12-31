using Hideout.Shared;

namespace Hideout.Core;

/// <summary>Kennwortschutz der Profile aus Sicht des Hosts: ansehen und aufheben, wenn jemand sein Kennwort vergessen hat.</summary>
public sealed class ProfileLocks(SptInstall install, int port)
{
    private string LocksPath => Path.Combine(install.ModRoot, "data", "profile-locks.json");
    private Dictionary<string, ProfileLock> Load() => CoreJson.Load<Dictionary<string, ProfileLock>>(LocksPath) ?? [];

    public HashSet<string> Locked()
    {
        try { return Load().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Der laufende Server hält die Liste im Speicher, dann geht es nur über ihn.</summary>
    public async Task Reset(string id)
    {
        if (ServerController.PortInUse(port))
        {
            using var client = HideoutClient.Local(install, port) ?? throw new HideoutException("Bitte den Server einmal starten");
            await client.ResetProfile(id);
            return;
        }
        var locks = Load();
        foreach (var key in locks.Keys.Where(key => key.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList()) locks.Remove(key);
        CoreJson.Save(LocksPath, locks);
    }
}
