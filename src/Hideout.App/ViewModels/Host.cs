using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App.ViewModels;

public sealed partial class Choice(string id, string name, bool selected, Action? changed = null) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] public partial bool Selected { get; set; } = selected;
    partial void OnSelectedChanged(bool value) => changed?.Invoke();
}

public sealed record TeamCard(string Name, string Members);

/// <summary>Server starten und den nächsten Raid einstellen.</summary>
public sealed partial class HostViewModel : PageViewModel
{
    private const int VisibleLines = 600;
    private bool _loading;
    private ServerController? _attached;

    public HostViewModel(ShellViewModel shell) : base(shell, "Server", Icons.Server) => WithMarker = shell.Settings.UseClientMarker;

    public ObservableCollection<Choice> Players { get; } = [];
    public ObservableCollection<Choice> MapPool { get; } = [];
    public ObservableCollection<TeamCard> Teams { get; } = [];
    public ObservableCollection<LogLine> Log { get; } = [];
    public ObservableCollection<LogFinding> Findings { get; } = [];

    [ObservableProperty] public partial bool Installed { get; set; }
    [ObservableProperty] public partial string InstallText { get; set; } = "";
    [ObservableProperty] public partial string NewFolder { get; set; } = SptInstaller.SuggestTarget();
    partial void OnNewFolderChanged(string value) => Shell.RememberTarget(value);
    [ObservableProperty] public partial bool WithGame { get; set; } = true;
    public ObservableCollection<SptChoice> Versions { get; } = [];
    [ObservableProperty] public partial SptChoice? SelectedVersion { get; set; }
    [ObservableProperty] public partial string VersionHint { get; set; } = "Verfügbare Versionen werden geladen …";
    partial void OnSelectedVersionChanged(SptChoice? value)
    {
        if (value is null) return;
        VersionHint = value.Problem ?? $"Für EFT-Build {value.Release.ClientVersion}, Fika ist {(value.Fika is null ? "gerade nicht prüfbar" : "verfügbar")}";
        if (!_loading) Shell.Update(settings => settings with { ChosenSpt = value.Version });
    }
    /// <summary>Optional: Nach der Installation genügt ein Platzhalter-Marker, das Original-EFT ist dann nicht mehr nötig.</summary>
    [ObservableProperty] public partial bool WithMarker { get; set; }
    [ObservableProperty] public partial string State { get; set; } = "Aus";
    [ObservableProperty] public partial bool Running { get; set; }
    [ObservableProperty] public partial bool Ready { get; set; }
    [ObservableProperty] public partial bool Ranked { get; set; }
    [ObservableProperty] public partial bool OneTeam { get; set; }
    [ObservableProperty] public partial bool TeamMode { get; set; }
    [ObservableProperty] public partial bool FreeForAll { get; set; }
    [ObservableProperty] public partial int TeamSize { get; set; } = 2;
    [ObservableProperty] public partial bool ScavTogether { get; set; }
    [ObservableProperty] public partial bool ScavTeams { get; set; }
    [ObservableProperty] public partial bool ScavAlone { get; set; }
    [ObservableProperty] public partial int ScavTeamSize { get; set; } = 2;
    [ObservableProperty] public partial bool MixedSides { get; set; }
    [ObservableProperty] public partial bool RandomMap { get; set; }
    [ObservableProperty] public partial string NextMap { get; set; } = "–";
    [ObservableProperty] public partial string TeamHint { get; set; } = "";
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial bool ShowLog { get; set; }

    public static IReadOnlyList<int> TeamSizes { get; } = Enumerable.Range(2, BotGroups.LargestTeam - 1).ToList();

    public override async Task Load()
    {
        if (Shell.Settings.TargetFolder is { } target) NewFolder = target;
        var install = Shell.HostInstall;
        Installed = install is { HasServer: true };
        if (install is null || !Installed) { await LoadVersions(); return; }
        var version = install.Version();
        InstallText = version is { } v ? $"SPT {v.Spt} für EFT {v.Eft} · {install.Root}" : install.Root;
        Address = Shell.Settings.PublicAddress ?? DetectAddress();
        Attach();
        RefreshState();
        await LoadRound();
    }

    private async Task LoadVersions()
    {
        if (Shell.IsBusy) return;
        var choices = await SptVersions.Choices();
        _loading = true;
        Versions.Clear();
        foreach (var choice in choices) Versions.Add(choice);
        // Eine gemerkte Version, die es nicht mehr gibt, fällt auf die empfohlene zurück
        SelectedVersion = choices.Find(choice => choice.Version == Shell.Settings.ChosenSpt) ?? choices.Find(choice => choice.Recommended) ?? choices.FirstOrDefault();
        _loading = false;
        if (SelectedVersion is null) VersionHint = "Gerade wird keine passende SPT-Version angeboten";
    }

