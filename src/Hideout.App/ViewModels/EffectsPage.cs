using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;

namespace Hideout.App.ViewModels;

public sealed record EffectRow(Effect Effect)
{
    public string Color => Effect.State switch { EffectState.Conflict => "#D0604A", EffectState.Overrules => "#D0A24C", _ => "#8FAE5A" };
    public string State => Effect.State switch { EffectState.Conflict => "Konflikt", EffectState.Overrules => "Überstimmt andere", EffectState.Together => "Wirken zusammen", _ => "Eindeutig" };
    public bool HasOverruled => Effect.Overruled.Count > 0;
    public string Overruled => "Wirkt nicht: " + string.Join(", ", Effect.Overruled.Select(entry => $"{entry.Source} „{entry.What}“"));
}

public sealed record EffectGroup(string Title, List<EffectRow> Rows);

/// <summary>Zeigt, welche Einstellung greift, wenn mehrere Mods dasselbe ändern.</summary>
public sealed partial class EffectsViewModel(ShellViewModel shell) : PageViewModel(shell, "Was gilt?", Icons.Eye)
{
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string? Pending { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<EffectGroup> Groups { get; set; } = [];

    public override async Task Load()
    {
        Available = Shell.HostInstall is { HasServer: true };
        if (!Available) return;
        var report = await Read(Shell);
        (Status, Pending) = (report.Status, report.Pending);
        var (conflicts, overruled) = (report.Effects.Count(effect => effect.State == EffectState.Conflict), report.Effects.Sum(effect => effect.Overruled.Count));
        Summary = conflicts > 0 ? $"{conflicts} Bereiche stehen im Konflikt, dort musst du dich entscheiden." : overruled switch { 0 => "Keine Einstellung kommt einer anderen in die Quere.", 1 => "Eine Einstellung ist wirkungslos, weil eine andere sie überstimmt.", _ => $"{overruled} Einstellungen sind wirkungslos, weil andere sie überstimmen." };
        Groups = report.Effects.GroupBy(effect => effect.Group).Select(group => new EffectGroup(group.Key, group.Select(effect => new EffectRow(effect)).ToList())).ToList();
    }

    public static Task<EffectReport> Read(ShellViewModel shell) => Effects.Read(shell.HostInstall!, new RoundControl(shell.HostInstall!, shell.Settings.Port));

    [RelayCommand] private Task Refresh() => Shell.Guard(Load);
    [RelayCommand] private void OpenRules() => Shell.Open<RulesViewModel>();
    [RelayCommand] private void OpenConfigs() => Shell.Open<ConfigViewModel>();
}
