using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;

namespace Hideout.App.ViewModels;

public abstract partial class PageViewModel(ShellViewModel shell, string title, string icon) : ObservableObject
{
    public ShellViewModel Shell { get; } = shell;
    public string Title { get; } = title;
    /// <summary>SVG-Pfad im 24er-Raster.</summary>
    public string Icon { get; } = icon;
    /// <summary>Raum im Versteck, steht als Ortsangabe über der Seite.</summary>
    public string Station => Title switch
    {
        "Server" => "Generatorraum", "Spielen" => "Ausgang zum Raid", "Mods" => "Werkbank", "Mod-Ampel" => "Nachrichtenzentrale", "Mod-Einstellungen" => "Werkbank",
        "Spieleinstellungen" => "Schießstand", "Profile" => "Spinde", "Netzwerk" => "Funkraum", "Rangliste" => "Ruhmeshalle", "Regeln" => "Planungstisch",
        "Tasten" => "Merkzettel", "Updates" => "Versorgung", "Backups" => "Lager", "Mod-Archiv" => "Lager", _ => "Technikraum",
    };
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public virtual Task Load() => Task.CompletedTask;
}

/// <summary>Dialoge und Zwischenablage liegen im Fenster, die ViewModels bleiben damit testbar.</summary>
public interface IDesktop
{
    Task<string?> PickFolder(string title);
    Task<IReadOnlyList<string>> PickArchives();
    Task<string?> PickConfig(string title);
    Task Copy(string text);
    Task<bool> Confirm(string title, string text, string action);
    void Open(string target);
}

public sealed partial class ShellViewModel : ObservableObject
{
    private CancellationTokenSource? _cancel;

    public ShellViewModel(IDesktop desktop, AppSettings settings)
    {
        Desktop = desktop;
        Settings = settings;
        ModArchive.Current = ModArchive.From(settings);
        Rebuild();
    }

    public IDesktop Desktop { get; }
    public AppSettings Settings { get; private set; }
    public ObservableCollection<PageViewModel> Pages { get; } = [];
    public string Version => $"v{typeof(ShellViewModel).Assembly.GetName().Version?.ToString(3)}";

    [ObservableProperty] public partial PageViewModel? Current { get; set; }
    [ObservableProperty] public partial bool NeedsRole { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string BusyText { get; set; } = "";
    [ObservableProperty] public partial string BusyDetail { get; set; } = "";
    [ObservableProperty] public partial double BusyPercent { get; set; }
    [ObservableProperty] public partial bool BusyIndeterminate { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial bool MessageIsError { get; set; }
    [ObservableProperty] public partial string? NewVersion { get; set; }

    public bool IsHost => Settings.Role == "host";
    public string RoleName => IsHost ? "Host" : "Spieler";
    public SptInstall? HostInstall => Settings.HostRoot is { } root ? new SptInstall(root) : null;
    public SptInstall? PlayerInstall => Settings.PlayerRoot is { } root ? new SptInstall(root) : null;
    public ServerController? Server { get; private set; }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        var before = Settings;
        Settings = change(Settings);
        Settings.Save();
        ModArchive.Current = ModArchive.From(Settings);
        // Ein laufender Server behält seinen Controller, sonst ließe er sich nicht mehr beenden
        if ((before.HostRoot != Settings.HostRoot || before.Port != Settings.Port) && Server is not { IsRunning: true }) CreateServer();
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(HostInstall));
        OnPropertyChanged(nameof(PlayerInstall));
    }

    /// <summary>Merkt sich den Zielordner sofort, damit er Neustart und Abbruch übersteht.</summary>
    public void RememberTarget(string folder)
    {
        if (!string.IsNullOrWhiteSpace(folder) && folder != Settings.TargetFolder) Update(settings => settings with { TargetFolder = folder });
    }

    private void CreateServer() => Server = HostInstall is { } install ? new ServerController(install, Settings.Port) : null;

    private void Rebuild()
    {
        NeedsRole = Settings.Role is null;
        Pages.Clear();
        if (NeedsRole) return;
        if (Server is null) CreateServer();
        if (IsHost)
            foreach (var page in new PageViewModel[] { new HostViewModel(this), new ModsViewModel(this), new ReadinessViewModel(this), new ArchiveViewModel(this), new ConfigViewModel(this), new EffectsViewModel(this), new GameSettingsViewModel(this), new KeysViewModel(this), new ProfilesViewModel(this), new NetworkViewModel(this), new LeaderboardViewModel(this), new RulesViewModel(this), new UpdateViewModel(this), new BackupViewModel(this), new SystemViewModel(this) }) Pages.Add(page);
        Pages.Insert(IsHost ? 1 : 0, new PlayerViewModel(this));
        if (!IsHost) { Pages.Add(new GameSettingsViewModel(this)); Pages.Add(new KeysViewModel(this)); Pages.Add(new ConfigViewModel(this)); Pages.Add(new NetworkViewModel(this)); Pages.Add(new LeaderboardViewModel(this)); Pages.Add(new SystemViewModel(this)); }
        OnPropertyChanged(nameof(IsHost));
        OnPropertyChanged(nameof(RoleName));
        Select(Pages[0]);
    }

