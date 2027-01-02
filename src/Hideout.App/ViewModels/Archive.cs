using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;

namespace Hideout.App.ViewModels;

public sealed record ArchiveGroup(ArchiveSection Section)
{
    public string Header => $"{Section.Title} · {(Section.Items.Count == 0 ? "leer" : $"{Section.Items.Count} · {Text.Size(Section.Size)}")}";
}

/// <summary>Ein Ordner des Archivs. In den ersten kommt alles Neue.</summary>
public sealed record ArchiveFolder(string Path, bool IsTarget, bool CanRemove)
{
    public bool CanTarget => !IsTarget;
    public string Info => !Directory.Exists(Path) ? "nicht erreichbar" : $"{Text.Size(new DriveInfo(Path).AvailableFreeSpace)} frei{(IsTarget ? " · Neues kommt hierhin" : "")}{(CanRemove ? "" : " · auch für Vollsicherungen")}";
}

public sealed partial class ArchiveRow(ForgeMod mod, ForgeVersion? version, string? stored, bool canInstall, string? installed, Action changed) : ObservableObject
{
    public ForgeMod Mod { get; } = mod;
    public ForgeVersion? Version { get; } = version;
    public bool Archived => stored is not null;
    public bool Outdated => stored is not null && Version is not null && stored != Version.Version;
    public bool Current => Archived && !Outdated;
    public bool CanSave => !Current;
    /// <summary>Archivierte Mod, die zur installierten SPT-Version passt und dort noch fehlt.</summary>
    public bool CanInstall => canInstall && Archived && installed != stored;
    public string InstallText => installed is null ? "Installieren" : $"Auf {stored} bringen";
    public string State => installed is not null && installed == stored ? "Installiert" : "Im Archiv";
    public string SaveText => Outdated ? "Aktualisieren" : "Archivieren";
    public string Info => string.Join(" · ", new[] { Mod.Owner?.Name, Version is { Id: 0 } ? $"{Version.Version} (Vorabversion von GitHub)" : Version?.Version, Version?.Size is > 0 and { } size ? Text.Size(size) : null, $"{Mod.Downloads ?? 0:N0} Downloads", Outdated ? $"im Archiv: {stored}" : null }.OfType<string>());
    [ObservableProperty] public partial bool Selected { get; set; }
    partial void OnSelectedChanged(bool value) => changed();
}

public sealed partial class ArchiveViewModel(ShellViewModel shell) : PageViewModel(shell, "Mod-Archiv", Icons.Archive)
{
    private const int Step = 50;
    private List<ArchiveRow> _all = [];
    private List<ArchiveRow> _matches = [];
    private int _shown = Step;
    private bool _bulk;

    public ObservableCollection<ArchiveGroup> Groups { get; } = [];
    public ObservableCollection<ArchiveRow> Rows { get; } = [];
    public ObservableCollection<ArchiveFolder> Folders { get; } = [];
    public ObservableCollection<ArchiveUpdate> Updates { get; } = [];
    public ObservableCollection<string> Versions { get; } = [];
    public string[] Filters { get; } = ["Fehlt noch", "Veraltet", "Im Archiv", "Alle"];
    [ObservableProperty] public partial string? Version { get; set; }
    [ObservableProperty] public partial bool HasUpdates { get; set; }
    [ObservableProperty] public partial string? CheckText { get; set; }
    /// <summary>Überholte Dateien, null ohne welche.</summary>
    [ObservableProperty] public partial string? CleanText { get; set; }
    [ObservableProperty] public partial string? Notice { get; set; }
    [ObservableProperty] public partial string Filter { get; set; } = "Fehlt noch";
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string SelectionText { get; set; } = "";
    [ObservableProperty] public partial bool HasSelection { get; set; }
    [ObservableProperty] public partial string? MoreText { get; set; }

    private ModArchive Archive => ModArchive.Current ?? throw new HideoutException("Bitte zuerst einen Ordner für das Archiv wählen");

