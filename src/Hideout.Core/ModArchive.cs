using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Core;

public sealed record ArchiveItem(string Name, string Detail);
public sealed record ArchiveSection(string Title, string Hint, long Size, List<ArchiveItem> Items);
public sealed record ArchiveResult(int Added, int Present, List<string> Failed)
{
    /// <summary>Gesetzt, wenn die Mod-Seite den Rest gerade nicht hergibt.</summary>
    public string? Paused { get; init; }
}
/// <summary>Modliste einer SPT-Version, nach Beliebtheit sortiert.</summary>
public sealed record ArchiveCatalog(string Spt, DateTimeOffset Loaded, List<ForgeMod> Mods)
{
    public Dictionary<int, List<ForgeDependency>> Needs { get; init; } = [];
    public List<ForgeAddon> Addons { get; init; } = [];
}

/// <summary>Eigenes Archiv für die Zeit nach der Abschaltung der SPT-Seiten. Es darf auf mehrere Ordner verteilt sein, gelesen wird aus allen, geschrieben in den ersten.</summary>
public sealed class ModArchive(IReadOnlyList<string> roots)
{
    /// <summary>SPT-Linien, für die das Archiv Mods und Pakete sammelt.</summary>
    public static readonly string[] Lines = ["5.0", "4.1"];
    private static readonly string[] Known = ["5.0.1", "4.1.7"];
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(24);
    /// <summary>Abstand zwischen zwei Downloads, damit auch lange Listen die Mod-Seite nicht belasten.</summary>
    internal static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Archiv dieses Rechners. Die Downloads greifen darauf zurück, wenn die SPT-Seiten nicht antworten.</summary>
    public static ModArchive? Current { get; set; }
    public static ModArchive? From(AppSettings settings) => settings.ArchiveFolders() is { Count: > 0 } folders ? new ModArchive(folders) : null;

    public IReadOnlyList<string> Roots { get; } = roots;
    private string Target => Directory.Exists(Roots[0]) ? Roots[0] : throw new HideoutException($"Der Archivordner {Roots[0]} ist nicht erreichbar");
    private IEnumerable<string> Folders(params string[] parts) => Roots.Select(root => Path.Combine([root, .. parts])).Where(Directory.Exists);
    internal IEnumerable<string> Files(string folder, string pattern) => Folders(folder).SelectMany(path => Directory.GetFiles(path, pattern)).Where(Finished);
    internal string Folder(string name) => Directory.CreateDirectory(Path.Combine(Target, name)).FullName;
    private static bool Finished(string file) => Path.GetExtension(file) is not (".part" or ".laden");

    /// <summary>Neueste Version je Linie, ohne Server und ohne Liste im Archiv die zuletzt bekannte.</summary>
    public static async Task<List<string>> Versions(CancellationToken token = default)
    {
        List<SptRelease> releases;
        try { releases = await ReleaseService.Releases(token); } catch (HideoutException) { releases = []; }
        return Lines.Select((line, index) => releases.Select(release => release.FullVersion).FirstOrDefault(version => version.StartsWith(line + ".")) ?? Known[index]).ToList();
    }

