namespace Hideout.Core;

public enum ModArea { Server, Client }
public sealed record ModFile(ModArea Area, string Path, string Sha256);
public sealed record InstalledMod
{
    public string Key { get; init; } = "";
    public int? ForgeId { get; init; }
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string? SptConstraint { get; init; }
    public bool Enabled { get; init; } = true;
    public DateTimeOffset Installed { get; init; }
    public List<ModFile> Files { get; init; } = [];
    public bool HasServer => Files.Any(file => file.Area == ModArea.Server);
    public bool HasClient => Files.Any(file => file.Area == ModArea.Client);
}

public sealed record ModInstallResult(InstalledMod Mod, List<string> KeptConfigs);

/// <summary>
/// Verwaltet die Mods des Servers. Server-Teile landen in user/mods, Client-Teile im Sync-Ordner, aus dem sich alle
/// Spieler bedienen, auch der Host selbst. So gibt es genau einen Stand.
/// </summary>
public sealed class ModManager(SptInstall install)
{
    private static readonly HashSet<string> ConfigTypes = new(StringComparer.OrdinalIgnoreCase) { ".json", ".jsonc", ".json5", ".cfg", ".ini", ".yaml", ".yml", ".toml" };
    private string DatabasePath => Path.Combine(install.State, "mods.json");
    private string DisabledRoot => Path.Combine(install.State, "disabled");