    public override Task Load() => Fill(false);

    private async Task Fill(bool reload)
    {
        var folders = Shell.Settings.ArchiveFolders();
        Folders.Clear();
        foreach (var folder in folders) Folders.Add(new ArchiveFolder(folder, folder == folders[0], !folder.Equals(Shell.Settings.FullBackupRoot, StringComparison.OrdinalIgnoreCase)));
        Available = folders.Count > 0;
        if (!Available) return;
        var archive = Archive;
        var sections = await Task.Run(archive.Sections);
        Groups.Clear();
        foreach (var section in sections) Groups.Add(new ArchiveGroup(section));

        if (Versions.Count == 0)
        {
            foreach (var version in await ModArchive.Versions()) Versions.Add(version);
            // Löst über OnVersionChanged das Laden der Liste aus
            Version = Versions[0];
            return;
        }
        if (Version is not { } spt) return;
        if (_all.Count == 0) Summary = "Mods werden geladen …";
        ArchiveCatalog catalog;
        try { catalog = await archive.Catalog(spt, reload); }
        catch { Summary = "Die Modliste ließ sich nicht laden"; throw; }
        if (spt != Version) return;
        // Was es schon für die neueste SPT-Version gibt, muss niemand mehr portieren
        var (mods, ported) = (catalog.Mods, 0);
        if (Versions[0] is var main && spt != main)
        {
            mods = ModArchive.OnlyUnported(catalog, await archive.Catalog(main));
            ported = catalog.Mods.Count - mods.Count;
            if (spt != Version) return;
        }
        var surplus = await Task.Run(() => archive.Superseded(main));
        CleanText = surplus.Count == 0 ? null : $"{surplus.Count} überholte {(surplus.Count == 1 ? "Datei" : "Dateien")} löschen ({Text.Size(surplus.Sum(file => file.Length))})";
        var index = archive.Index();
        var host = Shell.HostInstall is { HasServer: true } install && install.Version() is { } own && SptInstaller.SameLine(own.Spt, spt) ? install : null;
        var installed = host is null ? [] : new ModManager(host).List().Where(mod => mod.ForgeId is not null).ToDictionary(mod => mod.ForgeId!.Value, mod => mod.Version);
        // Nach einer Pause der Mod-Seite soll niemand die Auswahl neu zusammensuchen
        var chosen = Chosen.Select(row => row.Mod.Id).ToHashSet();
        _all = mods.Select(mod => { var fit = ModArchive.Fit(mod, spt); return new ArchiveRow(mod, fit, ModArchive.Stored(index, mod, spt)?.Version ?? (fit is null && index.Contains(mod.Id.ToString()) ? "" : null), host is not null, installed.GetValueOrDefault(mod.Id), Count); }).ToList();
        Mark(_all.Where(row => chosen.Contains(row.Mod.Id)), true);
        Notice = Forge.Notice;
        Summary = $"{_all.Count(row => row.Archived)} von {_all.Count} Mods für SPT {spt} im Archiv{(ported > 0 ? $" · {ported} weitere gibt es schon für SPT {main}" : "")} · Liste vom {catalog.Loaded.LocalDateTime:dd.MM.yyyy HH:mm}";
        Show();
    }

    partial void OnVersionChanged(string? value) { _all = []; Show(); _ = Shell.Guard(() => Fill(false)); }
    partial void OnFilterChanged(string value) => Show();
    partial void OnQueryChanged(string value) => Show();