    /// <summary>Was schon da ist, nach Art gruppiert.</summary>
    public List<ArchiveSection> Sections()
    {
        List<(FileInfo File, string Root)> Files(string pattern, params string[] parts) => Roots.Select(root => (Root: root, Folder: Path.Combine([root, .. parts]))).Where(entry => Directory.Exists(entry.Folder))
            .SelectMany(entry => new DirectoryInfo(entry.Folder).GetFiles(pattern).Where(file => Finished(file.Name)).Select(file => (file, entry.Root))).OrderBy(entry => entry.file.Name, StringComparer.OrdinalIgnoreCase).ToList();
        string Place(string root) => Roots.Count > 1 ? " · " + root : "";
        ArchiveSection Section(string title, string hint, string pattern, Func<FileInfo, string>? name, params string[] parts)
        {
            var files = Files(pattern, parts);
            return new(title, hint, files.Sum(entry => entry.File.Length), files.Select(entry => new ArchiveItem(name?.Invoke(entry.File) ?? entry.File.Name, Text.Size(entry.File.Length) + Place(entry.Root))).ToList());
        }

        var full = Files("SPT-*.zip.*").GroupBy(entry => (Name: Path.GetFileNameWithoutExtension(entry.File.Name), entry.Root)).ToList();
        return
        [
            new("Vollsicherungen", "Ganzer Spielordner in Teilen", full.Sum(parts => parts.Sum(part => part.File.Length)), full.Select(parts => new ArchiveItem(parts.Key.Name, $"{parts.Count()} Teile · {Text.Size(parts.Sum(part => part.File.Length))}{Place(parts.Key.Root)}")).ToList()),
            Section("SPT-Pakete", "Server und Launcher", "*.7z", null, Packages),
            PatchSection(),
            Section("Quellcode", "Git-Repositories, zurückholen mit „git clone datei.bundle“", "*.bundle", file => Path.GetFileNameWithoutExtension(file.Name).Replace("__", "/"), "Quellcode"),
            Section("NuGet-Pakete", "Zum Bauen und Portieren von Mods", "*.nupkg", null, "NuGet-Pakete"),
            Section("Mods", "Alle Dateien im Mod-Ordner, auch für andere SPT-Versionen", "*-*", null, "Mods"),
            SettingsSection(),
        ];
    }

    private ArchiveSection SettingsSection()
    {
        var names = Catalogs().SelectMany(catalog => catalog.Mods).DistinctBy(mod => mod.Id).ToDictionary(mod => mod.Id.ToString(), mod => mod.Name);
        var mods = Folders("Einstellungen").SelectMany(Directory.GetDirectories).Where(folder => !folder.EndsWith(".neu")).Select(folder => (Name: Path.GetFileName(folder), Files: new DirectoryInfo(folder).GetFiles("*", SearchOption.AllDirectories))).ToList();
        return new("Einstellungen", "Von Mods, die ins Archiv verschoben wurden. Kommen beim Installieren aus dem Archiv zurück", mods.Sum(mod => mod.Files.Sum(file => file.Length)),
            mods.Select(mod => new ArchiveItem(names.GetValueOrDefault(mod.Name, mod.Name), $"{mod.Files.Length} {(mod.Files.Length == 1 ? "Datei" : "Dateien")} · {mod.Files.Max(file => file.LastWriteTime):dd.MM.yyyy}")).ToList());
    }

    private const string Packages = "SPT-Pakete";

    /// <summary>Paket, Liste oder Patch-Baustein nach Dateinamen.</summary>
    public string? FindPackage(string name) => Folders(Packages).Concat(Folders(Packages, "patches")).Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    private List<(PatchDocument Document, string File, int Blobs, List<FileInfo> Have)> PatchFiles()
    {
        var result = new List<(PatchDocument, string, int, List<FileInfo>)>();
        foreach (var file in Folders(Packages, "patches").SelectMany(folder => Directory.GetFiles(folder, "*-*.json")))
        {
            PatchDocument? document;
            try { document = CoreJson.Load<PatchDocument>(file); } catch (JsonException) { continue; }
            if (document?.Entries is null) continue;
            var blobs = document.Entries.Select(entry => entry.Blob).OfType<string>().Distinct().ToList();
            result.Add((document, file, blobs.Count, blobs.Select(FindPackage).OfType<string>().Select(path => new FileInfo(path)).ToList()));
        }
        return result;
    }

    /// <summary>Vollständig archivierte Patches in der Form, die der SPT-Server liefert.</summary>
    public List<SptPatch> Patches() => PatchFiles().Where(patch => patch.Have.Count == patch.Blobs)
        .Select(patch => new SptPatch(patch.Document.SourceClientVersion, patch.Document.TargetClientVersion, Hashes.Sha256(patch.File), [new("Archiv", null, null, null, $"https://archiv.invalid/patches/{Path.GetFileName(patch.File)}")]))
        .DistinctBy(patch => (patch.SourceClientVersion, patch.TargetClientVersion)).ToList();