    private async Task LoadRound()
    {
        var control = Round();
        Apply(await control.Load());
        var selected = Players.Where(player => !player.Selected).Select(player => player.Id).ToHashSet();
        Players.Clear();
        foreach (var player in await control.Players()) Players.Add(new Choice(player.Id, player.Online ? $"{player.Name} · online" : player.Name, !selected.Contains(player.Id)));
        if (Players.Count == 0) TeamHint = "Noch keine Spieler. Jeder legt sein Profil beim ersten Start im SPT-Launcher an.";
    }

    private RoundControl Round() => new(Shell.HostInstall!, Shell.Settings.Port);

    private void Apply(RoundState state)
    {
        _loading = true;
        var settings = state.Settings;
        (Ranked, RandomMap, TeamSize) = (settings.Ranked, settings.RandomMap, Math.Clamp(settings.TeamSize, 2, BotGroups.LargestTeam));
        (OneTeam, TeamMode, FreeForAll) = (settings.Mode == Hideout.Shared.TeamMode.OneTeam, settings.Mode == Hideout.Shared.TeamMode.Teams, settings.Mode == Hideout.Shared.TeamMode.FreeForAll);
        (ScavTogether, ScavTeams, ScavAlone) = (settings.ScavMode == Hideout.Shared.TeamMode.OneTeam, settings.ScavMode == Hideout.Shared.TeamMode.Teams, settings.ScavMode == Hideout.Shared.TeamMode.FreeForAll);
        (ScavTeamSize, MixedSides) = (Math.Clamp(settings.ScavTeamSize, 2, BotGroups.LargestTeam), settings.MixedSides);
        NextMap = settings.RandomMap ? Maps.Display(state.NextMap) : "freie Wahl";
        if (MapPool.Count == 0) foreach (var (id, name) in Maps.Names) MapPool.Add(new Choice(id, name, false, () => _ = SaveRound()));
        foreach (var map in MapPool) map.Selected = settings.MapPool.Contains(map.Id);
        Teams.Clear();
        var names = Players.ToDictionary(player => player.Id, player => player.Name.Split(" · ")[0]);
        foreach (var team in state.NextTeams ?? []) Teams.Add(new TeamCard(settings.Mode == Hideout.Shared.TeamMode.FreeForAll ? "Solo" : team.Name, string.Join(", ", team.Members.Select(id => names.GetValueOrDefault(id, "?")))));
        TeamHint = settings.Mode switch
        {
            Hideout.Shared.TeamMode.OneTeam => "Alle starten zusammen am selben Punkt.",
            Hideout.Shared.TeamMode.FreeForAll => "Jeder startet an einem eigenen, weit entfernten Punkt.",
            _ when Teams.Count > 0 => "Diese Teams gelten für den nächsten Raid.",
            _ => "Ohne Auslosung lost der Server beim Raidstart selbst.",
        };
        _loading = false;
    }

    private async Task SaveRound()
    {
        if (_loading || !Installed) return;
        await Shell.Guard(async () =>
        {
            var control = Round();
            var mode = FreeForAll ? Hideout.Shared.TeamMode.FreeForAll : TeamMode ? Hideout.Shared.TeamMode.Teams : Hideout.Shared.TeamMode.OneTeam;
            var scavs = ScavTogether ? Hideout.Shared.TeamMode.OneTeam : ScavTeams ? Hideout.Shared.TeamMode.Teams : Hideout.Shared.TeamMode.FreeForAll;
            var current = (await control.Load()).Settings;
            Apply(await control.Configure(current with { Ranked = Ranked, Mode = mode, TeamSize = TeamSize, ScavMode = scavs, ScavTeamSize = ScavTeamSize, MixedSides = MixedSides, RandomMap = RandomMap, MapPool = MapPool.Where(map => map.Selected).Select(map => map.Id).ToList() }));
        });
    }

