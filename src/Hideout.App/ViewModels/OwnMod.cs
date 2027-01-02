using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App.ViewModels;

/// <param name="On">null bei allem, was sich nicht abschalten lässt.</param>
public sealed record OwnFeature(string Name, string Text, bool? On)
{
    public string State => On switch { true => "an", false => "aus", _ => "immer an" };
    public double Opacity => On == false ? 0.5 : 1;
}

/// <summary>Die mitgelieferte Mod von Hideout Control. Sie steht nicht in der Mod-Liste, verändert das Spiel aber genauso.</summary>
public sealed partial class OwnMod(ShellViewModel shell, string version, bool server, bool client, RoundSettings settings) : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MoreText))] public partial bool ShowAll { get; set; }
    public string MoreText => ShowAll ? "Weniger" : "Was sie ändert";
    public string Info => $"{version} · {(server && client ? "Server + Client" : server ? "Server, Client-Teil fehlt" : "Client, Server-Teil fehlt")} · aktualisiert sich mit Hideout Control";
    [RelayCommand] private void Toggle() => ShowAll = !ShowAll;
    [RelayCommand] private void OpenRules() => shell.Open<RulesViewModel>();

    public List<OwnFeature> Features { get; } =
    [
        new("Raid-Würfel", "Gegnerdichte, Können, Bosse und Sondergruppen je Raid", settings.Dice.Enabled),
        new("Raid-Bedingungen", "Airdrops, Wetter, Uhrzeit und seltene Ereignisse", settings.Conditions is var raid && (raid.Airdrops || raid.Weather || raid.Time || raid.ClosedExits + raid.Looted + raid.Blackout + raid.Artillery + raid.Zombies > 0)),
        new("Zufällige Quests", "Waffen, Karten und Abgaben wechseln", settings.Quests.Enabled),
        new("Händler-Würfel", "Bestände und Preise wechseln mit jeder Lieferung", settings.Traders.Enabled),
        new("Schwächerer Fence", "Weniger, schlechtere und teurere Ware", settings.WeakFence),
        new("Eigener Stash", "Größe je Ausbaustufe und Level", settings.CustomStash),
        new("Bot-Gruppen", "KI-PMC-Trupps passend zu eurer Teamgröße", settings.ScaleBotGroups),
        new("Eigene KI-Namen", "Namen für KI-PMCs", settings.BotNames.Names.Count > 0),
        new("Gemischte Raids", "Scavs und PMCs im selben Raid", settings.MixedSides),
        new("Namensschilder", "Nur vom eigenen Team", settings.TeamOnlyNamePlates),
        new("Teams und Spawns", "Startpunkte je Team, Pings nur im eigenen Team, Wertung", null),
        new("Sprachchat", "Behebt Fehler von Fika, ohne Sprechtaste, lautere Mitspieler", null),
        new("Tastenübersicht", "F1 zeigt im Spiel alle wichtigen Tasten", null),
        new("Profilschutz", "Kennwort für Profile, einstellbar unter „Spielen“", null),
    ];

    public static OwnMod? Read(ShellViewModel shell, SptInstall install, RoundSettings settings)
    {
        var (server, client) = (Path.Combine(install.ModRoot, "HideoutControl.Server.dll"), Path.Combine(install.SyncRoot, "BepInEx", "plugins", "HideoutControl", "HideoutControl.Client.dll"));
        var found = new[] { server, client }.FirstOrDefault(File.Exists);
        if (found is null) return null;
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(found).ProductVersion?.Split('+')[0];
        return new OwnMod(shell, string.IsNullOrEmpty(version) ? "Version unbekannt" : version, File.Exists(server), File.Exists(client), settings);
    }
}