    private ArchiveSection PatchSection()
    {
        var files = PatchFiles();
        return new("Patches", "Bringen EFT auf den Stand, den SPT braucht", files.Sum(patch => patch.Have.Sum(blob => blob.Length)), files.Select(patch => new ArchiveItem($"EFT {patch.Document.SourceClientVersion} auf {patch.Document.TargetClientVersion}",
            patch.Have.Count == patch.Blobs ? $"vollständig · {Text.Size(patch.Have.Sum(blob => blob.Length))}" : $"unvollständig, {patch.Have.Count} von {patch.Blobs} Teilen")).ToList());
    }

    /// <summary>Neuestes Paket je Linie und alle Patches, die vom neuesten EFT dorthin führen.</summary>
    internal static (List<SptRelease> Releases, List<SptPatch> Route) Wanted(List<SptRelease> releases, List<SptPatch> patches)
    {
        var chosen = Lines.Select(line => releases.Find(release => release.FullVersion.StartsWith(line + "."))).OfType<SptRelease>().ToList();
        if (patches.Count == 0) return (chosen, []);
        var newest = patches.Max(patch => patch.SourceClientVersion);
        return (chosen, chosen.SelectMany(release => ReleaseService.Route(patches, newest, release.Build)).Distinct().ToList());
    }

