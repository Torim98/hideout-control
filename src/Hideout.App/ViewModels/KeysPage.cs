using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App.ViewModels;

public sealed record KeyRow(KeyLine Line)
{
    public string? Warning => Line.Clash is null ? null : $"Doppelt belegt: auch {Line.Clash}";
}
public sealed record KeyGroup(string Title, List<KeyRow> Rows);

/// <summary>Alle Tasten der Mods auf einen Blick, für den zweiten Bildschirm. Im Spiel zeigt F1 dieselbe Liste.</summary>
public sealed partial class KeysViewModel(ShellViewModel shell) : PageViewModel(shell, "Tasten", Icons.Keyboard)
{
    [ObservableProperty] public partial IReadOnlyList<KeyGroup> Groups { get; set; } = [];
    [ObservableProperty] public partial string Hint { get; set; } = "";
    [ObservableProperty] public partial string? Warning { get; set; }

    public override async Task Load()
    {
        var install = Shell.PlayerInstall ?? Shell.HostInstall;
        if (install is not { HasGame: true }) { (Groups, Hint, Warning) = ([], "Die Tasten stehen hier, sobald das Spiel unter „Spielen“ eingerichtet ist.", null); return; }
        var lines = await Task.Run(() => KeyList.Read(install));
        Groups = lines.GroupBy(line => line.Place).Select(group => new KeyGroup(KeyOverview.Title(group.Key), group.Select(line => new KeyRow(line)).ToList())).ToList();
        var own = lines.Find(line => line.Source == "Hideout Control")?.Keys;
        Hint = (own is null ? "" : $"Im Spiel zeigt {own} dieselbe Liste, im Raid nur, solange du die Taste hältst. ") + "Neue Mods tauchen nach dem ersten Spielstart auf.";
        var clashes = lines.Where(line => line.Clash is not null).Select(line => line.Keys).Distinct().ToList();
        Warning = clashes.Count == 0 ? null : $"Doppelt belegt: {string.Join(", ", clashes)}. Ändern kannst du das im Spiel mit F12 oder unter „Mod-Einstellungen“.";
    }

    [RelayCommand] private Task Refresh() => Shell.Guard(Load);
    [RelayCommand] private void OpenConfigs() => Shell.Open<ConfigViewModel>();
}
