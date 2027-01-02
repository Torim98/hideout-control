namespace Hideout.Core;

/// <summary>Root ist der Spielordner, dorthin kommen nur Programme, die der Nutzer selbst öffnet.</summary>
public enum ModArea { Server, Client, Root }
public sealed record ModFile(ModArea Area, string Path, string Sha256);
public sealed record InstalledMod
{
    public string Key { get; init; } = "";
    public int? ForgeId { get; init; }
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string? SptConstraint { get; init; }
    public bool Enabled { get; init; } = true;
    public int? AddonId { get; init; }
    /// <summary>Bei Addons die Mod, zu der es gehört.</summary>
    public int? ParentId { get; init; }
    public string? ModConstraint { get; init; }
    /// <summary>Nicht vom Nutzer abgeschaltet, sondern mit der Mod oder weil die Version nicht passt.</summary>
    public bool AutoOff { get; init; }
    public DateTimeOffset Installed { get; init; }
    /// <summary>Größe des Archivs, um stille Hotfixes zu erkennen. Fehlt bei älteren Einträgen.</summary>
    public long? ArchiveSize { get; init; }
    public List<ModFile> Files { get; init; } = [];
    public bool HasServer => Files.Any(file => file.Area == ModArea.Server);
    public bool HasClient => Files.Any(file => file.Area == ModArea.Client);
}