    private void Show()
    {
        _shown = Step;
        _matches = _all.Where(row => Filter switch { "Fehlt noch" => !row.Archived, "Veraltet" => row.Outdated, "Im Archiv" => row.Archived, _ => true }
            && (string.IsNullOrWhiteSpace(Query) || $"{row.Mod.Name} {row.Mod.Owner?.Name} {row.Mod.Teaser}".Contains(Query.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
        Rows.Clear();
        foreach (var row in _matches.Take(_shown)) Rows.Add(row);
        Count();
    }

    [RelayCommand] private void More()
    {
        foreach (var row in _matches.Skip(_shown).Take(Step)) Rows.Add(row);
        _shown += Step;
        Count();
    }

    private List<ArchiveRow> Chosen => _all.Where(row => row is { Selected: true, CanSave: true }).ToList();
    private static string Amount(IReadOnlyCollection<ArchiveRow> rows) => $"{rows.Count} {(rows.Count == 1 ? "Mod" : "Mods")}, mindestens {Text.Size(rows.Sum(row => row.Version?.Size ?? 0))}";

    private void Count()
    {
        if (_bulk) return;
        var chosen = Chosen;
        HasSelection = chosen.Count > 0;
        SelectionText = chosen.Count == 0 ? "Nichts ausgewählt" : Amount(chosen);
        MoreText = _matches.Count > _shown ? $"Weitere anzeigen ({_matches.Count - _shown})" : null;
    }

    private void Mark(IEnumerable<ArchiveRow> rows, bool on)
    {
        _bulk = true;
        foreach (var row in rows) row.Selected = on && row.CanSave;
        _bulk = false;
        Count();
    }
    [RelayCommand] private void SelectShown() => Mark(Rows, true);
    [RelayCommand] private void SelectAll() => Mark(_matches, true);
    [RelayCommand] private void SelectNone() => Mark(_all, false);

    [RelayCommand] private Task Save(ArchiveRow row) => Store([row]);
    [RelayCommand] private async Task SaveSelected()
    {
        var chosen = Chosen;
        if (chosen.Count == 0) return;
        if (chosen.Count > 1 && !await Shell.Desktop.Confirm("Mods archivieren", $"{Amount(chosen)} samt Abhängigkeiten laden? Das läuft nacheinander mit Pausen und lässt sich jederzeit abbrechen, fertige Mods bleiben. Das SPT-Team bittet darum, die Mod-Seite nicht leerzuladen und Mods nicht ohne Erlaubnis weiterzugeben.", "Laden")) return;
        await Store(chosen);
    }

    private async Task Store(List<ArchiveRow> rows)
    {
        ArchiveResult? result = null;
        var (archive, spt) = (Archive, Version!);
        if (await Shell.Run("Mods archivieren", async (progress, token) => result = await archive.Add(rows.Select(row => row.Mod).ToList(), spt, progress, token)))
            Shell.Show($"{result!.Added} Dateien archiviert{(result.Failed.Count > 0 ? $", nicht geladen: {string.Join(", ", result.Failed)}" : "")}{(result.Paused is { } paused ? $". {paused}" : "")}", result.Failed.Count > 0);
        await Shell.Guard(() => Fill(false));
    }

    [RelayCommand] private async Task Install(ArchiveRow row)
    {
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden, laufende Mods sind gesperrt", true); return; }
        var install = Shell.HostInstall!;
        if (await Shell.Run($"{row.Mod.Name} installieren", async (progress, token) =>
        {
            var result = await new ModManager(install).InstallFromArchive(row.Mod.Id, install.Version()!.Value.Spt, progress, token);
            Shell.Show(string.Join(". ", [$"{result.Mod.Name} {result.Mod.Version} aus dem Archiv installiert", .. result.Notes, .. result.KeptConfigs.Count > 0 ? ["Deine Einstellungen gelten wieder"] : Array.Empty<string>()]));
        })) await Shell.Guard(() => Fill(false));
    }

    [RelayCommand] private async Task Clean()
    {
        var files = Archive.Superseded(Versions[0]);
        if (files.Count == 0) return;
        var names = string.Join("\n", files.Take(12).Select(file => $"{Path.GetFileNameWithoutExtension(file.Name)} ({Text.Size(file.Length)})")) + (files.Count > 12 ? $"\nund {files.Count - 12} weitere" : "");
        if (!await Shell.Desktop.Confirm("Überholte Dateien löschen", $"Von diesen Mods liegt eine neuere Fassung oder die für SPT {Versions[0]} im Archiv:\n\n{names}", "Löschen")) return;
        await Shell.Guard(() => { foreach (var file in files) file.Delete(); return Fill(false); });
    }

    [RelayCommand] private Task Reload() => Shell.Guard(() => Fill(true));

    [RelayCommand] private async Task AddFolder() { if (await Shell.Desktop.PickFolder("Ordner fürs Archiv hinzufügen") is { } folder) await SetFolders([.. Shell.Settings.ArchiveFolders(), folder]); }
    [RelayCommand] private Task UseFolder(ArchiveFolder folder) => SetFolders([folder.Path, .. Shell.Settings.ArchiveFolders()]);
    /// <summary>Nimmt nur den Ordner aus der Liste, die Dateien bleiben liegen.</summary>
    [RelayCommand] private Task RemoveFolder(ArchiveFolder folder) => SetFolders(Shell.Settings.ArchiveFolders().Where(path => path != folder.Path));
    private Task SetFolders(IEnumerable<string> folders)
    {
        Shell.Update(settings => settings with { ArchiveRoots = [.. folders.Distinct(StringComparer.OrdinalIgnoreCase)] });
        return Shell.Guard(() => Fill(false));
    }
    [RelayCommand] private void OpenFolder(ArchiveFolder folder) { if (Directory.Exists(folder.Path)) Shell.Desktop.Open(folder.Path); }

    [RelayCommand] private async Task Check()
    {
        ArchiveCheck? check = null;
        var archive = Archive;
        if (!await Shell.Run("Archiv prüfen", async (progress, token) => check = await ArchiveUpdates.Check(archive, progress, token))) return;
        Updates.Clear();
        foreach (var update in check!.Updates) Updates.Add(update);
        ShowCheck(check.Problems);
        await Shell.Guard(() => Fill(false));
    }

    private void ShowCheck(List<string> problems)
    {
        HasUpdates = Updates.Count > 0;
        CheckText = (HasUpdates ? $"{Updates.Count} {(Updates.Count == 1 ? "Eintrag ist" : "Einträge sind")} nicht mehr aktuell" : problems.Count > 0 ? "Sonst ist alles aktuell" : $"Alles aktuell, geprüft um {DateTime.Now:HH:mm} Uhr")
            + (problems.Count > 0 ? $". Nicht prüfbar: {string.Join("; ", problems)}" : "");
    }

    [RelayCommand] private Task LoadUpdate(ArchiveUpdate update) => LoadUpdates([update]);
    [RelayCommand] private Task LoadAllUpdates() => LoadUpdates([.. Updates]);
    private async Task LoadUpdates(List<ArchiveUpdate> updates)
    {
        var failed = new List<string>();
        await Shell.Run("Archiv aktualisieren", async (progress, token) =>
        {
            foreach (var update in updates)
            {
                // Pakete und Patches lädt ein Durchgang gemeinsam
                if (!Updates.Contains(update)) continue;
                try { await update.Load(progress, token); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or HideoutException and not RateLimitException) { failed.Add($"{update.Name} ({ex.Message})"); continue; }
                foreach (var done in Updates.Where(other => other == update || (other.Kind is "SPT-Paket" or "Patch" && update.Kind is "SPT-Paket" or "Patch")).ToList()) Updates.Remove(done);
            }
            Shell.Show(failed.Count == 0 ? "Archiv ist aktualisiert" : "Nicht geladen: " + string.Join(", ", failed), failed.Count > 0);
        });
        ShowCheck([]);
        await Shell.Guard(() => Fill(false));
    }
    [RelayCommand] private void Details(ArchiveRow row) { if (row.Mod.DetailUrl?.StartsWith("https://") == true) Shell.Desktop.Open(row.Mod.DetailUrl); }
}
