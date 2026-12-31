using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;

namespace Hideout.App.ViewModels;

/// <summary>Ein Wert mit passendem Bedienelement: Schalter, Auswahl, Regler oder Textfeld.</summary>
public sealed partial class SettingRow(ConfigEntry entry, double step = 0, Action? changed = null) : ObservableObject
{
    public ConfigEntry Entry { get; } = entry;
    public string Title => Entry.Title ?? Entry.Key;
    /// <summary>Schlüssel in der Datei, für Anleitungen und Foren.</summary>
    public string? Key => Entry.Title is null || Entry.Title == Entry.Key ? null : string.Join(" › ", Entry.Path.Append(Entry.Key));
    public string? Note => Entry.Description;
    public string? Header { get; init; }
    /// <summary>Warum dieser Wert gerade nichts bewirkt.</summary>
    public string? Overruled { get; init; }
    public bool IsFlag => Entry.Kind == ConfigKind.Flag;
    public bool IsChoice => Entry.Kind == ConfigKind.Choice;
    public bool IsText => !IsFlag && !IsChoice;
    public bool HasRange => Entry is { Kind: ConfigKind.Number, Min: not null, Max: not null } && Entry.Max > Entry.Min;
    public double Min => Entry.Min ?? 0;
    public double Max => Entry.Max ?? 1;
    public IReadOnlyList<string> Choices { get; } = entry.Choices.Select(choice => Name(entry, choice)).ToList();
    private static string Name(ConfigEntry entry, string value) => entry.Names?.GetValueOrDefault(value) ?? value;
    public bool IsMultiline => Entry.Multiline && (Entry.Value.Contains('\n') || Entry.Default?.Contains('\n') == true);
    public double EditorWidth => Entry.Kind == ConfigKind.Number ? 96 : Entry.Value.Length > 24 || IsMultiline ? 280 : 180;
    public double EditorHeight => IsMultiline ? 140 : double.NaN;
    /// <summary>Farbwert als Vorschau, sonst null.</summary>
    public string? Color => Entry.Kind == ConfigKind.Text && Value.Length is 7 or 9 && Value[0] == '#' && Value.Skip(1).All(char.IsAsciiHexDigit) ? Value : null;
    public bool CanReset => Entry.Default is { } standard && !Entry.IsDefault(Value) && Entry.Problem(standard) is null;
    public bool IsChanged => Value != Entry.Value;
    public string? Problem => Entry.Problem(Value);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Flag), nameof(Slide), nameof(Choice), nameof(Problem), nameof(IsChanged), nameof(CanReset), nameof(Color))]
    public partial string Value { get; set; } = entry.Value;
    partial void OnValueChanged(string value) => changed?.Invoke();

    public bool Flag { get => Value == "true"; set => Value = value ? "true" : "false"; }
    // Beim Neuaufbau der Liste meldet die Auswahl kurz null, das ist keine Eingabe
    public string? Choice { get => Name(Entry, Value); set { if (value is not null) Value = Entry.Choices.FirstOrDefault(choice => Name(Entry, choice) == value) ?? value; } }
    public double Slide
    {
        get => ConfigEntry.Number(Value, out var number) ? number : Min;
        set
        {
            // Auch ein unsichtbarer Regler meldet seinen begrenzten Wert zurück, das ist keine Eingabe
            if (!HasRange || !ConfigEntry.Number(Value, out var current) || current < Min || current > Max || Math.Abs(current - value) < 1e-9) return;
            var unit = step > 0 ? step : Entry.Whole is { } whole ? whole ? 1 : 0.01 : Entry.Value.Contains('.') || Max - Min <= 5 ? 0.01 : 1;
            Value = Math.Clamp(Math.Round(value / unit) * unit, Min, Max).ToString("0.####", CultureInfo.InvariantCulture);
        }
    }

    [RelayCommand] private void Reset() { if (Entry.Default is { } standard) Value = standard; }
}

/// <summary>Karte mit zusammengehörigen Werten.</summary>
public sealed record SettingGroup(string? Title, List<SettingRow> Rows)
{
    public bool HasTitle => Title is not null;
    /// <summary>Kurze Karten stehen nebeneinander.</summary>
    public bool Compact => HasTitle && Rows.Count <= 4 && Rows.All(row => row is { Note: null, Overruled: null, IsChoice: false } && row.Entry.Kind != ConfigKind.Text && row.Title.Length <= 22);
}

public sealed record ConfigHeader(string Text);

/// <summary>Bereich einer Mod in der Navigation.</summary>
public sealed partial class ConfigArea(string title) : ObservableObject
{
    public string Title { get; } = title;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsChanged { get; set; }
}