public sealed record ModInstallResult(InstalledMod Mod, List<string> KeptConfigs)
{
    public List<string> Notes { get; init; } = [];
}
public sealed record AddonState(ForgeAddon Addon, ForgeAddonVersion? Fit, InstalledMod Parent, InstalledMod? Installed)
{
    /// <summary>Gleiche Version, aber der Autor hat die Datei ausgetauscht.</summary>
    public bool Hotfix { get; init; }
    public bool HasUpdate => Installed is not null && Fit is not null && (Fit.Version != Installed.Version || Hotfix);
    public bool CanInstall => Installed is null && Fit is not null;
}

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

    /// <summary>Installiert oder aktualisiert eine Mod samt Abhängigkeiten. Ihre Addons ziehen auf die passende Version mit.</summary>
    /// <param name="planned">Versionen, die im selben Durchgang noch kommen. Sonst meldet die Mod-Seite Konflikte mit dem alten Stand.</param>
    /// <param name="wanted">Das angezeigte Update. Nennt die zweite Abfrage oder das Archiv nur eine ältere Version, gilt trotzdem diese.</param>
    public async Task<ModInstallResult> InstallFromForge(int modId, string spt, IProgress<StepProgress>? progress = null, CancellationToken token = default, IReadOnlyDictionary<int, string>? planned = null, ForgeVersion? wanted = null)
    {
        var preview = ModArchive.Current?.Preview(modId, spt);
        var version = GitHubMods.Newer(GitHubMods.Choose(await Forge.BestVersion(modId, spt, token), preview), wanted) ?? throw new HideoutException($"Für SPT {spt} gibt es davon noch keine Version");
        var mod = (await Forge.ByIds([modId], null, token)).FirstOrDefault() ?? throw new HideoutException("Mod nicht gefunden");
        var others = List().Where(known => known.Enabled && known.ForgeId is { } id && id != modId).ToList();
        // Vorabversionen von GitHub kennt die Mod-Seite nicht, ihre Abhängigkeiten stehen bei uns
        var early = version.Id == 0 && preview is not null && !Forge.OnlyArchive && !Forge.IsOffline;
        var asked = others.Select(known => (known.ForgeId!.Value, planned?.GetValueOrDefault(known.ForgeId.Value) ?? known.Version)).ToList();
        if (!early) asked.Insert(0, (modId, version.Version));
        var needs = asked.Count == 0 ? [] : await Forge.Dependencies(asked, spt, token);
        if (early)
        {
            var names = (await Forge.ByIds(preview!.Needs, null, token)).ToDictionary(need => need.Id, need => need.Name);
            needs[modId] = [];
            foreach (var id in preview.Needs) needs[modId].Add(new ForgeDependency(id, names.GetValueOrDefault(id, GitHubMods.NameOf(id)), await Forge.BestVersion(id, spt, token), false, null));
        }
        var own = needs.GetValueOrDefault(modId) ?? [];
        if (own.Find(dependency => dependency.Conflict) is { } conflict)
        {
            var rivals = others.Where(known => needs.GetValueOrDefault(known.ForgeId!.Value)?.Exists(need => need.Id == conflict.Id) == true).Select(known => known.Name).ToList();
            throw new HideoutException($"Versionskonflikt: {mod.Name} braucht eine andere Version von {conflict.Name}{(rivals.Count > 0 ? " als " + string.Join(", ", rivals) : ", als die Mod-Seite dafür anbietet")}. Es wurde nichts geändert.");
        }
        if (own.Find(dependency => dependency.Latest is null && !List().Exists(known => known.ForgeId == dependency.Id)) is { } missing)
            throw new HideoutException(Forge.OnlyArchive || Forge.IsOffline ? $"{mod.Name} braucht {missing.Name}, das nicht im Archiv liegt" : $"{mod.Name} braucht {missing.Name}, das es für SPT {spt} noch nicht gibt");
        var notes = new List<string>();
        foreach (var dependency in own)
        {
            var known = List().Find(known => known.ForgeId == dependency.Id);
            if (dependency.Latest is { } latest && (known is null || VersionRange.Parse(known.Version) < VersionRange.Parse(latest.Version)))
                notes.AddRange((await InstallVersion(dependency.Id, known?.Name ?? dependency.Name, latest, spt, progress, token)).Notes);
            else if (known is { Enabled: false }) SetEnabled(known.Key, true);
        }
        var result = await InstallVersion(modId, mod.Name, version, spt, progress, token);
        return result with { Notes = [.. notes, .. result.Notes] };
    }

    /// <summary>Installiert die archivierte Fassung samt Abhängigkeiten, ohne die Mod-Seite zu fragen.</summary>
    public Task<ModInstallResult> InstallFromArchive(int modId, string spt, IProgress<StepProgress>? progress = null, CancellationToken token = default) =>
        Forge.FromArchive(() => InstallFromForge(modId, spt, progress, token));

    /// <summary>Legt eine Mod samt Addons ins Archiv und entfernt sie danach vom Server. Ihre Einstellungen kommen mit ins Archiv.</summary>
    public async Task MoveToArchive(string key, ModArchive archive, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        var mods = List();
        var mod = mods.Find(mod => mod.Key == key) ?? throw new HideoutException("Diese Mod ist nicht installiert");
        var parts = mods.Where(other => mod.ForgeId is { } id && other.ParentId == id).Prepend(mod).ToList();
        // Erst wenn alles sicher liegt, verschwindet etwas
        foreach (var part in parts) await archive.Keep(part, CacheFile(ArchiveKey(part), part.Version), progress, token);
        foreach (var part in parts) archive.KeepSettings(ArchiveKey(part), SettingsOf(part));
        Remove(key);
    }

    private static string ArchiveKey(InstalledMod mod) => mod.AddonId is { } addon ? $"addon{addon}" : mod.ForgeId?.ToString() ?? throw new HideoutException($"{mod.Name} stammt nicht von der Mod-Seite und lässt sich nicht archivieren");
    private const long MaxConfigSize = 5 << 20;

    /// <summary>Alles, was an dieser Mod eingestellt ist: geänderte und selbst angelegte Dateien in ihren Server-Ordnern und ihre Client-Einstellungen.</summary>
    private List<(ModArea Area, string Path, string Source)> SettingsOf(InstalledMod mod)
    {
        static bool Config(string file) => ConfigTypes.Contains(Path.GetExtension(file)) && new FileInfo(file).Length <= MaxConfigSize;
        string Parked(ModArea area) => Path.Combine(DisabledRoot, SafeKey(mod.Key), area.ToString());
        string Live(ModFile file) => mod.Enabled ? Locate(file.Area, file.Path) : SafePath.Combine(Parked(file.Area), file.Path);
        var result = new List<(ModArea, string, string)>();
        foreach (var file in mod.Files)
            if (Live(file) is var source && File.Exists(source) && Config(source) && Hashes.Sha256(source) != file.Sha256) result.Add((file.Area, file.Path, source));

        // Ordner, die sich eine Mod mit anderen teilt, können deren Dateien enthalten. Die kennt dann deren Eintrag
        var known = List().SelectMany(other => other.Files).Where(file => file.Area == ModArea.Server).Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { install.ServerMods, LeftoverRoot })
            foreach (var folder in ServerFolders(mod).Select(name => Path.Combine(root, name)).Where(Directory.Exists))
                foreach (var source in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(Config))
                    if (Path.GetRelativePath(root, source).Replace('\\', '/') is var path && !known.Contains(path)) result.Add((ModArea.Server, path, source));

        // BepInEx benennt die Datei nach der Kennung des Plugins, und die steht in seiner DLL
        var plugins = mod.Files.Where(file => file.Area == ModArea.Client && file.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(Live).Where(File.Exists).Select(File.ReadAllBytes).ToList();
        foreach (var (area, root) in new[] { (ModArea.Root, install.Root), (ModArea.Client, install.SyncRoot) })
            if (Path.Combine(root, "BepInEx", "config") is var configs && Directory.Exists(configs))
                foreach (var source in Directory.GetFiles(configs, "*.cfg"))
                {
                    var id = Path.GetFileNameWithoutExtension(source);
                    var (narrow, wide) = (System.Text.Encoding.UTF8.GetBytes(id), System.Text.Encoding.Unicode.GetBytes(id));
                    if (plugins.Exists(dll => dll.AsSpan().IndexOf(narrow) >= 0 || dll.AsSpan().IndexOf(wide) >= 0)) result.Add((area, "BepInEx/config/" + Path.GetFileName(source), source));
                }
        return result.DistinctBy(file => (file.Item1, file.Item2)).ToList();
    }

    /// <summary>Holt archivierte Einstellungen zurück. Was schon da ist, ist neuer und bleibt. Die Installation behandelt sie dann wie jede von Hand geänderte Datei.</summary>
    private void ReturnSettings(string key)
    {
        foreach (var (area, path, source) in ModArchive.Current?.Settings(key) ?? [])
        {
            var target = Locate(area, path);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
    }

    /// <summary>Bringt alle Mods und Addons auf den neuesten passenden Stand.</summary>
    public async Task<List<string>> UpdateAll(string spt, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        var updates = await Updates(spt, token);
        var planned = updates.ToDictionary(update => update.Current.ModId, update => update.Recommended.Version);
        var notes = new List<string>();
        foreach (var update in updates) notes.AddRange((await InstallFromForge(update.Current.ModId, spt, progress, token, planned, update.Recommended)).Notes);
        foreach (var state in await Addons(token)) if (state.HasUpdate) await InstallAddonVersion(state.Addon, state.Fit!, true, progress, token);
        return notes;
    }

    /// <summary>Alle Addons zu den installierten Mods, mit der jeweils passenden Version.</summary>
    public async Task<List<AddonState>> Addons(CancellationToken token = default)
    {
        var mods = List();
        var parents = mods.Where(mod => mod.ForgeId is not null).ToDictionary(mod => mod.ForgeId!.Value);
        if (parents.Count == 0) return [];
        var states = (await Forge.AddonsOf(parents.Keys, token)).Where(addon => addon is { Detached: false, ModId: { } id } && parents.ContainsKey(id))
            .Select(addon => new AddonState(addon, addon.Best(parents[addon.ModId!.Value].Version), parents[addon.ModId.Value], mods.Find(mod => mod.AddonId == addon.Id))).ToList();
        for (var i = 0; i < states.Count; i++)
            if (states[i] is { Installed: { } own, Fit: { } fit } && own.Version == fit.Version && await IsReplaced(own, fit.Link, fit.Size, fit.Updated, token)) states[i] = states[i] with { Hotfix = true };
        return states;
    }

    public async Task<ModInstallResult> InstallAddon(int addonId, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        var addon = await Forge.Addon(addonId, token) ?? throw new HideoutException("Addon nicht gefunden");
        var parent = List().Find(mod => mod.ForgeId is not null && mod.ForgeId == addon.ModId) ?? throw new HideoutException($"{addon.Name} braucht erst die Mod, zu der es gehört");
        if (!parent.Enabled) throw new HideoutException($"Bitte zuerst {parent.Name} aktivieren");
        var version = addon.Best(parent.Version) ?? throw new HideoutException($"{addon.Name} gibt es noch nicht für {parent.Name} {parent.Version}");
        return await InstallAddonVersion(addon, version, false, progress, token);
    }

    /// <summary>Installierte Mods, die diese hier brauchen.</summary>
    public async Task<List<InstalledMod>> Dependents(InstalledMod mod, string spt, CancellationToken token = default)
    {
        if (mod.ForgeId is not { } wanted) return [];
        var others = List().Where(other => other.ForgeId is { } id && id != wanted).ToList();
        if (others.Count == 0) return [];
        var needs = await Forge.Dependencies(others.Select(other => (other.ForgeId!.Value, other.Version)), spt, token);
        return others.Where(other => needs.GetValueOrDefault(other.ForgeId!.Value)?.Exists(need => need.Id == wanted) == true).ToList();
    }

    private static string CacheFile(string id, string version) => Path.Combine(AppPaths.Cache, "mods", $"{id}-{string.Concat(version.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_'))}.archive");
    private static async Task<string> Fetch(string id, string name, string version, string link, long? size, DateTimeOffset? updated, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var file = CacheFile(id, version);
        var own = ModArchive.Current?.Locate(id, version);
        if (Forge.OnlyArchive && own is null) throw new HideoutException($"{name} {version} liegt nicht im Archiv");
        void Take() { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.Copy(own!, file, true); }
        if (own is not null && !File.Exists(file) && (size is null || new FileInfo(own).Length == size)) Take();
        if (Forge.OnlyArchive) { Take(); return file; }
        // Ohne Mod-Seite zählt, was im Archiv liegt, auch wenn die Größenangabe der Seite abweicht
        try { await Fetch(file, link, size, updated, progress, $"{name} {version} laden", token); }
        catch (HideoutException) when (own is not null) { Take(); }
        return file;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long?> Fetched = new();

    /// <summary>Autoren tauschen Dateien ohne neue Versionsnummer aus, die Größe auf der Mod-Seite hinkt dann hinterher.
    /// Sie entscheidet deshalb nur, ob neu geladen wird. Ob der Download taugt, zeigt das Archiv selbst.</summary>
    internal static async Task Fetch(string file, string link, long? size, DateTimeOffset? updated, IProgress<StepProgress>? progress, string label, CancellationToken token)
    {
        if (File.Exists(file))
        {
            var current = updated is null || File.GetLastWriteTimeUtc(file) >= updated.Value.UtcDateTime;
            if (current && (size is null || new FileInfo(file).Length == size || (Fetched.TryGetValue(file, out var seen) && seen == size))) return;
            File.Delete(file);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Ein alter Teildownload könnte noch von der ausgetauschten Datei stammen
        File.Delete(file + ".part");
        await Net.Download([link], file, Archives.IsReadable, progress, label, token);
        Fetched[file] = size;
    }
    private static Task<string> Fetch(ForgeAddon addon, ForgeAddonVersion version, IProgress<StepProgress>? progress, CancellationToken token) =>
        Fetch($"addon{addon.Id}", addon.Name.Trim(), version.Version, version.Link, version.Size, version.Updated, progress, token);

    private async Task<ModInstallResult> InstallVersion(int id, string name, ForgeVersion version, string spt, IProgress<StepProgress>? progress, CancellationToken token)
    {
        // Erst alles laden, dann ablegen: Bricht ein Download ab, passen Mod und Addon noch zusammen
        var addons = List().Where(mod => mod.ParentId == id).ToList();
        var known = addons.Count == 0 ? [] : await Forge.AddonsOf([id], token);
        var follow = known.Where(addon => addons.Exists(mod => mod.AddonId == addon.Id)).Select(addon => (Addon: addon, Fit: addon.Best(version.Version))).Where(pair => pair.Fit is not null).ToList();
        var file = await Fetch(id.ToString(), name, version.Version, version.Link, version.Size, version.Updated, progress, token);
        foreach (var (addon, fit) in follow) await Fetch(addon, fit!, progress, token);

        var result = await InstallArchive(file, new InstalledMod { Key = $"forge:{id}", ForgeId = id, Name = name, Version = version.Version, SptConstraint = version.SptConstraint ?? spt }, token);
        foreach (var (addon, fit) in follow)
            if (List().Find(mod => mod.AddonId == addon.Id) is { } old && (old.Version != fit!.Version || old is { Enabled: false, AutoOff: true })) result.KeptConfigs.AddRange((await InstallAddonVersion(addon, fit!, true, progress, token)).KeptConfigs);
        return result with { Notes = ParkUnfit(id) };
    }

    /// <summary>Schaltet Addons ab, die nicht zur jetzigen Version ihrer Mod passen. Gibt es später eine passende Version, kommen sie zurück.</summary>
    internal List<string> ParkUnfit(int modId)
    {
        if (List().Find(mod => mod.ForgeId == modId) is not { } parent) return [];
        var unfit = List().Where(mod => mod.ParentId == modId && mod.Enabled && !VersionRange.Matches(parent.Version, mod.ModConstraint)).ToList();
        foreach (var addon in unfit) Switch(addon.Key, false, true);
        return unfit.Select(addon => $"{addon.Name} ist aus, weil es das Addon für {parent.Name} {parent.Version} noch nicht gibt").ToList();
    }

    private async Task<ModInstallResult> InstallAddonVersion(ForgeAddon addon, ForgeAddonVersion version, bool keepOff, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var file = await Fetch(addon, version, progress, token);
        var key = $"addon:{addon.Id}";
        var off = keepOff && List().Find(mod => mod.Key == key) is { Enabled: false, AutoOff: false };
        var result = await InstallArchive(file, new InstalledMod { Key = key, AddonId = addon.Id, ParentId = addon.ModId, Name = addon.Name.Trim(), Version = version.Version, ModConstraint = version.ModConstraint }, token);
        if (off) Switch(key, false, false);
        return result;
    }

    public Task<ModInstallResult> InstallLocal(string archive, CancellationToken token = default)
    {
        var name = Path.GetFileNameWithoutExtension(archive);
        return InstallArchive(archive, new InstalledMod { Key = "local:" + name.ToLowerInvariant(), Name = name, Version = "lokal" }, token);
    }

    internal async Task<ModInstallResult> InstallArchive(string archive, InstalledMod info, CancellationToken token)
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
            if (old is { Enabled: false }) { if (old.AddonId is null) SetEnabled(old.Key, true); else Switch(old.Key, true, false); mods = List(); old = mods.Find(mod => mod.Key == info.Key); }
            var owners = mods.Where(mod => mod.Key != info.Key && mod.Enabled).SelectMany(mod => mod.Files.Select(file => (file, mod.Name))).ToLookup(pair => (pair.file.Area, pair.file.Path.ToLowerInvariant()), pair => pair.Name);
            // Lizenz und Anleitung liefern Mod und Addon oft beide mit, das ist kein Konflikt
            foreach (var place in staged.Keys.Where(place => IsPaper(place.Path) && owners[(place.Area, place.Path.ToLowerInvariant())].Any()).ToList()) staged.Remove(place);
            var clash = staged.Keys.FirstOrDefault(place => owners[(place.Area, place.Path.ToLowerInvariant())].Any());
            if (clash.Path is not null) throw new HideoutException($"{info.Name} überschreibt {clash.Path} aus {owners[(clash.Area, clash.Path.ToLowerInvariant())].First()}");

            if (old is null && Forge.OnlyArchive) ReturnSettings(ArchiveKey(info));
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

            var result = info with { Files = files, Installed = DateTimeOffset.UtcNow, ArchiveSize = new FileInfo(archive).Length };
            mods.RemoveAll(mod => mod.Key == info.Key);
            mods.Add(result);
            Save(mods);
            BringBack(result);
            return new ModInstallResult(result, kept);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    /// <summary>Schaltet eine Mod um. Ihre Addons gehen mit aus und kommen mit ihr zurück.</summary>
    public void SetEnabled(string key, bool enabled)
    {
        var mods = List();
        if (mods.Find(mod => mod.Key == key) is not { } mod || mod.Enabled == enabled) return;
        if (enabled && mod.ParentId is { } owner && mods.Find(other => other.ForgeId == owner) is { } parent)
        {
            if (!parent.Enabled) throw new HideoutException($"Bitte zuerst {parent.Name} aktivieren");
            if (!VersionRange.Matches(parent.Version, mod.ModConstraint)) throw new HideoutException($"{mod.Name} {mod.Version} passt nicht zu {parent.Name} {parent.Version}");
        }
        Switch(key, enabled, false);
        if (mod.ForgeId is not { } id) return;
        foreach (var addon in mods.Where(other => other.ParentId == id))
            if (!enabled && addon.Enabled) Switch(addon.Key, false, true);
            else if (enabled && addon.AutoOff && VersionRange.Matches(mod.Version, addon.ModConstraint)) Switch(addon.Key, true, false);
    }

    private void Switch(string key, bool enabled, bool auto)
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
        mods[index] = mods[index] with { Enabled = enabled, AutoOff = !enabled && auto };
        Save(mods);
        if (enabled) BringBack(mods[index]); else PutAway(mods[index]);
    }

    /// <summary>Entfernt eine Mod samt ihren Addons.</summary>
    public void Remove(string key)
    {
        var mods = List();
        if (mods.Find(mod => mod.Key == key) is not { } mod) return;
        if (mod.Enabled) foreach (var file in mod.Files) Delete(file);
        else if (Path.Combine(DisabledRoot, SafeKey(key)) is var parked && Directory.Exists(parked)) Directory.Delete(parked, true);
        mods.Remove(mod);
        Save(mods);
        PutAway(mod);
        if (mod.ForgeId is { } id) foreach (var addon in mods.Where(other => other.ParentId == id).ToList()) Remove(addon.Key);
    }

    public async Task<List<ForgeUpdate>> Updates(string spt, CancellationToken token = default)
    {
        var mods = List().Where(mod => mod.ForgeId is not null).Select(mod => (mod.ForgeId!.Value, mod.Version)).ToList();
        if (mods.Count == 0) return [];
        var (updates, current) = await Forge.Updates(mods, spt, token);
        // Installierte Vorabversionen kennt die Mod-Seite nicht. Für diese Mods zählt ihre neueste Version, sobald es dort eine gibt
        foreach (var (id, version) in mods.Where(mod => GitHubMods.Watches(mod.Item1)))
        {
            updates.RemoveAll(update => update.Current.ModId == id);
            if (GitHubMods.Next(version, await Forge.BestVersion(id, spt, token), ModArchive.Current?.Preview(id, spt)) is { } next)
                updates.Add(new ForgeUpdate(new ForgeUpdateCurrent(id, List().Find(mod => mod.ForgeId == id)?.Name ?? GitHubMods.NameOf(id), version), next));
        }
        return [.. updates, .. await Hotfixes(current, token)];
    }

    private async Task<List<ForgeUpdate>> Hotfixes(List<ForgeUpdateCurrent> current, CancellationToken token)
    {
        if (current.Count == 0) return [];
        var installed = List().Where(mod => mod.ForgeId is not null).ToDictionary(mod => mod.ForgeId!.Value);
        var pages = (await Forge.ByIds(current.Select(mod => mod.ModId), null, token)).DistinctBy(mod => mod.Id).ToDictionary(mod => mod.Id);
        var found = new System.Collections.Concurrent.ConcurrentBag<ForgeUpdate>();
        await Parallel.ForEachAsync(current, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (mod, stop) =>
        {
            if (installed.GetValueOrDefault(mod.ModId) is { } own && pages.GetValueOrDefault(mod.ModId)?.Versions?.Find(version => version.Version == own.Version) is { } version
                && await IsReplaced(own, version.Link, version.Size, version.Updated, stop)) found.Add(new ForgeUpdate(mod, version) { Hotfix = true });
        });
        return [.. found.OrderBy(update => update.Current.Name)];
    }

    /// <summary>Die Mod-Seite ändert ihren Zeitstempel auch ohne neue Datei. Er ist nur der Anlass, beim Anbieter selbst nachzusehen.</summary>
    private static async Task<bool> IsReplaced(InstalledMod own, string link, long? size, DateTimeOffset? updated, CancellationToken token) =>
        updated > own.Installed && IsReplaced(own, size, await Forge.Probe(link, updated, token));

    internal static bool IsReplaced(InstalledMod own, long? listed, RemoteFile? remote) =>
        remote?.Modified > own.Installed || (own.ArchiveSize is { } have && (remote?.Size ?? listed) is { } now && now != have);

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

    private string LeftoverRoot => Path.Combine(install.State, "reste");
    private static IEnumerable<string> ServerFolders(InstalledMod mod) => mod.Files.Where(file => file.Area == ModArea.Server && file.Path.Contains('/')).Select(file => file.Path.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Mods legen im eigenen Ordner Einstellungen und Daten an. Bleibt der ohne DLL liegen, meldet SPT bei jedem Start einen Fehler.
    /// Die Reste wandern deshalb zur Seite und kommen mit der Mod zurück.
    /// </summary>
    private void PutAway(InstalledMod mod)
    {
        foreach (var name in ServerFolders(mod))
        {
            var live = Locate(ModArea.Server, name);
            if (!Directory.Exists(live) || Directory.EnumerateFiles(live, "*.dll").Any()) continue;
            if (List().Any(other => other.Key != mod.Key && other.Enabled && ServerFolders(other).Contains(name, StringComparer.OrdinalIgnoreCase))) continue;
            MoveFiles(live, SafePath.Combine(LeftoverRoot, name), true);
        }
    }

    private void BringBack(InstalledMod mod)
    {
        foreach (var name in ServerFolders(mod))
            if (SafePath.Combine(LeftoverRoot, name) is var parked && Directory.Exists(parked)) MoveFiles(parked, Locate(ModArea.Server, name), false);
    }

    private static void MoveFiles(string from, string to, bool overwrite)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            if (!overwrite && File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target, overwrite);
        }
        // Von innen nach außen, übrig bleibt nur, was nicht umziehen durfte
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories).OrderByDescending(folder => folder.Length).Append(from))
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static bool IsPaper(string path) => Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileNameWithoutExtension(path).ToUpperInvariant() is "LICENSE" or "LICENCE" or "README" or "CHANGELOG" or "CREDITS" or "NOTICE";
    private static string SafeKey(string key) => string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
    private string AreaRoot(ModArea area) => area switch { ModArea.Server => install.ServerMods, ModArea.Client => install.SyncRoot, _ => install.Root };
    private string Locate(ModArea area, string path) => SafePath.Combine(AreaRoot(area), path);

    private void Delete(ModFile file)
    {
        var path = Locate(file.Area, file.Path);
        if (!File.Exists(path)) return;
        try { File.Delete(path); }
        // Das Programm der Mod läuft gerade noch, daran soll ein Update nicht scheitern
        catch (UnauthorizedAccessException) when (file.Area == ModArea.Root) { return; }
        SafePath.DeleteEmptyParents(path, AreaRoot(file.Area));
    }

    /// <summary>Eigenes Einstellungsprogramm einer Server-Mod, etwa Greed.exe von SVM. Es liegt lose im Archiv und wird nicht mitinstalliert.</summary>
    public string? Program(string folder)
    {
        if (!OperatingSystem.IsWindows() || Owner(folder) is not { } mod || CacheFile(mod.ForgeId.ToString()!, mod.Version) is var archive && !File.Exists(archive)) return null;
        return Archives.List(archive).FirstOrDefault(entry => !entry.Contains('/') && entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Legt das Programm in den Spielordner, wo es seine Mod sucht, und liefert den Pfad.</summary>
    public async Task<string> PlaceProgram(string folder, CancellationToken token = default)
    {
        if (Program(folder) is not { } name || Owner(folder) is not { } mod) throw new HideoutException("Diese Mod hat kein eigenes Programm");
        var target = Locate(ModArea.Root, name);
        if (File.Exists(target)) return target;
        var staging = Path.Combine(install.State, "staging", Guid.NewGuid().ToString("N"));
        try { await Task.Run(() => Archives.Extract(CacheFile(mod.ForgeId.ToString()!, mod.Version), staging, entry => entry == name ? target : null, null, token), token); }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
        var mods = List();
        mods.Find(other => other.Key == mod.Key)?.Files.Add(new ModFile(ModArea.Root, name, Hashes.Sha256(target)));
        Save(mods);
        return target;
    }

    /// <summary>Verwaltete Mod, zu der ein Ordner in user/mods gehört.</summary>
    public InstalledMod? Owner(string folder) => List().Find(mod => mod is { Enabled: true, ForgeId: not null } && mod.Files.Exists(file => file.Area == ModArea.Server && file.Path.StartsWith(Path.GetFileName(folder) + "/", StringComparison.OrdinalIgnoreCase)));
}