    /// <summary>Holt die neuesten SPT-Pakete und die Patches vom neuesten EFT dorthin.</summary>
    public async Task AddPackages(IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Target, Packages)).FullName;
        var (releases, patches) = await ReleaseService.Offer(token);
        var (chosen, route) = Wanted(releases, patches);
        foreach (var release in chosen) await SptInstaller.DownloadPackage(release, folder, progress, token);
        foreach (var patch in route)
            await SptInstaller.DownloadPatch(patch, Directory.CreateDirectory(Path.Combine(folder, "patches")).FullName, progress, token);
        // Die Listen zuletzt: Sie sollen nichts versprechen, was nicht da ist
        CoreJson.Save(Path.Combine(folder, "release.json"), new ReleaseList(releases));
        CoreJson.Save(Path.Combine(folder, "mirrors.json"), new PatchList(patches));
    }

    /// <summary>Blendet die Mod-Seite eine Mod aus, bliebe ihre archivierte Datei ohne Eintrag unbenutzbar. Solche Einträge ziehen mit um.</summary>
    internal static List<ForgeMod> WithVanished(List<ForgeMod> fresh, List<ForgeMod> old, ILookup<string, string> index) =>
        [.. fresh, .. old.Where(mod => index.Contains(mod.Id.ToString()) && !fresh.Exists(known => known.Id == mod.Id))];

    /// <summary>Alle Mods für eine SPT-Version. Die Liste liegt im Archiv und bleibt damit auch ohne Mod-Seite lesbar.</summary>
    public async Task<ArchiveCatalog> Catalog(string spt, bool reload = false, CancellationToken token = default)
    {
        if (spt.StartsWith(GitHubMods.Line + ".")) await RefreshPreviews(reload, token);
        var saved = Saved(spt);
        if (saved?.Spt == spt && !reload && DateTimeOffset.Now - saved.Loaded < Fresh) return saved;
        try
        {
            var mods = await Forge.Popular(spt, token);
            if (mods.Count == 0 && saved is not null) return saved;
            // Was über archivierte Mods schon bekannt ist, bleibt erhalten
            var old = Stored().Find(known => known.Spt == spt);
            // Mods mit ungenauer Angabe wie „5“ fehlen in der Liste, stehen aber in der einer anderen SPT-Version
            var others = Stored().Where(known => known.Spt != spt).SelectMany(known => known.Mods).Where(mod => Fit(mod, spt) is not null).DistinctBy(mod => mod.Id).ToList();
            var catalog = new ArchiveCatalog(spt, DateTimeOffset.Now, WithVanished(WithVanished(mods, others, Index()), old?.Mods ?? [], Index())) { Needs = old?.Needs ?? [], Addons = old?.Addons ?? [] };
            CoreJson.Save(Path.Combine(Target, "Verzeichnis", $"mods-{spt}.json"), catalog);
            return Saved(spt) ?? catalog;
        }
        catch (Exception ex) when (saved is not null && (ex is HttpRequestException or JsonException or RateLimitException || (ex is OperationCanceledException && !token.IsCancellationRequested))) { return saved; }
    }

    /// <summary>Merkt sich Abhängigkeiten und Addons archivierter Mods, ohne Mod-Seite sind sie nicht mehr zu erfahren.</summary>
    internal async Task<(Dictionary<int, List<ForgeDependency>> Needs, List<ForgeAddon> Addons)> Learn(IReadOnlyList<(int Id, string Version)> mods, string spt, CancellationToken token)
    {
        if (mods.Count == 0) return ([], []);
        // Vorabversionen kennt die Mod-Seite nicht, was sie brauchen, steht bei uns
        var previews = Previews().Where(preview => mods.Any(mod => mod.Id == preview.Id && mod.Version == preview.Version.Version)).ToList();
        var listed = mods.Where(mod => !previews.Exists(preview => preview.Id == mod.Id)).ToList();
        var needs = listed.Count == 0 ? [] : await Forge.Dependencies(listed, spt, token);
        foreach (var preview in previews) needs[preview.Id] = Needs(preview);
        var addons = await Forge.AddonsOf(needs.Values.SelectMany(list => list.Select(need => need.Id)).Concat(mods.Select(mod => mod.Id)), token);
        if (!Forge.IsOffline && Stored().Find(known => known.Spt == spt) is { } catalog)
        {
            var all = new Dictionary<int, List<ForgeDependency>>(catalog.Needs);
            // Konflikte gelten nur zwischen den gemeinsam abgefragten Mods und sagen hier nichts aus
            foreach (var mod in listed) all[mod.Id] = (needs.GetValueOrDefault(mod.Id) ?? []).Select(need => need with { Dependencies = null, Conflict = false }).ToList();
            CoreJson.Save(Path.Combine(Target, "Verzeichnis", $"mods-{spt}.json"), catalog with { Needs = all, Addons = addons.Concat(catalog.Addons).DistinctBy(addon => addon.Id).ToList() });
        }
        return (needs, addons);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Written, ArchiveCatalog? Catalog)> Read = new();
    private List<ArchiveCatalog> Catalogs()
    {
        var (stored, previews) = (Stored(), Previews());
        if (previews.Count == 0) return stored;
        var details = stored.SelectMany(catalog => catalog.Mods).DistinctBy(mod => mod.Id).ToList();
        return stored.Select(catalog => !catalog.Spt.StartsWith(GitHubMods.Line + ".") ? catalog : catalog with
        {
            Mods = GitHubMods.Merge(catalog.Mods, previews, catalog.Spt, details),
            Needs = previews.Aggregate(new Dictionary<int, List<ForgeDependency>>(catalog.Needs), (all, preview) => { all.TryAdd(preview.Id, Needs(preview)); return all; }),
        }).ToList();
    }

    private static List<ForgeDependency> Needs(ModPreview preview) => preview.Needs.Select(id => new ForgeDependency(id, GitHubMods.NameOf(id), null, false, null)).ToList();
    private string? PreviewFile => Folders("Verzeichnis").Select(folder => Path.Combine(folder, "vorab.json")).FirstOrDefault(File.Exists);
    private PreviewList? LoadPreviews() { try { return PreviewFile is { } file ? CoreJson.Load<PreviewList>(file) : null; } catch (JsonException) { return null; } }
    internal List<ModPreview> Previews() => LoadPreviews()?.Mods ?? [];
    internal ModPreview? Preview(int id, string spt) => spt.StartsWith(GitHubMods.Line + ".") ? Previews().Find(preview => preview.Id == id) : null;

    internal async Task RefreshPreviews(bool force, CancellationToken token)
    {
        var known = LoadPreviews();
        if (!force && known is not null && DateTimeOffset.Now - known.Loaded < TimeSpan.FromHours(6)) return;
        var mods = await GitHubMods.Load(known?.Mods ?? [], token);
        if (mods.Count > 0) CoreJson.Save(Path.Combine(Target, "Verzeichnis", "vorab.json"), new PreviewList(DateTimeOffset.Now, mods));
    }

    private List<ArchiveCatalog> Stored() => Folders("Verzeichnis").SelectMany(folder => Directory.GetFiles(folder, "mods-*.json")).Select(file =>
    {
        var written = File.GetLastWriteTimeUtc(file);
        if (Read.TryGetValue(file, out var hit) && hit.Written == written) return hit.Catalog;
        ArchiveCatalog? catalog;
        try { catalog = CoreJson.Load<ArchiveCatalog>(file); } catch (JsonException) { catalog = null; }
        Read[file] = (written, catalog);
        return catalog;
    }).OfType<ArchiveCatalog>().OrderByDescending(catalog => catalog.Loaded).ToList();
    private ArchiveCatalog? Saved(string spt) { var all = Catalogs(); return all.Find(catalog => catalog.Spt == spt) ?? all.Find(catalog => SptInstaller.SameLine(catalog.Spt, spt)); }

    // Antworten anstelle der Mod-Seite
    public bool HasCatalog => Folders("Verzeichnis").Any(folder => Directory.EnumerateFiles(folder, "mods-*.json").Any());
    private IEnumerable<ForgeMod> Listed(string? spt) => spt is null ? Catalogs().SelectMany(catalog => catalog.Mods).DistinctBy(mod => mod.Id) : Saved(spt)?.Mods ?? [];

    /// <summary>Nur Mods, deren Datei auch da ist.</summary>
    internal List<ForgeMod> Search(string text, string? spt)
    {
        var index = Index();
        return Listed(spt).Where(mod => (string.IsNullOrWhiteSpace(text) || $"{mod.Name} {mod.Teaser}".Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)) && (spt is null ? index.Contains(mod.Id.ToString()) : Stored(index, mod, spt) is not null)).Take(30).ToList();
    }
    internal List<ForgeMod> ByIds(IEnumerable<int> ids, string? spt)
    {
        var (wanted, index) = (ids.ToHashSet(), Index());
        return Listed(spt).Where(mod => wanted.Contains(mod.Id) && (spt is null || Stored(index, mod, spt) is not null)).ToList();
    }
    internal ForgeVersion? Best(int id, string spt) => Listed(spt).FirstOrDefault(mod => mod.Id == id) is { } mod ? Stored(Index(), mod, spt) : null;
    public static ForgeVersion? Stored(ILookup<string, string> index, ForgeMod mod, string spt) => mod.Versions?.Find(version => Suits(version, spt) && Has(index, mod.Id.ToString(), version.Version));

    internal Dictionary<int, List<ForgeDependency>> Dependencies(IEnumerable<int> ids, string spt)
    {
        var (catalog, index) = (Saved(spt), Index());
        return ids.Distinct().Where(id => catalog?.Needs.ContainsKey(id) == true).ToDictionary(id => id, id => catalog!.Needs[id].Select(need => need with
        {
            Latest = catalog.Mods.Find(mod => mod.Id == need.Id) is { } mod && Stored(index, mod, spt) is { } own ? own : need.Latest is { } latest && Has(index, need.Id.ToString(), latest.Version) ? latest : null,
        }).ToList());
    }

    internal List<ForgeAddon> Addons(bool byAddon, IEnumerable<int> ids)
    {
        var (wanted, index) = (ids.ToHashSet(), Index());
        return Catalogs().SelectMany(catalog => catalog.Addons).DistinctBy(addon => addon.Id).Where(addon => byAddon ? wanted.Contains(addon.Id) : addon.ModId is { } id && wanted.Contains(id))
            .Select(addon => addon with { Versions = addon.Versions?.Where(version => Has(index, $"addon{addon.Id}", version.Version)).ToList() }).ToList();
    }

    internal List<ForgeUpdate> Updates(IEnumerable<(int Id, string Version)> mods, string spt) => mods.Select(mod => (mod, Best: Best(mod.Id, spt)))
        .Where(pair => pair.Best is { } best && VersionRange.Parse(best.Version) > VersionRange.Parse(pair.mod.Version))
        .Select(pair => new ForgeUpdate(new ForgeUpdateCurrent(pair.mod.Id, Listed(spt).First(known => known.Id == pair.mod.Id).Name, pair.mod.Version), pair.Best!)).ToList();

    /// <summary>Neueste Version für diese SPT-Version. Null, wenn die Liste sie nicht nennt, sie enthält je Mod nur die letzten zehn.</summary>
    public static ForgeVersion? Fit(ForgeMod mod, string spt) => mod.Versions?.Find(version => Suits(version, spt));
    private static bool Suits(ForgeVersion version, string spt) => !string.IsNullOrWhiteSpace(version.SptConstraint) && VersionRange.Matches(spt, Loose(version.SptConstraint));
    /// <summary>Manche Autoren schreiben „5“, „5.0“ oder „5.0.X“ und meinen die ganze Linie. Streng gelesen passte das zu keiner SPT-Version.</summary>
    private static string Loose(string constraint) => Regex.Replace(constraint.ToLowerInvariant(), @"(?<![\d.<>=!~^])(\d+(?:\.\d+)?)(?![\d.])", "$1.x");

    private static string Safe(string version) => Regex.Replace(version, "[^0-9A-Za-z.+-]", "_");
    internal static string FileStem(string key, string name, string version)
    {
        var clean = Regex.Replace(name, @"[^\w .()-]", "").Trim();
        return $"{key}-{(clean.Length > 60 ? clean[..60].Trim() : clean)}-{Safe(version)}";
    }

    /// <summary>Nur die Mods, die es für die neueste Linie noch nicht gibt. Ältere Fassungen dienen allein als Vorlage zum Portieren.</summary>
    public static List<ForgeMod> OnlyUnported(ArchiveCatalog older, ArchiveCatalog newest)
    {
        var ported = newest.Mods.Select(mod => mod.Id).ToHashSet();
        return older.Mods.Where(mod => !ported.Contains(mod.Id) && Fit(mod, newest.Spt) is null).ToList();
    }

    /// <summary>Ältere Fassungen von Mods, zu denen auch die für die neueste SPT-Linie oder eine neuere da ist.</summary>
    public List<FileInfo> Superseded(string main)
    {
        var known = Catalogs().SelectMany(catalog => catalog.Mods.Select(mod => (mod, catalog.Spt))).ToLookup(entry => entry.mod.Id, entry => entry.mod);
        var result = new List<FileInfo>();
        // Addons bleiben außen vor, sie gehören zu einer bestimmten Version ihrer Mod
        foreach (var files in Files("Mods", "*-*").GroupBy(file => Path.GetFileName(file).Split('-')[0]).Where(group => int.TryParse(group.Key, out _) && group.Count() > 1))
        {
            var versions = known[int.Parse(files.Key)].SelectMany(mod => mod.Versions ?? []).DistinctBy(version => version.Version).ToList();
            var rated = files.Select(file => (File: file, Version: versions.Find(version => Path.GetFileNameWithoutExtension(file).EndsWith("-" + Safe(version.Version), StringComparison.OrdinalIgnoreCase)))).ToList();
            // Was sich nicht zuordnen lässt, bleibt liegen
            if (rated.Exists(entry => entry.Version is null)) continue;
            var keep = rated.OrderByDescending(entry => Suits(entry.Version!, main)).ThenByDescending(entry => VersionRange.Parse(entry.Version!.Version)).First().Version!.Version;
            result.AddRange(rated.Where(entry => entry.Version!.Version != keep).Select(entry => new FileInfo(entry.File)));
        }
        return result;
    }

    /// <summary>Dateinamen im Mod-Ordner, einmal gelesen für viele Abfragen.</summary>
    public ILookup<string, string> Index() => Folders("Mods").SelectMany(Directory.GetFiles).Where(file => Finished(file) && Path.GetFileName(file).Contains('-'))
        .Select(file => Path.GetFileNameWithoutExtension(file)).ToLookup(stem => stem[..stem.IndexOf('-')]);
    public static bool Has(ILookup<string, string> index, string key, string? version) => version is null ? index.Contains(key) : index[key].Any(stem => stem.EndsWith("-" + Safe(version), StringComparison.OrdinalIgnoreCase));

    /// <summary>Archivierte Datei einer Mod, bei Addons mit dem Schlüssel „addon12“.</summary>
    public string? Locate(string key, string version) => Folders("Mods").SelectMany(folder => Directory.GetFiles(folder, key + "-*")).FirstOrDefault(file => Finished(file) && Path.GetFileNameWithoutExtension(file).EndsWith("-" + Safe(version), StringComparison.OrdinalIgnoreCase));

    /// <summary>Ersetzt die archivierten Einstellungen einer Mod.</summary>
    internal void KeepSettings(string key, IReadOnlyList<(ModArea Area, string Path, string Source)> files)
    {
        if (files.Count == 0) return;
        var folder = Path.Combine(Folder("Einstellungen"), key);
        // Erst vollständig daneben, dann tauschen: Ein Abbruch kostet so nie die alte Fassung
        var fresh = folder + ".neu";
        if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
        foreach (var (area, path, source) in files)
        {
            var target = SafePath.Combine(Path.Combine(fresh, area.ToString()), path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(fresh, folder);
    }

    internal List<(ModArea Area, string Path, string Source)> Settings(string key) => Folders("Einstellungen", key).Take(1).SelectMany(folder => Enum.GetValues<ModArea>().Select(area => (area, root: Path.Combine(folder, area.ToString()))).Where(entry => Directory.Exists(entry.root))
        .SelectMany(entry => Directory.GetFiles(entry.root, "*", SearchOption.AllDirectories).Select(file => (entry.area, Path.GetRelativePath(entry.root, file).Replace('\\', '/'), file)))).ToList();

    /// <summary>Sorgt dafür, dass genau die installierte Version im Archiv liegt.</summary>
    internal async Task Keep(InstalledMod mod, string cached, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var key = mod.AddonId is { } addon ? $"addon{addon}" : mod.ForgeId!.Value.ToString();
        if (Locate(key, mod.Version) is { } present && Archives.IsReadable(present)) return;
        progress?.Report(new StepProgress($"{mod.Name} archivieren"));
        if (File.Exists(cached) && Archives.IsReadable(cached))
        {
            var target = Path.Combine(Folder("Mods"), FileStem(key, mod.Name, mod.Version) + Extension(cached));
            await Task.Run(() => File.Copy(cached, target + ".part", true), token);
            File.Move(target + ".part", target, true);
            return;
        }
        var link = mod.AddonId is { } id ? (await Forge.Addon(id, token))?.Versions?.Find(version => version.Version == mod.Version)?.Link
            : (await Forge.ByIds([mod.ForgeId!.Value], null, token)).FirstOrDefault()?.Versions?.Find(version => version.Version == mod.Version)?.Link;
        if (link is null) throw new HideoutException($"{mod.Name} {mod.Version} wird nicht mehr angeboten und bleibt deshalb installiert");
        await Fetch(Folder("Mods"), key, mod.Name, new ForgeVersion(0, mod.Version, link, null, null, null, null), progress, $"{mod.Name} {mod.Version} laden", token);
    }

    /// <summary>Lädt Mods samt Abhängigkeiten und Fika-Addons nacheinander. Einzelne Fehler halten den Rest nicht auf, eine Sperre der Mod-Seite schon.</summary>
    public async Task<ArchiveResult> Add(IReadOnlyList<ForgeMod> mods, string spt, IProgress<StepProgress>? progress = null, CancellationToken token = default, bool replace = false)
    {
        progress?.Report(new StepProgress("Abhängigkeiten prüfen"));
        var failed = new List<string>();
        var jobs = new Dictionary<string, (string Name, ForgeVersion Version)>();
        foreach (var mod in mods)
        {
            var version = Fit(mod, spt) ?? await Forge.BestVersion(mod.Id, spt, token);
            if (version is null) failed.Add($"{mod.Name} (keine Datei für SPT {spt})"); else jobs[mod.Id.ToString()] = (mod.Name, version);
        }
        var (needs, addons) = await Learn(jobs.Select(job => (int.Parse(job.Key), job.Value.Version.Version)).ToList(), spt, token);
        // Gibt es eine Abhängigkeit schon für die neueste Linie, gehört nur diese Fassung ins Archiv
        var main = (await Versions(token))[0];
        var newer = spt == main ? [] : (await Catalog(main, token: token)).Mods.ToDictionary(mod => mod.Id);
        foreach (var need in needs.Values.SelectMany(list => list))
            if (!jobs.ContainsKey(need.Id.ToString()))
            {
                if (newer.TryGetValue(need.Id, out var ported) && (Fit(ported, main) ?? await Forge.BestVersion(need.Id, main, token)) is { } better) { jobs[need.Id.ToString()] = (ported.Name, better); continue; }
                // Bei Konflikten nennt die Mod-Seite keine Version, fürs Archiv zählt dann die neueste
                if ((need.Latest ?? await Forge.BestVersion(need.Id, spt, token)) is { } latest) jobs[need.Id.ToString()] = (need.Name, latest); else failed.Add($"{need.Name} (Abhängigkeit, keine Datei für SPT {spt})");
            }
        foreach (var addon in addons.Where(addon => addon is { ForFika: true, Detached: false }))
            if (jobs.TryGetValue(addon.ModId.ToString()!, out var parent) && addon.Best(parent.Version.Version) is { } fit)
                jobs.TryAdd($"addon{addon.Id}", (addon.Name.Trim(), new ForgeVersion(fit.Id, fit.Version, fit.Link, null, fit.Size, null, null, fit.Updated)));

        var index = Index();
        var open = jobs.Where(job => !Has(index, job.Key, job.Value.Version.Version) || (replace && mods.Any(mod => mod.Id.ToString() == job.Key))).ToList();
        var folder = Directory.CreateDirectory(Path.Combine(Target, "Mods")).FullName;
        var (size, free) = (open.Sum(job => job.Value.Version.Size ?? 0), new DriveInfo(folder).AvailableFreeSpace);
        if (free < size + (1L << 30)) throw new HideoutException($"In {folder} sind nur {Text.Size(free)} frei, nötig sind über {Text.Size(size)}. Wähle oben einen anderen Ordner als Ziel.");
        var added = 0;
        for (var i = 0; i < open.Count; i++)
        {
            var (key, (name, version)) = open[i];
            try
            {
                if (i > 0) await Task.Delay(Pause, token);
                await Fetch(folder, key, name, version, progress, $"{i + 1} von {open.Count}: {name}", token);
                added++;
            }
            catch (RateLimitException ex) { return new ArchiveResult(added, jobs.Count - open.Count, failed) { Paused = $"{open.Count - i} fehlen noch. {ex.Message}" }; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or HideoutException) { failed.Add(name); }
        }
        return new ArchiveResult(added, jobs.Count - open.Count, failed);
    }

    private static async Task Fetch(string folder, string key, string name, ForgeVersion version, IProgress<StepProgress>? progress, string label, CancellationToken token)
    {
        var stem = Path.Combine(folder, FileStem(key, name, version.Version));
        var loading = stem + ".laden";
        File.Delete(loading);
        File.Delete(loading + ".part");
        for (var attempt = 0; ; attempt++)
        {
            try { await Net.Download([version.Link], loading, Archives.IsReadable, progress, label, token); break; }
            catch (RateLimitException ex) when (attempt == 0 && ex.Wait <= TimeSpan.FromMinutes(5))
            {
                progress?.Report(new StepProgress($"{label}: Mod-Seite bittet um {ex.Wait.TotalSeconds:0} s Pause"));
                await Task.Delay(ex.Wait, token);
            }
        }
        File.Move(loading, stem + Extension(loading), true);
    }

    internal static string Extension(string file)
    {
        Span<byte> head = stackalloc byte[4];
        using var stream = File.OpenRead(file);
        _ = stream.ReadAtLeast(head, 4, false);
        return head switch { [0x37, 0x7A, 0xBC, 0xAF] => ".7z", [0x52, 0x61, 0x72, 0x21] => ".rar", [0x1F, 0x8B, ..] => ".tar.gz", _ => ".zip" };
    }
}
