using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Hideout.App.ViewModels;

namespace Hideout.App.Views;

public partial class MainWindow : Window, IDesktop
{
    private bool _closing;
    public MainWindow() => AvaloniaXamlLoader.Load(this);

    // Ein offener Server würde sonst unsichtbar weiterlaufen oder ohne Speichern enden
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || DataContext is not ShellViewModel { Server: { IsRunning: true } server } shell) return;
        e.Cancel = true;
        if (!await Confirm("Server läuft noch", "Beim Schließen wird der Server beendet, laufende Raids gehen verloren.", "Server beenden und schließen")) return;
        await shell.Run("Server beenden", async (_, _) => await server.Stop());
        _closing = true;
        Close();
    }

    public async Task<string?> PickFolder(string title) =>
        (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<IReadOnlyList<string>> PickArchives() =>
        (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Mod-Archive wählen", AllowMultiple = true, FileTypeFilter = [new FilePickerFileType("Archive") { Patterns = ["*.zip", "*.7z", "*.rar"] }] }))
        .Select(file => file.TryGetLocalPath()).OfType<string>().ToList();

    public async Task<string?> PickConfig(string title) =>
        (await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = [new FilePickerFileType("Einstellungen") { Patterns = ["*.cfg", "*.json", "*.jsonc", "*.ini"] }] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task Copy(string text) { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text); }

    // Programme wie Greed suchen ihre Dateien im Arbeitsordner, nicht neben sich
    public void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = File.Exists(target) ? Path.GetDirectoryName(target) : "" });

    public async Task<bool> Confirm(string title, string text, string action)
    {
        var yes = new Button { Content = action, Classes = { "primary" } };
        var no = new Button { Content = "Abbrechen", IsCancel = true };
        var dialog = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background,
            Content = new StackPanel { Margin = new(24), Spacing = 18, Children = { new Caps { Text = title, Classes = { "h2" } }, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } } } },
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool?>(this) == true;
    }
}

public partial class HostView : UserControl { public HostView() => AvaloniaXamlLoader.Load(this); }
public partial class PlayerView : UserControl { public PlayerView() => AvaloniaXamlLoader.Load(this); }
public partial class ModsView : UserControl { public ModsView() => AvaloniaXamlLoader.Load(this); }
public partial class ReadinessView : UserControl { public ReadinessView() => AvaloniaXamlLoader.Load(this); }
public partial class ConfigView : UserControl { public ConfigView() => AvaloniaXamlLoader.Load(this); }
public partial class GameSettingsView : UserControl { public GameSettingsView() => AvaloniaXamlLoader.Load(this); }
public partial class ProfilesView : UserControl { public ProfilesView() => AvaloniaXamlLoader.Load(this); }
public partial class NetworkView : UserControl { public NetworkView() => AvaloniaXamlLoader.Load(this); }
public partial class LeaderboardView : UserControl { public LeaderboardView() => AvaloniaXamlLoader.Load(this); }
public partial class RulesView : UserControl { public RulesView() => AvaloniaXamlLoader.Load(this); }
public partial class EffectsView : UserControl { public EffectsView() => AvaloniaXamlLoader.Load(this); }
public partial class KeysView : UserControl { public KeysView() => AvaloniaXamlLoader.Load(this); }
public partial class UpdateView : UserControl { public UpdateView() => AvaloniaXamlLoader.Load(this); }
public partial class ArchiveView : UserControl { public ArchiveView() => AvaloniaXamlLoader.Load(this); }
public partial class BackupView : UserControl { public BackupView() => AvaloniaXamlLoader.Load(this); }
public partial class SystemView : UserControl { public SystemView() => AvaloniaXamlLoader.Load(this); }