    public List<InstalledMod> List() => CoreJson.Load<List<InstalledMod>>(DatabasePath) ?? [];
    private void Save(List<InstalledMod> mods) => CoreJson.Save(DatabasePath, mods.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>Server-Mods, die von Hand kopiert wurden und deshalb nicht aktualisiert werden können.</summary>
    public List<string> Unmanaged()
    {
        if (!Directory.Exists(install.ServerMods)) return [];
        var known = List().SelectMany(mod => mod.Files).Where(file => file.Area == ModArea.Server).Select(file => file.Path.Split('/')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.GetDirectories(install.ServerMods).Select(Path.GetFileName).OfType<string>().Where(name => name != "HideoutControl" && !known.Contains(name)).ToList();
    }

    /// <summary>Ordnet einen Archivpfad zu. Autoren verpacken unterschiedlich tief, deshalb zählt die erste bekannte Stelle im Pfad.</summary>
    internal static (ModArea Area, string Path)? Classify(string entry)
    {
        var parts = entry.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Equals("BepInEx", StringComparison.OrdinalIgnoreCase)) return (ModArea.Client, "BepInEx/" + string.Join('/', parts[(i + 1)..]));
            if (parts[i].Equals("user", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Equals("mods", StringComparison.OrdinalIgnoreCase) && i + 3 < parts.Length)
                return (ModArea.Server, string.Join('/', parts[(i + 2)..]));
        }
        return null;
    }

    public async Task<ModInstallResult> InstallFromForge(int modId, string spt, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        var version = await Forge.BestVersion(modId, spt, token) ?? throw new HideoutException($"Für SPT {spt} gibt es davon noch keine Version");
        var mod = (await Forge.ByIds([modId], null, token)).FirstOrDefault() ?? throw new HideoutException("Mod nicht gefunden");
        foreach (var dependency in await Forge.Dependencies(modId, version.Version, spt, token))
        {
            if (List().Any(known => known.ForgeId == dependency.Id)) continue;
            if (dependency.Latest is null) throw new HideoutException($"{mod.Name} braucht {dependency.Name}, das es für SPT {spt} noch nicht gibt");
            await InstallVersion(dependency.Id, dependency.Name, dependency.Latest, spt, progress, token);
        }
        return await InstallVersion(modId, mod.Name, version, spt, progress, token);
    }

    private async Task<ModInstallResult> InstallVersion(int id, string name, ForgeVersion version, string spt, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var file = Path.Combine(AppPaths.Cache, "mods", $"{id}-{string.Concat(version.Version.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_'))}.archive");
        await Net.Download([version.Link], file, path => version.Size is null || new FileInfo(path).Length == version.Size, progress, $"{name} {version.Version} laden", token);
        return await InstallArchive(file, new InstalledMod { Key = $"forge:{id}", ForgeId = id, Name = name, Version = version.Version, SptConstraint = version.SptConstraint ?? spt }, token);
    }

    public Task<ModInstallResult> InstallLocal(string archive, CancellationToken token = default)
    {
        var name = Path.GetFileNameWithoutExtension(archive);
        return InstallArchive(archive, new InstalledMod { Key = "local:" + name.ToLowerInvariant(), Name = name, Version = "lokal" }, token);
    }

    private async Task<ModInstallResult> InstallArchive(string archive, InstalledMod info, CancellationToken token)
    {
        var staging = Path.Combine(install.State, "staging", Guid.NewGuid().ToString("N"));
        try
        {
            var staged = new Dictionary<(ModArea Area, string Path), string>();
            try
            {
                await Task.Run(() => Archives.Extract(archive, Path.Combine(staging, "roh"), entry =>
                {
                    if (Classify(entry) is not { } place) return null;
                    var path = SafePath.Combine(Path.Combine(staging, place.Area.ToString()), place.Path);
                    staged[place] = path;
                    return path;
                }, null, token), token);
            }
            catch (Exception ex) when (ex is not (HideoutException or OperationCanceledException)) { throw new HideoutException($"{info.Name}: Das Archiv ist nicht lesbar ({ex.Message})", ex); }
            if (staged.Count == 0) throw new HideoutException($"{info.Name}: Im Archiv ist weder ein BepInEx- noch ein user/mods-Ordner. Bitte die Anleitung der Mod prüfen.");

            var mods = List();
            var old = mods.Find(mod => mod.Key == info.Key);
            if (old is { Enabled: false }) { SetEnabled(old.Key, true); mods = List(); old = mods.Find(mod => mod.Key == info.Key); }
            var owners = mods.Where(mod => mod.Key != info.Key && mod.Enabled).SelectMany(mod => mod.Files.Select(file => (file, mod.Name))).ToLookup(pair => (pair.file.Area, pair.file.Path.ToLowerInvariant()), pair => pair.Name);
            var clash = staged.Keys.FirstOrDefault(place => owners[(place.Area, place.Path.ToLowerInvariant())].Any());
            if (clash.Path is not null) throw new HideoutException($"{info.Name} überschreibt {clash.Path} aus {owners[(clash.Area, clash.Path.ToLowerInvariant())].First()}");

            var before = old?.Files.ToDictionary(file => (file.Area, file.Path)) ?? [];
            var kept = new List<string>();
            var files = new List<ModFile>();
            foreach (var (place, source) in staged)
            {
                var target = Locate(place.Area, place.Path);
                var hash = Hashes.Sha256(source);
                files.Add(new ModFile(place.Area, place.Path, hash));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // Von Hand angepasste Einstellungen überleben ein Update, die neue Vorlage liegt daneben
                if (File.Exists(target) && ConfigTypes.Contains(Path.GetExtension(target)) && Hashes.Sha256(target) is var current && current != hash
                    && (!before.TryGetValue(place, out var known) || known.Sha256 != current))
                {
                    if (place.Area == ModArea.Server) File.Move(source, target + ".neu", true);
                    kept.Add(place.Path);
                    continue;
                }
                File.Move(source, target, true);
            }
            foreach (var gone in before.Values.Where(file => !staged.ContainsKey((file.Area, file.Path)))) Delete(gone);

            var result = info with { Files = files, Installed = DateTimeOffset.UtcNow };
            mods.RemoveAll(mod => mod.Key == info.Key);
            mods.Add(result);
            Save(mods);
            return new ModInstallResult(result, kept);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    public void SetEnabled(string key, bool enabled)
    {
        var mods = List();
        var index = mods.FindIndex(mod => mod.Key == key);
        if (index < 0 || mods[index].Enabled == enabled) return;
        foreach (var file in mods[index].Files)
        {
            var live = Locate(file.Area, file.Path);
            var parked = SafePath.Combine(Path.Combine(DisabledRoot, SafeKey(key), file.Area.ToString()), file.Path);
            var (from, to) = enabled ? (parked, live) : (live, parked);
            if (!File.Exists(from)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to, true);
            SafePath.DeleteEmptyParents(from, enabled ? install.State : AreaRoot(file.Area));
        }
        mods[index] = mods[index] with { Enabled = enabled };
        Save(mods);
    }

    public void Remove(string key)
    {
        var mods = List();
        if (mods.Find(mod => mod.Key == key) is not { } mod) return;
        if (mod.Enabled) foreach (var file in mod.Files) Delete(file);
        else if (Path.Combine(DisabledRoot, SafeKey(key)) is var parked && Directory.Exists(parked)) Directory.Delete(parked, true);
        mods.Remove(mod);
        Save(mods);
    }

    public async Task<List<ForgeUpdate>> Updates(string spt, CancellationToken token = default)
    {
        var mods = List().Where(mod => mod.ForgeId is not null).Select(mod => (mod.ForgeId!.Value, mod.Version)).ToList();
        return mods.Count == 0 ? [] : await Forge.Updates(mods, spt, token);
    }

    /// <summary>Legt die mitgelieferte Hideout-Mod ab. Ihre Daten (Rangliste, Schlüssel) bleiben unberührt.</summary>
    public void InstallCompanion(Stream serverDll, Stream clientDll)
    {
        Write(serverDll, Path.Combine(install.ModRoot, "HideoutControl.Server.dll"));
        Write(clientDll, Path.Combine(install.SyncRoot, "BepInEx", "plugins", "HideoutControl", "HideoutControl.Client.dll"));
        static void Write(Stream source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var file = File.Create(target);
            source.CopyTo(file);
        }
    }

    private static string SafeKey(string key) => string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
    private string AreaRoot(ModArea area) => area == ModArea.Server ? install.ServerMods : install.SyncRoot;
    private string Locate(ModArea area, string path) => SafePath.Combine(AreaRoot(area), path);

    private void Delete(ModFile file)
    {
        var path = Locate(file.Area, file.Path);
        if (!File.Exists(path)) return;
        File.Delete(path);
        SafePath.DeleteEmptyParents(path, AreaRoot(file.Area));
    }
}