/// <summary>Mod in der Navigation, samt ihren Dateien und ihrer eigenen Oberfläche.</summary>
public sealed partial class ConfigMod(string title, string category) : ObservableObject
{
    public string Title { get; } = title;
    public string Category { get; } = category;
    public string? Folder { get; init; }
    public string? Page { get; init; }
    public string? Program { get; init; }
    public List<ConfigFile> Files { get; } = [];
    public ObservableCollection<ConfigArea> Areas { get; } = [];
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsChanged { get; set; }
}

/// <summary>Einstellungen aller Mods, ohne Dateien von Hand zu bearbeiten.</summary>
public sealed partial class ConfigViewModel(ShellViewModel shell) : PageViewModel(shell, "Mod-Einstellungen", Icons.Sliders)
{
    private const int MaxRows = 250;
    private const string Own = "Client (nur bei dir)", Shared = "Vorgabe für alle", Game = "Spiel (alle Werte)", Servers = "Server-Mods";
    private readonly Dictionary<string, Dictionary<string, string>> _open = [];
    private ConfigDocument? _document;
    private GameNames? _names;
    private Svm? _svm;
    private IReadOnlyDictionary<string, string> _overruled = new Dictionary<string, string>();
    private string? _area;
    private bool _loading;

    /// <summary>Überschriften und Mods in einer Liste.</summary>
    public ObservableCollection<object> Navigation { get; } = [];
    public ObservableCollection<ConfigFile> Files { get; } = [];
    public ObservableCollection<ConfigFile> ModFiles { get; } = [];
    public ObservableCollection<SettingRow> Rows { get; } = [];
    [ObservableProperty] public partial IReadOnlyList<SettingGroup> Groups { get; set; } = [];
    [ObservableProperty] public partial ConfigFile? Selected { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPage), nameof(HasProgram), nameof(ProgramText), nameof(IsSvm), nameof(CanOpenFolder))] public partial ConfigMod? Mod { get; set; }
    [ObservableProperty] public partial string Heading { get; set; } = "";
    [ObservableProperty] public partial string Filter { get; set; } = "";
    [ObservableProperty] public partial bool ShowAll { get; set; }
    [ObservableProperty] public partial bool OnlyCustom { get; set; }
    [ObservableProperty] public partial bool HasDefaults { get; set; }
    [ObservableProperty] public partial bool ShowInternal { get; set; }
    [ObservableProperty] public partial bool HasInternal { get; set; }
    [ObservableProperty] public partial string? Hint { get; set; }
    [ObservableProperty] public partial string? Warning { get; set; }
    [ObservableProperty] public partial string ChangeText { get; set; } = "";
    [ObservableProperty] public partial bool HasChanges { get; set; }
    [ObservableProperty] public partial bool CanShare { get; set; }
    [ObservableProperty] public partial bool HasFile { get; set; }
    [ObservableProperty] public partial bool HasManyFiles { get; set; }
    [ObservableProperty] public partial bool CanCreate { get; set; }
    [ObservableProperty] public partial bool CanActivate { get; set; }

    public bool HasPage => Mod?.Page is not null;
    public bool HasProgram => Mod?.Program is not null;
    public string ProgramText => $"{Path.GetFileNameWithoutExtension(Mod?.Program)} öffnen";
    public bool IsSvm => Svm.IsSvm(Mod?.Folder);
    public bool CanOpenFolder => Mod is not null;
    private IEnumerable<ConfigMod> Mods => Navigation.OfType<ConfigMod>();

    public override async Task Load()
    {
        var (keep, keepMod) = (Selected?.Path, Mod);
        var mods = await Task.Run(Find);
        if (Shell.IsHost && Shell.HostInstall is { HasServer: true }) _overruled = (await EffectsViewModel.Read(Shell)).SvmRows;
        _names = null;
        _loading = true;
        Files.Clear();
        Navigation.Clear();
        foreach (var category in mods.GroupBy(mod => mod.Category))
        {
            Navigation.Add(new ConfigHeader(category.Key));
            foreach (var mod in category) { Navigation.Add(mod); foreach (var file in mod.Files) Files.Add(file); mod.IsChanged = mod.Files.Exists(IsOpen); }
        }
        _loading = false;
        var target = Mods.FirstOrDefault(mod => mod.Files.Exists(file => file.Path == keep)) ?? Mods.FirstOrDefault(mod => mod.Title == keepMod?.Title && mod.Category == keepMod.Category) ?? Mods.FirstOrDefault(mod => mod.Files.Count > 0) ?? Mods.FirstOrDefault();
        Enter(target, target?.Files.Find(file => file.Path == keep), _area);
    }

    private List<ConfigMod> Find()
    {
        var mods = new List<ConfigMod>();
        if (Shell.IsHost && Shell.HostInstall is { HasServer: true } host)
        {
            var files = ConfigFiles.Server(host, ShowAll).ToLookup(file => file.Folder);
            var manager = new ModManager(host);
            foreach (var folder in Directory.Exists(host.ServerMods) ? Directory.GetDirectories(host.ServerMods).Where(folder => Path.GetFileName(folder) != "HideoutControl").Order(StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>())
            {
                string? program = null;
                try { program = manager.Program(folder); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
                var mod = new ConfigMod(manager.Owner(folder)?.Name ?? Path.GetFileName(folder), Servers) { Folder = folder, Page = ModPages.Find(folder), Program = program };
                mod.Files.AddRange(files[folder]);
                if (mod.Files.Count > 0 || mod.Page is not null || mod.Program is not null || Svm.IsSvm(folder)) mods.Add(mod);
            }
            Add(ConfigFiles.Client(host.SyncRoot, Shared));
        }
        if (Shell.PlayerInstall is { HasGame: true } player)
        {
            Add(ConfigFiles.Client(player.Root, Own));
            var folder = new GameSettings(player).Folder;
            if (Directory.Exists(folder)) Add(Directory.GetFiles(folder, "*.ini").Select(file => new ConfigFile(Game, Path.GetFileName(file), file)));
        }
        return mods;

        void Add(IEnumerable<ConfigFile> files) { foreach (var file in files) { var mod = new ConfigMod(file.Group == Game ? file.ShortName : file.Name, file.Group); mod.Files.Add(file); mods.Add(mod); } }
    }

    private bool IsOpen(ConfigFile file) => _open.TryGetValue(file.Path, out var changes) && changes.Count > 0;

    private void Enter(ConfigMod? mod, ConfigFile? file = null, string? area = null)
    {
        _loading = true;
        foreach (var other in Mods) other.IsSelected = other == mod;
        if (Mod != mod) Mod?.Areas.Clear();
        Mod = mod;
        _svm = IsSvm ? new Svm(mod!.Folder!) : null;
        ModFiles.Clear();
        foreach (var own in mod?.Files ?? []) ModFiles.Add(own);
        HasManyFiles = ModFiles.Count > 1;
        // Bei SVM zählt das Preset, das der Server lädt
        Selected = file ?? mod?.Files.Find(own => _svm?.Active is { } active && IsPreset(own) && own.ShortName == active) ?? mod?.Files.FirstOrDefault();
        _area = area;
        _loading = false;
        Read();
    }

    private static bool IsPreset(ConfigFile file) => file.Name.StartsWith("Presets/", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedChanged(ConfigFile? value)
    {
        if (_loading || value is null) return;
        _ = Shell.Guard(() => { if (Mod?.Files.Contains(value) == true) Read(); else Enter(Mods.FirstOrDefault(mod => mod.Files.Contains(value)), value); return Task.CompletedTask; });
    }
    partial void OnFilterChanged(string value) => Show();
    partial void OnOnlyCustomChanged(bool value) => Show();
    partial void OnShowInternalChanged(bool value) => Show();
    partial void OnShowAllChanged(bool value) => _ = Shell.Guard(Load);

    [RelayCommand] private Task OpenMod(ConfigMod mod) => Shell.Guard(() => { Clear(); Enter(mod); return Task.CompletedTask; });
    [RelayCommand] private void OpenArea(ConfigArea area) { Clear(); _area = area.Title; Show(); }
    private void Clear() { _loading = true; Filter = ""; _loading = false; }

    private void Read()
    {
        _document = null;
        HasFile = Selected is not null;
        CanShare = Shell.IsHost && Selected?.Group == Own && Shell.HostInstall is { HasServer: true };
        CanCreate = _svm is { CanCreate: true } && Mod?.Files.Exists(IsPreset) != true;
        CanActivate = _svm is not null && Selected is { } preset && IsPreset(preset) && _svm.Active != preset.ShortName;
        Mod?.Areas.Clear();
        if (Selected is { } file)
            try
            {
                var document = ConfigDocument.Load(file.Path);
                if (IsPreset(file)) _svm?.Apply(document);
                _names ??= new GameNames(Shell.HostInstall ?? Shell.PlayerInstall);
                ModLabels.Apply(document, file.Folder is { } folder ? Path.GetFileName(folder) : file.Name, id => _names[id]);
                _document = document;
                var areas = document.Entries.GroupBy(entry => entry.Area).OrderBy(area => area.Key == ModLabels.General && area.Count() == 1).Select(area => area.Key).ToList();
                if (areas.Count > 1) foreach (var area in areas) Mod?.Areas.Add(new ConfigArea(area));
                if (_area is null || !areas.Contains(_area)) _area = areas.FirstOrDefault();
            }
            catch (Exception ex) when (ex is IOException or HideoutException) { (Groups, Warning, HasDefaults, HasInternal) = ([], null, false, false); Rows.Clear(); Hint = ex.Message; Count(); return; }
        (HasDefaults, HasInternal) = (_document?.Entries.Exists(entry => entry.Default is not null) == true, _document?.Entries.Exists(entry => entry.IsInternal) == true);
        Show();
    }

    private Dictionary<string, string> Changes => Selected is { } file ? _open.TryGetValue(file.Path, out var known) ? known : _open[file.Path] = [] : [];

    private void Show()
    {
        if (_loading) return;
        Rows.Clear();
        foreach (var area in Mod?.Areas ?? []) area.IsSelected = Filter.Length == 0 && area.Title == _area;
        Heading = Filter.Length > 0 ? "Suche" : Mod?.Areas.Count > 0 ? _area ?? "" : "";
        if (_document is null)
        {
            Groups = [];
            Hint = Mod is null ? "Noch keine Einstellungen. Server-Mods bringen sie mit, Client-Mods legen sie beim ersten Spielstart an."
                : CanCreate ? "SVM hat noch kein Preset und ändert deshalb nichts am Spiel. Lege eins mit den Standardwerten an, danach stellst du hier alles ein."
                : HasPage ? "Hier gibt es keine Einstellungsdatei. Manche Mods legen sie beim ersten Serverstart an, sonst hilft die eigene Oberfläche der Mod." : "Diese Mod hat noch keine Einstellungsdatei.";
            Count();
            return;
        }
        var changes = Changes;
        var found = _document.Entries.DistinctBy(entry => entry.Id)
            .Where(entry => Filter.Length > 0 ? $"{entry.Area} {entry.Group} {entry.Title} {entry.Key} {entry.Description}".Contains(Filter, StringComparison.OrdinalIgnoreCase) : entry.Area == _area)
            .Where(entry => (ShowInternal || !entry.IsInternal) && (!OnlyCustom || !HasDefaults || !entry.IsDefault(changes.GetValueOrDefault(entry.Id) ?? entry.Value))).ToList();
        foreach (var entry in found.OrderByDescending(entry => entry.IsMaster).Take(MaxRows))
        {
            SettingRow? row = null;
            row = new SettingRow(entry, 0, () => Track(row!)) { Overruled = _svm is not null && Selected is { } shown && IsPreset(shown) ? _overruled.GetValueOrDefault(entry.Id) : null };
            if (changes.TryGetValue(entry.Id, out var value)) row.Value = value;
            Rows.Add(row);
        }
        // Werte ohne Gruppe zuerst, danach die Gruppen wie in der Datei
        Groups = Rows.GroupBy(row => Filter.Length == 0 ? row.Entry.Group : row.Entry.Group is { } group && group != row.Entry.Area ? $"{row.Entry.Area} › {group}" : row.Entry.Area)
            .OrderBy(group => group.Key is not null).Select(group => new SettingGroup(group.Key, group.ToList())).ToList();
        Hint = found.Count == 0 ? Filter.Length > 0 ? "Nichts gefunden" : OnlyCustom ? "Hier steht alles auf Standard" : "Dieser Bereich enthält keine einzelnen Werte" : found.Count > MaxRows ? $"{MaxRows} von {found.Count} Werten, bitte die Suche nutzen" : null;
        Count();
    }

    private void Track(SettingRow row)
    {
        if (row.IsChanged) Changes[row.Entry.Id] = row.Value; else Changes.Remove(row.Entry.Id);
        Count();
    }

    private void Count()
    {
        var changes = Changes;
        var count = changes.Count;
        (HasChanges, ChangeText) = (count > 0, count switch { 0 => "", 1 => "1 Änderung nicht gespeichert", _ => $"{count} Änderungen nicht gespeichert" });
        if (Mod is not null) Mod.IsChanged = Mod.Files.Exists(IsOpen);
        foreach (var area in Mod?.Areas ?? []) area.IsChanged = count > 0 && _document?.Entries.Exists(entry => entry.Area == area.Title && changes.ContainsKey(entry.Id)) == true;
        var master = Filter.Length > 0 ? null : _document?.Entries.Find(entry => entry.IsMaster && entry.Area == _area);
        Warning = CanActivate ? "Der Server lädt gerade ein anderes Preset." : master is not null && (changes.GetValueOrDefault(master.Id) ?? master.Value) == "false" ? $"„{master.Title}“ ist aus, die Werte in diesem Bereich wirken deshalb nicht." : null;
    }

    [RelayCommand] private Task Save() => Shell.Guard(() =>
    {
        if (Selected is not { } file || _document is null || Changes.Count == 0) return Task.CompletedTask;
        if (file.Group is Own or Game) GameSettings.CheckGameClosed();
        _document.Save(file.Path, Changes);
        _open.Remove(file.Path);
        Read();
        Shell.Show(file.Group is Own or Game ? "Gespeichert, gilt ab dem nächsten Spielstart" : file.Group == Shared ? "Gespeichert. Mitspieler bekommen die Vorgabe beim nächsten Abgleich, eigene Änderungen behalten sie." 
            : Shell.Server is { IsRunning: true } ? "Gespeichert, gilt nach einem Neustart des Servers" : "Gespeichert");
        return Task.CompletedTask;
    });

    [RelayCommand] private void Discard() { if (Selected is { } file) _open.Remove(file.Path); Show(); }

    [RelayCommand] private Task CreatePreset() => Shell.Guard(async () =>
    {
        if (_svm is null || Shell.HostInstall is not { } host) return;
        _svm.Create("Hideout", host.Version()?.Spt ?? Shell.Settings.TargetSpt);
        await Load();
        Shell.Show("Preset „Hideout“ angelegt und aktiv. Schalte die Bereiche ein, die du ändern willst.");
    });

    [RelayCommand] private Task Activate() => Shell.Guard(() =>
    {
        if (_svm is null || Selected is not { } file) return Task.CompletedTask;
        _svm.Activate(file.ShortName);
        Read();
        Shell.Show($"Preset „{file.ShortName}“ ist aktiv{(Shell.Server is { IsRunning: true } ? ", gilt nach einem Neustart des Servers" : "")}");
        return Task.CompletedTask;
    });

    [RelayCommand] private Task OpenPage() => Shell.Guard(() =>
    {
        if (Mod?.Page is not { } page) return Task.CompletedTask;
        if (Shell.Server is not { IsRunning: true }) throw new HideoutException("Die Weboberfläche läuft im Server. Bitte starte ihn zuerst.");
        Shell.Desktop.Open($"https://127.0.0.1:{Shell.Settings.Port}{page}");
        return Task.CompletedTask;
    });

    [RelayCommand] private Task OpenProgram() => Shell.Guard(async () =>
    {
        if (Mod?.Folder is not { } folder || Shell.HostInstall is not { } host) return;
        if (Changes.Count > 0) throw new HideoutException("Bitte zuerst speichern");
        Shell.Desktop.Open(await new ModManager(host).PlaceProgram(folder));
        Shell.Show("Lade diese Seite neu, wenn du dort etwas gespeichert hast");
    });

    [RelayCommand] private Task Refresh() => Shell.Guard(Load);

    [RelayCommand] private Task Import() => Shell.Guard(async () =>
    {
        if (_document is null || await Shell.Desktop.PickConfig("Alte Datei derselben Mod wählen") is not { } path) return;
        var adopted = _document.Adopt(ConfigDocument.Load(path));
        foreach (var (id, value) in adopted) Changes[id] = value;
        Show();
        Shell.Show(adopted.Count == 0 ? "Keine abweichenden Werte gefunden, die es hier noch gibt" : $"{adopted.Count} Werte übernommen. Bitte prüfen und speichern.");
    });

    [RelayCommand] private Task Share() => Shell.Guard(() =>
    {
        if (Selected is not { } file || Shell.HostInstall is not { } host) return Task.CompletedTask;
        if (Changes.Count > 0) throw new HideoutException("Bitte zuerst speichern");
        var target = Path.Combine(host.SyncRoot, "BepInEx", "config", Path.GetFileName(file.Path));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file.Path, target, true);
        Shell.Show("Als Vorgabe hinterlegt. Mitspieler ohne eigene Einstellungen dieser Mod bekommen sie beim nächsten Abgleich.");
        return Load();
    });

    [RelayCommand] private void OpenFile() { if ((Selected is { } file ? Path.GetDirectoryName(file.Path) : Mod?.Folder) is { } folder) Shell.Desktop.Open(folder); }
}

public sealed record OldSettings(string Name, string Folder);

/// <summary>Maus, FOV, Grafik und Ton von Tarkov selbst.</summary>
public sealed partial class GameSettingsViewModel(ShellViewModel shell) : PageViewModel(shell, "Spieleinstellungen", Icons.Game)
{
    private string? _bindings;
    private List<OldValue> _extras = [];
    /// <summary>Alte Werte ohne eigenen Regler, einzeln abwählbar.</summary>
    public ObservableCollection<Choice> Extras { get; } = [];
    [ObservableProperty] public partial bool HasExtras { get; set; }
    public ObservableCollection<SettingRow> Rows { get; } = [];
    public ObservableCollection<OldSettings> Old { get; } = [];
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool HasOld { get; set; }

    private GameSettings? Settings => Shell.PlayerInstall is { HasGame: true } install ? new GameSettings(install) : null;

    public override async Task Load()
    {
        Available = Settings is not null;
        var except = Shell.PlayerInstall?.Root;
        var found = await Task.Run(() => GameSettings.FindOld(except));
        Old.Clear();
        foreach (var old in found) Old.Add(new OldSettings($"{old.Name} · {old.Changed:MM/yyyy}", old.Folder));
        HasOld = Old.Count > 0;
        if (Settings is not { } settings) return;
        _bindings = null;
        ShowExtras([]);
        Show(settings.Load());
        Status = settings.HasWaiting ? "Gespeicherte Werte warten auf den ersten Spielstart. Danach trägt Hideout Control sie beim nächsten „Spielen“ ein."
            : !Directory.Exists(settings.Folder) ? "Das Spiel hat seine Einstellungen noch nicht angelegt. Du kannst sie hier schon festlegen, eingetragen werden sie nach dem ersten Start." : null;
    }

    private void ShowExtras(List<OldValue> extras)
    {
        _extras = extras;
        Extras.Clear();
        static string Text(System.Text.Json.Nodes.JsonNode? value) => value?.ToString() switch { null => "eigene", "true" => "an", "false" => "aus", var other => other };
        foreach (var extra in extras) Extras.Add(new Choice(extra.Id, $"{extra.Id.Replace(".ini/", ": ")} {(extra.Current is null ? "" : Text(extra.Current) + " → ")}{Text(extra.Value)}", true));
        HasExtras = extras.Count > 0;
    }

    private void Show(List<ConfigEntry> entries, Dictionary<string, string>? values = null)
    {
        Rows.Clear();
        string? group = null;
        foreach (var entry in entries)
        {
            var row = new SettingRow(entry, GameSettings.Fields.First(field => field.Id == entry.Id).Step) { Header = entry.Section != group ? entry.Section : null };
            if (values?.GetValueOrDefault(entry.Id) is { } value) row.Value = value;
            group = entry.Section;
            Rows.Add(row);
        }
    }

    [RelayCommand] private Task Save() => Shell.Guard(async () =>
    {
        if (Settings is not { } settings) return;
        if (Rows.FirstOrDefault(row => row.Problem is not null) is { } wrong) throw new HideoutException($"{wrong.Title}: {wrong.Problem}");
        // Vor dem ersten Start zählt jeder sichtbare Wert nur, wenn er bewusst geändert wurde
        var changes = Rows.Where(row => row.IsChanged).ToDictionary(row => row.Entry.Id, row => row.Value);
        if (changes.Count == 0 && _bindings is null) { Shell.Show("Es gibt keine Änderungen"); return; }
        var done = settings.Save(changes, _bindings, _extras.Where(extra => Extras.Any(choice => choice.Id == extra.Id && choice.Selected)));
        await Load();
        Shell.Show(done ? "Gespeichert, gilt ab dem nächsten Spielstart" : "Gemerkt. Starte das Spiel einmal und beende es wieder, beim nächsten „Spielen“ sind die Werte eingetragen.");
    });

    [RelayCommand] private Task UseOld(OldSettings old) => Shell.Guard(() => Adopt(old.Folder));
    [RelayCommand] private Task PickOld() => Shell.Guard(async () => { if (await Shell.Desktop.PickFolder("Ordner mit alten Tarkov-Einstellungen") is { } folder) await Adopt(folder); });

    private Task Adopt(string folder)
    {
        if (Settings is not { } settings) return Task.CompletedTask;
        var values = GameSettings.ReadOld(folder);
        Show(settings.Load(), values);
        _bindings = folder;
        ShowExtras(settings.Extras(folder));
        var keys = settings.ChangedBindings(folder) switch { null => "deine Tastenbelegung", 0 => "keine abweichenden Tasten", 1 => "1 geänderte Tastenbelegung", var count => $"{count} geänderte Tastenbelegungen" };
        Shell.Show($"{Rows.Count(row => row.IsChanged) + Extras.Count} Werte und {keys} vorgemerkt. Bitte prüfen und speichern.");
        return Task.CompletedTask;
    }
}

public sealed record ProfileRow(ProfileInfo Profile, bool Locked = false)
{
    public string Name => Profile.Name ?? (Profile.Broken ? "Beschädigtes Profil" : Profile.Login);
    public string Info => Profile.Broken ? $"{Profile.Id} · nicht lesbar" : string.Join(" · ", new[]
    {
        Profile.Name is null ? "noch kein Charakter" : $"Level {Profile.Level} {Profile.Side?.ToUpperInvariant()}", Profile.Edition,
        Profile.Played > TimeSpan.Zero ? $"{Profile.Played.TotalHours:0.#} h gespielt" : null, $"zuletzt {Profile.Changed:dd.MM.yyyy HH:mm}", Profile.Name is not null && Profile.Name != Profile.Login ? $"Login {Profile.Login}" : null, Locked ? "mit Kennwort geschützt" : null,
    }.Where(part => !string.IsNullOrEmpty(part)));
    public string? Pending => Profile.WipePending && Profile.Name is not null ? "Wird beim nächsten Spielstart zurückgesetzt" : null;
    public bool CanWipe => Profile is { Broken: false, WipePending: false };
}

/// <summary>Alle Spielerprofile des Servers an einer Stelle.</summary>
public sealed partial class ProfilesViewModel(ShellViewModel shell) : PageViewModel(shell, "Profile", Icons.People)
{
    public ObservableCollection<ProfileRow> Rows { get; } = [];
    [ObservableProperty] public partial string Hint { get; set; } = "";
    [ObservableProperty] public partial bool CanWipeAll { get; set; }

    private ProfileService Service => new(Shell.HostInstall ?? throw new HideoutException("Bitte zuerst den Server installieren"), Shell.Settings.Port, HostViewModel.Backups(Shell));

    public override Task Load()
    {
        Rows.Clear();
        CanWipeAll = false;
        if (Shell.HostInstall is not { HasServer: true }) { Hint = "Installiere zuerst den Server."; return Task.CompletedTask; }
        var locked = Locks.Locked();
        foreach (var profile in Service.List()) Rows.Add(new ProfileRow(profile, locked.Contains(profile.Id)));
        CanWipeAll = Rows.Count(row => row.CanWipe) > 1;
        Hint = Rows.Count == 0 ? "Noch keine Profile. Jeder legt seins beim ersten Start im SPT-Launcher an."
            : Shell.Server is { IsRunning: true } ? "Zum Zurücksetzen oder Löschen bitte erst den Server beenden." : "Vor jeder Änderung entsteht automatisch ein Backup.";
        return Task.CompletedTask;
    }

    [RelayCommand] private Task Wipe(ProfileRow row) => Change($"{row.Name} zurücksetzen", $"Level, Items, Quests und Hideout von {row.Name} gehen verloren. Login und Edition bleiben, der neue Charakter entsteht beim nächsten Spielstart. Die Rangliste bleibt.", "Zurücksetzen", (service, token) => service.Wipe([row.Profile.Id], token));
    [RelayCommand] private Task WipeAll()
    {
        var all = Rows.Where(row => row.CanWipe).ToList();
        return Change("Alle Profile zurücksetzen", $"{all.Count} Profile fangen von vorn an: {string.Join(", ", all.Select(row => row.Name))}. Die Rangliste bleibt.", "Alle zurücksetzen", (service, token) => service.Wipe(all.Select(row => row.Profile.Id).ToList(), token));
    }
    [RelayCommand] private Task Delete(ProfileRow row) => Change($"{row.Name} löschen", $"Das Profil von {row.Name} wird samt Login entfernt. Zurück geht es nur über ein Backup.", "Löschen", (service, token) => service.Delete(row.Profile.Id, token));
    [RelayCommand] private void OpenFolder() { if (Shell.HostInstall is { } install && Directory.Exists(install.Profiles)) Shell.Desktop.Open(install.Profiles); }
    private ProfileLocks Locks => new(Shell.HostInstall!, Shell.Settings.Port);
    [RelayCommand] private async Task Unlock(ProfileRow row)
    {
        if (!await Shell.Desktop.Confirm("Schutz aufheben", $"Das Kennwort von {row.Name} entfernen? Danach kann jeder in der Runde das Profil starten, bis ein neues Kennwort festgelegt ist.", "Aufheben")) return;
        await Shell.Guard(async () => { await Locks.Reset(row.Profile.Id); Shell.Show($"{row.Name} ist nicht mehr geschützt."); await Load(); });
    }
    [RelayCommand] private void OpenBackups() => Shell.Open<BackupViewModel>();
    [RelayCommand] private Task Refresh() => Shell.Guard(Load);

    private async Task Change(string title, string text, string action, Func<ProfileService, CancellationToken, Task> run)
    {
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden, er würde die Änderung überschreiben", true); return; }
        if (!await Shell.Desktop.Confirm(title, text, action)) return;
        if (await Shell.Run(title, (_, token) => run(Service, token))) Shell.Show("Erledigt. Der vorige Stand liegt unter „Backups“.");
        await Shell.Guard(Load);
    }
}

public sealed record NetworkRow(ZeroTierNetwork Network)
{
    public string Title => Network.Id ?? "ZeroTier-Netzwerk";
    public string Info => Network.Address is { } address ? $"Deine Adresse: {address}" : "Beigetreten, aber noch nicht freigegeben";
    public string Color => Network.Address is null ? "#D0A24C" : "#8FAE5A";
    public bool CanManage => Network.Id is not null;
}

/// <summary>ZeroTier: installieren, beitreten, prüfen. Mitspieler brauchen die Seite nicht, bei ihnen steckt alles im Einladungscode.</summary>
public sealed partial class NetworkViewModel(ShellViewModel shell) : PageViewModel(shell, "Netzwerk", Icons.Network)
{
    public ObservableCollection<NetworkRow> Networks { get; } = [];
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string NetworkId { get; set; } = "";
    [ObservableProperty] public partial string? DeviceId { get; set; }
    [ObservableProperty] public partial string? Test { get; set; }
    [ObservableProperty] public partial bool ServerOff { get; set; }
    [ObservableProperty] public partial bool CanInstall { get; set; }
    [ObservableProperty] public partial bool CanStart { get; set; }
    [ObservableProperty] public partial bool CanStop { get; set; }

    public string Intro => Shell.IsHost ? "Alle spielen über ein gemeinsames ZeroTier-Netzwerk. Deine Netzwerk-ID steckt im Einladungscode, Mitspieler treten damit automatisch bei."
        : "Dein Einladungscode enthält das Netzwerk, der Beitritt passiert unter „Spielen“ von selbst.";

    public override Task Load()
    {
        Networks.Clear();
        foreach (var network in ZeroTier.Networks()) Networks.Add(new NetworkRow(network));
        DeviceId = ZeroTier.DeviceId();
        var (installed, running) = (ZeroTier.Installed, ZeroTier.Running);
        (CanInstall, CanStart, CanStop, Test) = (!installed, installed && !running, installed && running, null);
        ServerOff = false;
        Status = !installed ? "ZeroTier ist nicht installiert" : !running ? "ZeroTier ist beendet" : Networks.Count == 0 ? "ZeroTier ist installiert, aber in keinem Netzwerk." : Networks.Any(row => row.Network.Address is not null) ? "Verbunden" : "Wartet auf Freigabe";
        if (NetworkId.Length == 0 && !Shell.IsHost && Shell.Settings.Invite is { } code) NetworkId = Invite.Decode(code).Network ?? "";
        return Task.CompletedTask;
    }

    [RelayCommand] private async Task Join()
    {
        var id = NetworkId.Trim().ToLowerInvariant();
        if (await Shell.Run("ZeroTier verbinden", (progress, token) => ZeroTier.Ensure(id, null, progress, token))) Shell.Show("Mit dem ZeroTier-Netzwerk verbunden");
        await Shell.Guard(Load);
    }
    [RelayCommand] private async Task Install()
    {
        if (await Shell.Run("ZeroTier installieren", (progress, token) => ZeroTier.Install(progress, token)))
            Shell.Show(Shell.IsHost ? "ZeroTier ist installiert. Jetzt unten deinem Netzwerk beitreten." : "ZeroTier ist installiert. Den Beitritt erledigt „Spielen“ mit deinem Einladungscode.");
        await Shell.Guard(Load);
    }
    [RelayCommand] private Task Start() => Switch(true);
    [RelayCommand] private async Task Stop()
    {
        if (Shell.Server is { IsRunning: true } && !await Shell.Desktop.Confirm("Server läuft noch", "Ohne ZeroTier verlieren deine Mitspieler sofort die Verbindung, laufende Raids gehen für sie verloren.", "Trotzdem beenden")) return;
        await Switch(false);
    }
    private async Task Switch(bool on)
    {
        if (await Shell.Run(on ? "ZeroTier starten" : "ZeroTier beenden", (progress, token) => ZeroTier.Switch(on, progress, token)))
            Shell.Show(on ? "ZeroTier läuft" : "ZeroTier ist beendet. Beim nächsten Start des PCs läuft es wieder.");
        await Shell.Guard(Load);
    }
    [RelayCommand] private void OpenServer() => Shell.Open<HostViewModel>();
    [RelayCommand] private void Manage(NetworkRow row) { if (row.Network.Id is { } id) Shell.Desktop.Open(ZeroTier.ManageUrl(id)); }
    [RelayCommand] private async Task CopyDevice() { if (DeviceId is { } id) { await Shell.Desktop.Copy(id); Shell.Show("Geräte-ID kopiert"); } }
    [RelayCommand] private Task Refresh() => Shell.Guard(Load);

    [RelayCommand] private Task TestServer() => Shell.Guard(async () =>
    {
        (Test, ServerOff) = ("Wird geprüft …", false);
        try
        {
            var address = ZeroTier.Networks().Select(network => network.Address).FirstOrDefault(found => found is not null);
            var result = !Shell.IsHost ? await ConnectionTest.Player(Invite.Decode(Shell.Settings.Invite))
                : await ConnectionTest.Host(Shell.HostInstall ?? throw new HideoutException("Bitte zuerst den Server installieren"), Shell.Settings.Port, address);
            (Test, ServerOff) = (result.Text, result.ServerOff);
        }
        catch (HideoutException ex) { Test = ex.Message; }
    });
}