    partial void OnRankedChanged(bool value) => _ = SaveRound();
    partial void OnRandomMapChanged(bool value) => _ = SaveRound();
    partial void OnTeamSizeChanged(int value) => _ = SaveRound();
    partial void OnScavTeamSizeChanged(int value) => _ = SaveRound();
    partial void OnMixedSidesChanged(bool value) => _ = SaveRound();
    // Beim Umschalten melden sich zwei RadioButtons, gespeichert wird nur einmal
    partial void OnOneTeamChanged(bool value) { if (value) _ = SaveRound(); }
    partial void OnTeamModeChanged(bool value) { if (value) _ = SaveRound(); }
    partial void OnFreeForAllChanged(bool value) { if (value) _ = SaveRound(); }
    partial void OnScavTogetherChanged(bool value) { if (value) _ = SaveRound(); }
    partial void OnScavTeamsChanged(bool value) { if (value) _ = SaveRound(); }
    partial void OnScavAloneChanged(bool value) { if (value) _ = SaveRound(); }

    [RelayCommand] private Task DrawMap() => Shell.Guard(async () => Apply(await Round().DrawMap()));
    [RelayCommand] private Task DrawTeams() => Shell.Guard(async () =>
    {
        var chosen = Players.Where(player => player.Selected).Select(player => player.Id).ToList();
        if (chosen.Count < 2) throw new HideoutException("Bitte mindestens zwei Spieler auswählen");
        Apply(await Round().DrawTeams(chosen));
    });
    [RelayCommand] private Task Refresh() => Shell.Guard(LoadRound);

    [RelayCommand] private async Task BrowseNew() { if (await Shell.Desktop.PickFolder("Leeren Ordner für SPT wählen") is { } folder) NewFolder = folder; }
    [RelayCommand] private async Task UseExisting()
    {
        if (await Shell.Desktop.PickFolder("Vorhandene SPT-5-Installation wählen") is not { } folder) return;
        await Shell.Guard(async () =>
        {
            var install = new SptInstall(folder);
            if (!install.HasServer) throw new HideoutException("In diesem Ordner liegt kein SPT 5 (SPT_Runtime fehlt)");
            Shell.InstallCompanion(new ModManager(install));
            Shell.Update(settings => settings with { HostRoot = folder, PlayerRoot = install.HasGame ? folder : settings.PlayerRoot });
            if (Shell.Settings.UseClientMarker)
                try { await ClientMarker.Apply(folder, Shell.Settings); }
                catch (HideoutException ex) { Shell.Show($"Installation übernommen, aber Marker nicht angelegt: {ex.Message}", true); }
            await Load();
        });
    }

    [RelayCommand] private async Task Install()
    {
        var done = await Shell.Run("SPT installieren", async (progress, token) =>
        {
            var release = SptVersions.Pick(await SptVersions.Choices(token), SelectedVersion?.Version ?? Shell.Settings.ChosenSpt).Release;
            Shell.Update(settings => settings with { ChosenSpt = release.FullVersion });
            Shell.RememberTarget(NewFolder);
            SptInstaller.CheckTarget(new InstallRequest(NewFolder, release, WithGame ? GameLocator.Find(Shell.Settings.GamePath) : null), WithGame);
            await SystemSetup.FixMissing(true, WithGame, Shell.Settings.Port, Shell.Settings, progress, token);
            var game = WithGame ? await GameUpdater.Ensure(Shell.Settings.GamePath, release.Build, progress, token) : null;
            await SptInstaller.Install(new InstallRequest(NewFolder, release, game), progress, token);
            var install = new SptInstall(NewFolder);
            Shell.Update(settings => settings with { HostRoot = NewFolder, TargetFolder = null, ChosenSpt = null, PlayerRoot = WithGame ? NewFolder : settings.PlayerRoot, TargetSpt = release.FullVersion, UseClientMarker = WithGame && WithMarker });
            var mods = new ModManager(install);
            Shell.InstallCompanion(mods);
            foreach (var fika in SptVersions.FikaMods) await mods.InstallFromForge(fika, release.FullVersion, progress, token);
            FikaConfigFile.Save(install.FikaConfig, new FikaOptions { Port = Shell.Settings.Port });
        });
        if (!done) return;
        await Load();
        // Eigener Schritt, damit eine abgelehnte UAC-Aufforderung die fertige Installation nicht als Fehlschlag erscheinen lässt
        if (WithGame && WithMarker && !await Shell.Run("Client-Marker anlegen", async (progress, token) => await ClientMarker.Apply(NewFolder, Shell.Settings, progress, token))) { await Load(); return; }
        Shell.Show("Server ist installiert, Fika ist dabei. Du kannst ihn jetzt starten.");
    }

