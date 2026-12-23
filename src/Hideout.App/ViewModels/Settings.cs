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
    public string Title => Entry.Key;
    public string? Note => Entry.Description;
    public string? Header { get; init; }
    public bool IsFlag => Entry.Kind == ConfigKind.Flag;
    public bool IsChoice => Entry.Kind == ConfigKind.Choice;
    public bool IsText => !IsFlag && !IsChoice;
    public bool HasRange => Entry is { Kind: ConfigKind.Number, Min: not null, Max: not null } && Entry.Max > Entry.Min;
    public double Min => Entry.Min ?? 0;
    public double Max => Entry.Max ?? 1;
    public IReadOnlyList<string> Choices => Entry.Choices;
    public bool CanReset => Entry.Default is { } standard && standard != Value && Entry.Problem(standard) is null;
    public bool IsChanged => Value != Entry.Value;
    public string? Problem => Entry.Problem(Value);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Flag), nameof(Slide), nameof(Choice), nameof(Problem), nameof(IsChanged), nameof(CanReset))]
    public partial string Value { get; set; } = entry.Value;
    partial void OnValueChanged(string value) => changed?.Invoke();

    public bool Flag { get => Value == "true"; set => Value = value ? "true" : "false"; }
    // Beim Neuaufbau der Liste meldet die Auswahl kurz null, das ist keine Eingabe
    public string? Choice { get => Value; set { if (value is not null) Value = value; } }
    public double Slide
    {
        get => ConfigEntry.Number(Value, out var number) ? number : Min;
        set
        {
            // Auch ein unsichtbarer Regler meldet seinen begrenzten Wert zurück, das ist keine Eingabe
            if (!HasRange || !ConfigEntry.Number(Value, out var current) || current < Min || current > Max || Math.Abs(current - value) < 1e-9) return;
            var unit = step > 0 ? step : Entry.Value.Contains('.') || Max - Min <= 5 ? 0.01 : 1;
            Value = Math.Clamp(Math.Round(value / unit) * unit, Min, Max).ToString("0.####", CultureInfo.InvariantCulture);
        }
    }

    [RelayCommand] private void Reset() { if (Entry.Default is { } standard) Value = standard; }
}

/// <summary>Einstellungen aller Mods, ohne Dateien von Hand zu bearbeiten.</summary>
public sealed partial class ConfigViewModel(ShellViewModel shell) : PageViewModel(shell, "Mod-Einstellungen", Icons.Sliders)
{
    private const int MaxRows = 250;
    private const string Own = "Client (nur bei dir)", Shared = "Vorgabe für alle", Game = "Spiel (alle Werte)";
    private readonly Dictionary<string, Dictionary<string, string>> _open = [];
    private ConfigDocument? _document;
    private bool _loading;

    public ObservableCollection<ConfigFile> Files { get; } = [];
    public ObservableCollection<SettingRow> Rows { get; } = [];
    [ObservableProperty] public partial ConfigFile? Selected { get; set; }
    [ObservableProperty] public partial string Filter { get; set; } = "";
    [ObservableProperty] public partial bool ShowAll { get; set; }
    [ObservableProperty] public partial string? Hint { get; set; }
    [ObservableProperty] public partial string ChangeText { get; set; } = "";
    [ObservableProperty] public partial bool HasChanges { get; set; }
    [ObservableProperty] public partial bool CanShare { get; set; }
    [ObservableProperty] public partial bool HasFile { get; set; }

    public override Task Load()
    {
        var keep = Selected?.Path;
        var files = new List<ConfigFile>();
        if (Shell.IsHost && Shell.HostInstall is { HasServer: true } host)
        {
            files.AddRange(ConfigFiles.Server(host, ShowAll));
            files.AddRange(ConfigFiles.Client(host.SyncRoot, Shared));
        }
        if (Shell.PlayerInstall is { HasGame: true } player)
        {
            files.AddRange(ConfigFiles.Client(player.Root, Own));
            var folder = new GameSettings(player).Folder;
            if (Directory.Exists(folder)) files.AddRange(Directory.GetFiles(folder, "*.ini").Select(file => new ConfigFile(Game, Path.GetFileName(file), file)));
        }
        _loading = true;
        Files.Clear();
        foreach (var file in files) Files.Add(file);
        _loading = false;
        Selected = Files.FirstOrDefault(file => file.Path == keep) ?? Files.FirstOrDefault();
        Read();
        return Task.CompletedTask;
    }