    [RelayCommand] private void ChooseRole(string role) { Update(settings => settings with { Role = role }); Rebuild(); }
    [RelayCommand] private void SwitchRole() => ChooseRole(IsHost ? "player" : "host");
    [RelayCommand] private void Select(PageViewModel page)
    {
        foreach (var other in Pages) other.IsSelected = other == page;
        Current = page;
        _ = Guard(page.Load);
    }
    public void Open<T>() where T : PageViewModel { if (Pages.OfType<T>().FirstOrDefault() is { } page) Select(page); }
    [RelayCommand] private void Dismiss() => Message = null;
    [RelayCommand] private void Cancel() => _cancel?.Cancel();
    [RelayCommand] private Task InstallUpdate() => Run("Hideout Control aktualisieren", async (progress, token) =>
    {
        await SelfUpdate.Apply(progress, token);
        Show("Aktualisiert. Beim nächsten Start läuft die neue Version.");
        NewVersion = null;
    });

    public async Task CheckForUpdate()
    {
        try { NewVersion = await SelfUpdate.Newer(); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or HideoutException) { /* offline ist kein Fehler */ }
    }

    public void Show(string text, bool error = false) { MessageIsError = error; Message = text; }

    /// <summary>Lange Aktion mit Fortschritt. Es läuft immer nur eine.</summary>
    public async Task<bool> Run(string label, Func<IProgress<StepProgress>, CancellationToken, Task> action)
    {
        if (IsBusy) { Show("Bitte warten, es läuft noch eine andere Aktion"); return false; }
        (IsBusy, BusyText, BusyDetail, BusyIndeterminate, Message) = (true, label, "", true, null);
        _cancel = new CancellationTokenSource();
        var progress = new Progress<StepProgress>(step => (BusyText, BusyDetail, BusyIndeterminate, BusyPercent) = (step.Step, step.Detail ?? "", step.Percent is null, step.Percent ?? 0));
        StayAwake(true);
        try { return await Guard(() => action(progress, _cancel.Token)); }
        finally { StayAwake(false); IsBusy = false; _cancel.Dispose(); _cancel = null; }
    }

    // Beim Warten auf ein großes EFT-Update schliefe der PC sonst ein. Der Bildschirm darf ausgehen.
    private static void StayAwake(bool on) { if (OperatingSystem.IsWindows()) SetThreadExecutionState(on ? 0x80000001 : 0x80000000); }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    public async Task<bool> Guard(Func<Task> action)
    {
        try { await action(); return true; }
        catch (OperationCanceledException) { Show("Abgebrochen"); }
        catch (HideoutException ex) { Show(ex.Message, true); }
        catch (HttpRequestException ex) { Show($"Keine Verbindung: {ex.Message}", true); }
        catch (UnauthorizedAccessException ex) { Show($"Zugriff verweigert: {ex.Message}", true); }
        catch (Exception ex)
        {
            Trace.TraceError(ex.ToString());
            CrashLog.Write(ex);
            Show($"Unerwarteter Fehler: {ex.Message} (Details in {CrashLog.Path})", true);
        }
        return false;
    }

    public void InstallCompanion(ModManager mods)
    {
        var assembly = typeof(ShellViewModel).Assembly;
        using var server = assembly.GetManifestResourceStream("server.dll")!;
        using var client = assembly.GetManifestResourceStream("client.dll")!;
        mods.InstallCompanion(server, client);
    }

    public static void OnUi(Action action) => Dispatcher.UIThread.Post(action);
}

public static class CrashLog
{
    public static string Path { get; } = System.IO.Path.Combine(AppPaths.Root, "fehler.log");
    public static void Write(Exception ex)
    {
        try { Directory.CreateDirectory(AppPaths.Root); File.AppendAllText(Path, $"{DateTime.Now:s} {ex}\n\n"); }
        catch (IOException) { }
    }
}

public static class Icons
{
    public const string Server = "M4 4h16v6H4zM4 14h16v6H4zM7 7h.01M7 17h.01";
    public const string Play = "M7 4l12 8-12 8z";
    public const string Mods = "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5";
    public const string Check = "M4 12l5 5L20 6";
    public const string Sliders = "M4 8h9M17 8h3M4 16h3M11 16h9M13 6v4h4V6zM7 14v4h4v-4z";
    public const string Game = "M7 8h10a4 4 0 0 1 4 4l-1 5-4-2H8l-4 2-1-5a4 4 0 0 1 4-4zM8 10v4M6 12h4M16 12h.01";
    public const string Keyboard = "M3 7h18v10H3zM7 10h.01M11 10h.01M15 10h.01M18 10h.01M8 14h8";
    public const string People = "M9 11a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM3 20c0-4 3-6 6-6s6 2 6 6M16 5a3 3 0 0 1 0 6M17 14c2 .5 4 2.500 4 6";
    public const string Network = "M12 4v5M12 9l-6 6M12 9l6 6M10 2h4v3h-4zM4 15h4v4H4zM16 15h4v4h-4z";
    public const string Trophy = "M7 4h10v6a5 5 0 0 1-10 0zM7 6H4a3 3 0 0 0 3 4M17 6h3a3 3 0 0 1-3 4M12 15v5M8 20h8";
    public const string Eye = "M2 12c3-5 6-7 10-7s7 2 10 7c-3 5-6 7-10 7s-7-2-10-7zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z";
    public const string Rules = "M4 7h10M18 7h2M4 17h2M10 17h10M14 5v4M6 15v4";
    public const string Update = "M20 11a8 8 0 0 0-14-4L4 9M4 4v5h5M4 13a8 8 0 0 0 14 4l2-2M20 20v-5h-5";
    public const string Archive = "M3 6h18v14H3zM3 11h18M9 6v5M15 6v5M10 15h4";
    public const string Backup = "M4 5h16v4H4zM6 9v10h12V9M10 13h4";
    public const string System = "M4 5h16v11H4zM9 20h6M12 16v4";
}