    [RelayCommand] private async Task Toggle()
    {
        if (Shell.Server is not { } server) return;
        if (server.IsRunning) { await Shell.Run("Server beenden", async (_, _) => await server.Stop()); RefreshState(); return; }
        await Shell.Run("Server starten", async (progress, token) =>
        {
            var install = Shell.HostInstall!;
            Shell.InstallCompanion(new ModManager(install));
            if (Directory.Exists(install.Profiles) && Directory.EnumerateFiles(install.Profiles, "*.json").Any())
            {
                progress.Report(new StepProgress("Backup anlegen"));
                await Backups(Shell).Create("Serverstart", token);
            }
            progress.Report(new StepProgress("Server starten"));
            Log.Clear(); Findings.Clear();
            await server.Start();
            await server.WaitReady(TimeSpan.FromMinutes(3), token);
        });
        RefreshState();
        if (server.IsRunning) await Shell.Guard(LoadRound); else ShowLog = true;
    }

    [RelayCommand] private Task CopyInvite() => Shell.Guard(async () =>
    {
        var address = Address.Trim();
        if (Uri.CheckHostName(address) == UriHostNameType.Unknown) throw new HideoutException("Bitte die IP-Adresse eintragen, unter der dich deine Freunde erreichen, z. B. deine ZeroTier-IP");
        Shell.Update(settings => settings with { PublicAddress = address });
        var network = ZeroTier.Networks().Find(known => known.Id is not null && known.Contains(address))?.Id;
        var invite = HideoutClient.CreateInvite(Shell.HostInstall!, "Unser SPT-Server", address, Shell.Settings.Port, network) ?? throw new HideoutException("Bitte den Server einmal starten, dabei entstehen Zertifikat und Schlüssel");
        await Shell.Desktop.Copy(invite.Encode());
        Shell.Show(network is null ? "Einladungscode kopiert. Die Adresse liegt in keinem ZeroTier-Netzwerk, Mitspieler müssen sie selbst erreichen können."
            : "Einladungscode kopiert, dein ZeroTier-Netzwerk steckt mit drin. Schick ihn nur deinen Mitspielern und gib neue Geräte unter „Netzwerk“ frei.");
    });

    [ObservableProperty] public partial string NewPassword { get; set; } = "";
    [ObservableProperty] public partial string RepeatedPassword { get; set; } = "";
    [RelayCommand] private Task ChangePassword() => Shell.Guard(async () =>
    {
        await Round().ChangePassword(NewPassword, RepeatedPassword);
        (NewPassword, RepeatedPassword) = ("", "");
        Shell.Show("Kennwort geändert. Es gilt ab sofort für die Anmeldung als „spt“.");
    });

    [RelayCommand] private void OpenMap() => Shell.Desktop.Open($"https://127.0.0.1:{Shell.Settings.Port}/hideout/map");
    [RelayCommand] private void OpenWeb() => Shell.Desktop.Open($"https://127.0.0.1:{Shell.Settings.Port}");
    [RelayCommand] private void OpenFolder() => Shell.Desktop.Open(Shell.HostInstall!.Root);

    public static BackupService Backups(ShellViewModel shell) => new(shell.HostInstall!, shell.Settings.BackupRoot ?? Path.Combine(AppPaths.Root, "backups"), shell.Settings.KeepBackups);

    private void Attach()
    {
        if (_attached == Shell.Server || Shell.Server is null) return;
        _attached = Shell.Server;
        _attached.StateChanged += () => ShellViewModel.OnUi(RefreshState);
        _attached.LineReceived += line => ShellViewModel.OnUi(() =>
        {
            Log.Add(line);
            if (Log.Count > VisibleLines) Log.RemoveAt(0);
        });
        foreach (var line in _attached.Lines.TakeLast(VisibleLines)) Log.Add(line);
    }

    private void RefreshState()
    {
        if (Shell.Server is not { } server) return;
        (Running, Ready) = (server.IsRunning, server.IsReady);
        State = !Running ? "Aus" : Ready ? "Läuft" : "Startet …";
        Findings.Clear();
        foreach (var finding in LogAnalyzer.Analyze(server.Lines)) Findings.Add(finding);
    }

    /// <summary>Bevorzugt die ZeroTier-Adresse, sonst die im Heimnetz.</summary>
    private static string DetectAddress()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(card => card.OperationalStatus == OperationalStatus.Up && card.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(card => card.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => (Vpn: (card.Name + card.Description).Contains("zerotier", StringComparison.OrdinalIgnoreCase) || card.Name.StartsWith("zt"), Address: a.Address.ToString(), Gateway: card.GetIPProperties().GatewayAddresses.Count > 0)));
        return addresses.OrderByDescending(a => a.Vpn).ThenByDescending(a => a.Gateway).Select(a => a.Address).FirstOrDefault() ?? "";
    }
}