    partial void OnSelectedChanged(ConfigFile? value) { if (!_loading) _ = Shell.Guard(() => { Read(); return Task.CompletedTask; }); }
    partial void OnFilterChanged(string value) => Show();
    partial void OnShowAllChanged(bool value) => _ = Shell.Guard(Load);

    private void Read()
    {
        _document = null;
        HasFile = Selected is not null;
        CanShare = Shell.IsHost && Selected?.Group == Own && Shell.HostInstall is { HasServer: true };
        if (Selected is { } file)
            try { _document = ConfigDocument.Load(file.Path); }
            catch (Exception ex) when (ex is IOException or HideoutException) { Rows.Clear(); Hint = ex.Message; Count(); return; }
        Show();
    }

    private Dictionary<string, string> Changes => Selected is { } file ? _open.TryGetValue(file.Path, out var known) ? known : _open[file.Path] = [] : [];

    private void Show()
    {
        Rows.Clear();
        if (_document is null) { Hint = "Noch keine Einstellungen. Server-Mods bringen sie mit, Client-Mods legen sie beim ersten Spielstart an."; Count(); return; }
        var found = _document.Entries.DistinctBy(entry => entry.Id).Where(entry => Filter.Length == 0 || $"{entry.Section} {entry.Key} {entry.Description}".Contains(Filter, StringComparison.OrdinalIgnoreCase)).ToList();
        string? section = null;
        foreach (var entry in found.Take(MaxRows))
        {
            SettingRow? row = null;
            row = new SettingRow(entry, 0, () => Track(row!)) { Header = entry.Section != section && entry.Section.Length > 0 ? entry.Section : null };
            if (Changes.TryGetValue(entry.Id, out var value)) row.Value = value;
            section = entry.Section;
            Rows.Add(row);
        }
        Hint = found.Count == 0 ? Filter.Length > 0 ? "Nichts gefunden" : "Diese Datei enthält keine einzelnen Werte" : found.Count > MaxRows ? $"{MaxRows} von {found.Count} Werten, bitte die Suche nutzen" : null;
        Count();
    }

    private void Track(SettingRow row)
    {
        if (row.IsChanged) Changes[row.Entry.Id] = row.Value; else Changes.Remove(row.Entry.Id);
        Count();
    }

    private void Count()
    {
        var count = Changes.Count;
        (HasChanges, ChangeText) = (count > 0, count switch { 0 => "", 1 => "1 Änderung nicht gespeichert", _ => $"{count} Änderungen nicht gespeichert" });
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

    [RelayCommand] private void OpenFile() { if (Selected is { } file) Shell.Desktop.Open(Path.GetDirectoryName(file.Path)!); }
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

public sealed record ProfileRow(ProfileInfo Profile)
{
    public string Name => Profile.Name ?? (Profile.Broken ? "Beschädigtes Profil" : Profile.Login);
    public string Info => Profile.Broken ? $"{Profile.Id} · nicht lesbar" : string.Join(" · ", new[]
    {
        Profile.Name is null ? "noch kein Charakter" : $"Level {Profile.Level} {Profile.Side?.ToUpperInvariant()}", Profile.Edition,
        Profile.Played > TimeSpan.Zero ? $"{Profile.Played.TotalHours:0.#} h gespielt" : null, $"zuletzt {Profile.Changed:dd.MM.yyyy HH:mm}", Profile.Name is not null && Profile.Name != Profile.Login ? $"Login {Profile.Login}" : null,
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
        foreach (var profile in Service.List()) Rows.Add(new ProfileRow(profile));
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
