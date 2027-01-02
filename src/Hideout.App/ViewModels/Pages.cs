using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App.ViewModels;

public sealed partial class PlayerStep(string title) : ObservableObject
{
    public string Title { get; } = title;
    [ObservableProperty] public partial string Detail { get; set; } = "";
    [ObservableProperty] public partial bool Done { get; set; }
}

/// <summary>Für Mitspieler: Code einfügen, ein Knopf erledigt den Rest.</summary>
public sealed partial class PlayerViewModel : PageViewModel
{
    private readonly PlayerStep _invite = new("Einladung"), _network = new("Netzwerk"), _system = new("System"), _game = new("Escape from Tarkov"), _spt = new("SPT"), _mods = new("Mods");
    private SyncPlan? _plan;
    /// <summary>Gleiche SPT-Version wie der Server, aber eine ältere Ausgabe. Ein Fehlversuch sperrt das Spielen nicht.</summary>
    private bool _outdated, _refreshed;

    public PlayerViewModel(ShellViewModel shell) : base(shell, "Spielen", Icons.Play)
    {
        Steps = shell.IsHost ? [_game, _spt, _mods] : [_invite, _network, _system, _game, _spt, _mods];
        Folder = shell.Settings.TargetFolder ?? shell.Settings.PlayerRoot ?? SptInstaller.SuggestTarget();
        UseMarker = shell.Settings.UseClientMarker;
        Login = new ProfileLoginViewModel(shell, Connect);
    }

    public ProfileLoginViewModel Login { get; }

    public IReadOnlyList<PlayerStep> Steps { get; }
    public bool CanForget => !Shell.IsHost && HasInvite;
    [ObservableProperty] public partial string Code { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanForget))] public partial bool HasInvite { get; set; }
    [ObservableProperty] public partial string Folder { get; set; }
    // Der erste Wert ist nur der Vorschlag, gemerkt wird erst eine Änderung
    partial void OnFolderChanged(string oldValue, string newValue) { if (oldValue is not null) Shell.RememberTarget(newValue); }
    [ObservableProperty] public partial bool NeedsFolder { get; set; }
    [ObservableProperty] public partial string ActionText { get; set; } = "Einrichten";
    [ObservableProperty] public partial bool CanAct { get; set; }
    [ObservableProperty] public partial string Headline { get; set; } = "";
    [ObservableProperty] public partial string RoundText { get; set; } = "";
    [ObservableProperty] public partial string? ForeignText { get; set; }
    /// <summary>Nur unter Windows: Die Client-Prüfung läuft über die Registry.</summary>
    public bool ShowMarker => OperatingSystem.IsWindows();
    [ObservableProperty] public partial bool UseMarker { get; set; }
    [ObservableProperty] public partial string MarkerText { get; set; } = "";

    public override async Task Load()
    {
        if (Shell.Settings.TargetFolder is { } target) Folder = target;
        HasInvite = Shell.IsHost || Shell.Settings.Invite is not null;
        var install = Shell.PlayerInstall ?? Shell.HostInstall;
        var game = GameLocator.Find(Shell.Settings.GamePath);
        var marker = ShowMarker && install is not null ? ClientMarker.Inspect(install.Root) : null;
        MarkerText = marker switch
        {
            { Kind: ClientMarkerKind.Marker } => $"Marker aktiv: {marker.InstallLocation}. Das Original-EFT ist nicht nötig.",
            { Kind: ClientMarkerKind.Official } => $"Offizieller Client registriert: {marker.InstallLocation}.",
            { Kind: ClientMarkerKind.Danger } => $"Gefährlich: Eintrag zeigt in den SPT-Ordner ({marker.InstallLocation}). Bitte Marker entfernen.",
            { Kind: ClientMarkerKind.Incomplete } => $"Unvollständig, fehlt: {string.Join(", ", marker.MissingFiles)}.",
            _ => "Kein Marker. Wird er aktiviert, genügt ein Platzhalter für die Launcher-Prüfung – das Original-EFT muss dann nicht installiert sein.",
        };
        Set(_invite, HasInvite, HasInvite && !Shell.IsHost ? $"{Invite.Decode(Shell.Settings.Invite).Name} · {new Uri(Invite.Decode(Shell.Settings.Invite).Url).Host}" : "Code vom Host einfügen");
        var needed = Shell.IsHost || !HasInvite ? null : Invite.Decode(Shell.Settings.Invite);
        var joined = needed?.Network is { } id ? ZeroTier.Find(id, new Uri(needed.Url).Host) : null;
        Set(_network, needed is not null && (needed.Network is null || joined is { Address: not null }), needed is null ? "Steht im Einladungscode" : needed.Network is null ? "Der Code enthält kein ZeroTier-Netzwerk" 
            : joined is { Address: { } address } ? $"ZeroTier verbunden · {address}" : joined is not null ? $"Wartet auf Freigabe durch den Host. Deine Geräte-ID: {ZeroTier.DeviceId() ?? "unter „Netzwerk“"}" : "ZeroTier wird automatisch eingerichtet");
        // Ein aktiver Marker genügt für den Launcher-Start, auch ohne lokales EFT
        Set(_game, game is not null || marker is { Kind: ClientMarkerKind.Marker or ClientMarkerKind.Official },
            game is not null ? $"{game.Version} · {game.Source}"
            : marker is { Kind: ClientMarkerKind.Marker } ? "Kein lokales EFT – Client-Marker aktiv"
            : marker is { Kind: ClientMarkerKind.Official } ? "Kein lokales EFT gefunden – registrierter Client vorhanden"
            : "Nicht gefunden. Beim Einrichten öffnet sich der BSG-Launcher oder Steam. Liegt es woanders, unter „System“ den Ordner wählen.");
        Set(_spt, install is { HasGame: true, HasServer: true }, install?.Version() is { } version ? $"SPT {version.Spt} · {install.Root}" : "Wird automatisch installiert");
        var missing = (await SystemSetup.Check(false, Shell.Settings.Port, Shell.Settings)).Where(check => check is { Ok: false, Required: true } && check.Id != "eft").ToList();
        Set(_system, missing.Count == 0, missing.Count == 0 ? "Alles vorhanden" : "Fehlt: " + string.Join(", ", missing.Select(check => check.Title)));
        NeedsFolder = !_spt.Done;
        if (!_spt.Done && HasInvite)
        {
            try
            {
                var (release, reason) = await Wanted();
                Set(_spt, false, $"SPT {release.FullVersion} wird installiert ({reason})");
                if (game is not null && await PatchProblem(game, release) is { } problem) Set(_game, false, problem);
            }
            catch (HideoutException ex) { Set(_spt, false, ex.Message); }
        }

        _plan = null;
        Outdated(install, null);
        (RoundText, ForeignText) = ("", null);
        if (_spt.Done && HasInvite) await CheckServer(install!);
        else { Set(_mods, false, "Folgt nach der Installation"); Login.Hide(); }
        UpdateAction();
    }

    /// <summary>Sagt vor dem langen Download, ob sich dieses EFT überhaupt auf den nötigen Stand bringen lässt.</summary>
    private static async Task<string?> PatchProblem(GameInstall game, SptRelease release)
    {
        try
        {
            ReleaseService.Route(await ReleaseService.Patches(), game.Build, release.Build);
            return null;
        }
        catch (OutdatedGameException) { return $"Build {game.Build} ist zu alt und wird beim Einrichten über {(GameUpdater.IsSteam(game.Path) ? "Steam" : "den BSG-Launcher")} aktualisiert"; }
        catch (HideoutException ex) { return ex.Message; }
    }

    private async Task CheckServer(SptInstall install)
    {
        try
        {
            using var client = Connect();
            var status = await client.Status();
            if (install.Version() is { } mine && !SptInstaller.SameLine(mine.Spt, status.SptVersion)) { Set(_spt, false, $"Du hast SPT {mine.Spt}, der Server {status.SptVersion}. Bitte in einen neuen Ordner installieren."); NeedsFolder = true; }
            Outdated(install, status);
            _plan = await new SyncClient(install, client).Plan();
            Set(_mods, _plan.UpToDate, _plan.UpToDate ? $"{_plan.Manifest.Files.Count} Dateien aktuell" : $"{_plan.Download.Count} neu ({Text.Size(_plan.Bytes)}), {_plan.Delete.Count} entfernen");
            ForeignText = _plan.Foreign.Count == 0 ? null : "Nicht vom Server: " + string.Join(", ", _plan.Foreign.Select(Path.GetFileName)) + ". Damit kann der Beitritt scheitern.";
            await Login.Load(client);
            var round = status.Round;
            RoundText = $"{(round.Settings.Ranked ? "Gewertete Runde" : "Runde ohne Wertung")} · {round.Settings.Mode switch { TeamMode.FreeForAll => "alle gegen alle", TeamMode.Teams => $"{round.Settings.TeamSize}er-Teams", _ => "ein Team" }} · Scavs {round.Settings.ScavMode switch { TeamMode.FreeForAll => "jeder für sich", TeamMode.Teams => $"in {round.Settings.ScavTeamSize}er-Teams", _ => "zusammen" }} · {(round.Settings.RandomMap ? "Karte: " + Maps.Display(round.NextMap) : "freie Kartenwahl")} · {status.PlayersOnline} online";
        }
        catch (HideoutException ex) { Set(_mods, false, ex.Message); Login.Hide(); }
    }

    private void Outdated(SptInstall? install, ServerStatus? status)
    {
        _outdated = _spt.Done && install is not null && SptBuild.IsOutdated(install, status?.SptVersion, SptBuild.Read(status?.SptBuild));
        if (_outdated) _spt.Detail = $"SPT {install!.Version()?.Spt}{(SptBuild.Of(install) is { } build ? $" vom {SptBuild.Date(build)}" : "")} ist eine ältere Ausgabe, {(Shell.IsHost ? "die neue gibt es unter „Updates“" : _refreshed ? "die neue ließ sich nicht laden" : "die neue kommt beim Spielen mit (rund 700 MB)")}";
    }

    private HideoutClient Connect() => Shell.IsHost
        ? HideoutClient.Local(Shell.HostInstall ?? throw new HideoutException("Bitte zuerst den Server installieren"), Shell.Settings.Port) ?? throw new HideoutException("Bitte zuerst den Server starten")
        : HideoutClient.From(Invite.Decode(Shell.Settings.Invite));

    private static void Set(PlayerStep step, bool done, string detail) => (step.Done, step.Detail) = (done, detail);

    private void UpdateAction()
    {
        var ready = Steps.All(step => step.Done);
        var online = Online = _plan is not null;
        // Ein fehlendes oder altes EFT sperrt nichts, das Einrichten kümmert sich darum
        var network = Shell.IsHost || _network.Done;
        CanAct = HasInvite && (!network || !_spt.Done || _game.Done && online);
        ActionText = !_spt.Done ? "Alles einrichten" : !network ? "Netzwerk verbinden" : !online ? "Server offline" : ready && !(_outdated && !_refreshed && !Shell.IsHost) ? "Spielen" : "Aktualisieren und spielen";
        Headline = !HasInvite ? "Einladungscode einfügen" : !_spt.Done ? "Bereit zum Einrichten" : !network ? "Noch nicht im Netzwerk" : !_game.Done ? "Dein EFT wurde nicht gefunden" : !online ? "Der Server ist gerade nicht erreichbar" : ready ? "Alles bereit" : "Es gibt Neues vom Server";
    }

    partial void OnUseMarkerChanged(bool value) => Shell.Update(settings => settings with { UseClientMarker = value });

    /// <summary>Planungskarte für den zweiten Bildschirm, liegt beim Server.</summary>
    [RelayCommand] private void OpenMap() => Shell.Desktop.Open((Shell.IsHost ? $"https://127.0.0.1:{Shell.Settings.Port}" : Invite.Decode(Shell.Settings.Invite).Url.TrimEnd('/')) + "/hideout/map");
    [ObservableProperty] public partial bool Online { get; set; }

    [RelayCommand] private async Task InstallMarker()
    {
        await Shell.Run("Client-Marker anlegen", async (progress, token) => await ClientMarker.Apply(
            (Shell.PlayerInstall ?? Shell.HostInstall ?? throw new HideoutException("Bitte zuerst eine SPT-Installation einrichten")).Root, Shell.Settings, progress, token));
        await Shell.Guard(Load);
    }

    [RelayCommand] private async Task RemoveMarker()
    {
        await Shell.Run("Client-Marker entfernen", async (progress, token) => await ClientMarker.Remove(
            (Shell.PlayerInstall ?? Shell.HostInstall ?? throw new HideoutException("Bitte zuerst eine SPT-Installation einrichten")).Root, Shell.Settings, progress, token));
        await Shell.Guard(Load);
    }

    [RelayCommand] private Task AcceptInvite() => Shell.Guard(async () =>
    {
        var invite = Invite.Decode(Code);
        Shell.Update(settings => settings with { Invite = invite.Encode() });
        Code = "";
        await Load();
    });
    [RelayCommand] private void ForgetInvite() { Shell.Update(settings => settings with { Invite = null }); _ = Shell.Guard(Load); }
    [RelayCommand] private async Task Browse() { if (await Shell.Desktop.PickFolder("Leeren Ordner für SPT wählen") is { } folder) Folder = folder; }
    [RelayCommand] private Task Refresh() => Shell.Guard(Load);

    [RelayCommand] private async Task Act()
    {
        if (!Shell.IsHost && !_network.Done && Shell.Settings.Invite is { } code)
        {
            // Zuerst das Netzwerk, erst damit verrät der Server seine SPT-Version
            var invite = Invite.Decode(code);
            var joined = await Shell.Run("ZeroTier verbinden", (progress, token) => ZeroTier.Ensure(invite.Network!, new Uri(invite.Url).Host, progress, token));
            await Shell.Guard(Load);
            if (!joined) return;
        }
        if (!_spt.Done)
        {
            if (!await Shell.Run("Einrichten", Setup)) { await Shell.Guard(Load); return; }
            await Load();
            if (_plan is null) return;
        }
        string? refreshProblem = null;
        // Beim Host läuft an dieser Stelle der Server, er aktualisiert unter „Updates“
        if (_outdated && !_refreshed && !Shell.IsHost && Shell.PlayerInstall is { } old)
        {
            if (!await Shell.Run("SPT aktualisieren", async (progress, token) => refreshProblem = await SptBuild.Refresh(old, progress, token))) return;
            _refreshed = true;
        }
        await Shell.Run("Spiel starten", async (progress, token) =>
        {
            var install = Shell.PlayerInstall!;
            string? settingsProblem = null;
            using var client = Connect();
            var sync = new SyncClient(install, client);
            await sync.Apply(await sync.Plan(token), progress, token);
            // Der Server lässt ein geschütztes Profil nur von angemeldeten PCs starten
            var lost = await Login.SignIn(client);
            if (lost.Count > 0) throw new HideoutException($"Für {string.Join(", ", lost)} gilt ein neues Kennwort. Bitte unter „Dein Profil“ anmelden.");
            // Vor dem Launcher-Start: Die Client-Prüfung darf nicht an einem fehlenden Original scheitern
            if (Shell.Settings.UseClientMarker) await ClientMarker.Apply(install.Root, Shell.Settings, progress, token);
            // Gemerkte Spieleinstellungen dürfen den Start nie verhindern
            try { new GameSettings(install).ApplyWaiting(); }
            catch (Exception ex) when (ex is HideoutException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { settingsProblem = ex.Message; }
            var address = new Uri(client.Url).Authority;
            LauncherConfig.SetServer(install, Shell.IsHost ? "Mein Server" : Invite.Decode(Shell.Settings.Invite).Name, address, OperatingSystem.IsLinux());
            Process.Start(new ProcessStartInfo(install.LauncherExe) { WorkingDirectory = install.Runtime, UseShellExecute = false });
            Shell.Show("Der SPT-Launcher öffnet sich. Dort dein Profil wählen und „Start Game“ klicken." + (settingsProblem is null ? "" : $" Spieleinstellungen nicht eingetragen: {settingsProblem}") + (refreshProblem is null ? "" : $" Die neue SPT-Ausgabe ließ sich nicht laden: {refreshProblem}"));
        });
        await Shell.Guard(Load);
    }

    /// <summary>Der Server gibt die Version vor. Ist er aus, gilt die Host-Installation, dann die Auswahl des Hosts, sonst die empfohlene.</summary>
    private async Task<(SptRelease Release, string Reason)> Wanted(CancellationToken token = default)
    {
        string? version = null;
        var reason = "";
        try { using var client = Connect(); (version, reason) = ((await client.Status(token)).SptVersion, "wie der Server"); } catch (HideoutException) { }
        if (version is null && Shell.HostInstall?.Version() is { } host) (version, reason) = (host.Spt, "wie dein Server");
        if (version is null && Shell.IsHost && Shell.Settings.ChosenSpt is { } chosen) (version, reason) = (chosen, "unter „Server“ gewählt");
        if (version is null) reason = Shell.IsHost ? "empfohlen, änderbar unter „Server“" : "Server offline, daher die empfohlene Version";
        return (SptVersions.Pick(await SptVersions.Choices(token), version).Release, reason);
    }

    private async Task Setup(IProgress<StepProgress> progress, CancellationToken token)
    {
        Shell.RememberTarget(Folder);
        await SystemSetup.FixMissing(false, true, Shell.Settings.Port, Shell.Settings, progress, token);
        var (release, _) = await Wanted(token);
        // Platz und Ordner vorher prüfen, das EFT-Update kann Stunden dauern
        SptInstaller.CheckTarget(new InstallRequest(Folder, release, GameLocator.Find(Shell.Settings.GamePath)), withGame: true);
        var game = await GameUpdater.Ensure(Shell.Settings.GamePath, release.Build, progress, token);
        await SptInstaller.Install(new InstallRequest(Folder, release, game), progress, token);
        Shell.Update(settings => settings with { PlayerRoot = Folder, TargetFolder = null, ChosenSpt = null, TargetSpt = release.FullVersion });
        if (Shell.Settings.UseClientMarker) await ClientMarker.Apply(Folder, Shell.Settings, progress, token);
    }
}

public sealed record AddonOffer(AddonState State)
{
    public string Name => State.Addon.Name.Trim();
    public string? Teaser => State.Addon.Teaser;
    public bool ForFika => State.Addon.ForFika;
    public string Info => $"Addon · {State.Fit!.Version}";
}

public sealed partial class ModRow(InstalledMod mod, string? update, List<AddonOffer> offers, string? page = null, ForgeVersion? next = null) : ObservableObject
{
    public string? Page { get; } = page;
    public bool HasPage => Page?.StartsWith("https://") == true;
    /// <summary>Die Version hinter dem Update-Knopf, bei Addons null.</summary>
    public ForgeVersion? Next { get; } = next;
    // Manche Mods haben Dutzende Addons. Offen liegen nur die für Fika, denn die braucht hier jeder.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Offers), nameof(MoreText))] public partial bool ShowAll { get; set; }
    public List<AddonOffer> Offers => offers.Where(offer => ShowAll || offer.ForFika).ToList();
    public bool HasMore => offers.Exists(offer => !offer.ForFika);
    public string MoreText => ShowAll ? "Weniger" : offers.Count(offer => !offer.ForFika) is var count && count == 1 ? "1 Addon" : $"{count} Addons";
    [RelayCommand] private void ToggleAddons() => ShowAll = !ShowAll;
    public Avalonia.Thickness Indent => new(Mod.AddonId is null ? 0 : 28, 0, 0, 0);
    public InstalledMod Mod { get; } = mod;
    public string? Update { get; } = update;
    public bool CanArchive => Mod.ForgeId is not null || Mod.AddonId is not null;
    public bool HasUpdate => Update is not null;
    public string Info => $"{(Mod.AddonId is null ? "" : "Addon · ")}{Mod.Version} · {(Mod.HasServer && Mod.HasClient ? "Server + Client" : Mod.HasServer ? "Server" : "Client")}{(Mod.ForgeId is null && Mod.AddonId is null ? " · von Hand" : "")}{(Mod is { Enabled: false, AutoOff: true } ? " · automatisch aus" : "")}";
    public string ToggleText => Mod.Enabled ? "Deaktivieren" : "Aktivieren";
    public double Opacity => Mod.Enabled ? 1 : 0.5;
}

public sealed record SearchRow(ForgeMod Mod, bool Installed)
{
    public string Info => $"{Mod.Owner?.Name} · {Mod.Latest?.Version} · {Mod.Downloads:N0} Downloads";
    public bool CanInstall => !Installed;
}

public sealed partial class ModsViewModel(ShellViewModel shell) : PageViewModel(shell, "Mods", Icons.Mods)
{
    public ObservableCollection<ModRow> Installed { get; } = [];
    public ObservableCollection<SearchRow> Results { get; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string? Unmanaged { get; set; }
    [ObservableProperty] public partial OwnMod? Own { get; set; }
    /// <summary>Updates und Addons sind abgefragt.</summary>
    [ObservableProperty] public partial bool Checked { get; set; }
    [ObservableProperty] public partial bool HasUpdates { get; set; }
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial string Spt { get; set; } = "";
    [ObservableProperty] public partial string? SearchState { get; set; }

    private ModManager Manager => new(Shell.HostInstall ?? throw new HideoutException("Bitte zuerst den Server installieren"));

    public override async Task Load()
    {
        Available = Shell.HostInstall is { HasServer: true };
        if (!Available) return;
        Spt = Shell.HostInstall!.Version()?.Spt ?? Shell.Settings.TargetSpt;
        Refresh([], []);
        Own = OwnMod.Read(Shell, Shell.HostInstall, (await new RoundControl(Shell.HostInstall, Shell.Settings.Port).Load()).Settings);
        await Search();
        // Vor den Updates: Die Knöpfe sollen auch da sein, wenn deren Abfrage scheitert
        _pages = await Forge.Pages(Manager.List().Select(mod => mod.ForgeId).OfType<int>().ToList());
        Refresh([], []);
        var updates = await Manager.Updates(Spt);
        Refresh(updates, []);
        Refresh(updates, await Manager.Addons());
        Checked = true;
    }

    internal static string UpdateText(string version, bool hotfix) => hotfix ? "Hotfix laden" : $"Auf {version}";

    private Dictionary<int, string?> _pages = [];

    private void Refresh(List<ForgeUpdate> updates, List<AddonState> addons)
    {
        Installed.Clear();
        var mods = Manager.List();
        foreach (var mod in mods.Where(mod => mod.ParentId is null))
        {
            var next = updates.Find(update => update.Current.ModId == mod.ForgeId);
            Installed.Add(new ModRow(mod, next is null ? null : UpdateText(next.Recommended.Version, next.Hotfix), addons.Where(state => state.CanInstall && mod.Enabled && state.Parent.Key == mod.Key).Select(state => new AddonOffer(state)).ToList(), _pages.GetValueOrDefault(mod.ForgeId ?? 0), next?.Recommended));
            if (mod.ForgeId is { } id) foreach (var addon in mods.Where(other => other.ParentId == id)) Installed.Add(new ModRow(addon, addons.Find(state => state.Addon.Id == addon.AddonId && state.HasUpdate) is { } later ? UpdateText(later.Fit!.Version, later.Hotfix) : null, [], addons.Find(state => state.Addon.Id == addon.AddonId)?.Addon.DetailUrl));
        }
        HasUpdates = Installed.Any(row => row.HasUpdate);
        Unmanaged = Manager.Unmanaged() is { Count: > 0 } names ? "Von Hand kopiert, ohne Updates: " + string.Join(", ", names) : null;
    }

    [RelayCommand] private Task Search() => Shell.Guard(async () =>
    {
        SearchState = "Mods werden geladen …";
        List<ForgeMod> found;
        try { found = await Forge.Search(Query, Spt); }
        catch { SearchState = null; throw; }
        SearchState = Forge.Notice is { } notice ? notice + " Hier steht, was darin liegt." : found.Count == 0 ? $"Nichts gefunden, das es schon für SPT {Spt} gibt" : null;
        var known = Manager.List().Select(mod => mod.ForgeId).ToHashSet();
        Results.Clear();
        foreach (var mod in found) Results.Add(new SearchRow(mod, known.Contains(mod.Id)));
    });

    [RelayCommand] private Task Install(SearchRow row) => Change($"{row.Mod.Name} installieren", async (progress, token) =>
    {
        var result = await Manager.InstallFromForge(row.Mod.Id, Spt, progress, token);
        var fika = (await Manager.Addons(token)).Find(state => state is { CanInstall: true, Addon.ForFika: true } && state.Parent.Key == result.Mod.Key);
        Report(fika is null ? result : result with { Notes = [.. result.Notes, $"Für Fika gibt es dazu das Addon „{fika.Addon.Name.Trim()}“, du findest es oben unter der Mod"] });
    });
    [RelayCommand] private Task InstallAddon(AddonOffer offer) => Change($"{offer.Name} installieren", async (progress, token) => Report(await Manager.InstallAddon(offer.State.Addon.Id, progress, token)));
    [RelayCommand] private Task Upgrade(ModRow row) => Change($"{row.Mod.Name} aktualisieren", async (progress, token) => Report(row.Mod.AddonId is { } addon ? await Manager.InstallAddon(addon, progress, token) : await Manager.InstallFromForge(row.Mod.ForgeId!.Value, Spt, progress, token, wanted: row.Next)));
    [RelayCommand] private Task UpgradeAll() => Change("Alle Mods aktualisieren", async (progress, token) =>
    {
        await HostViewModel.Backups(Shell).Create("Mod-Update", token);
        if (await Manager.UpdateAll(Spt, progress, token) is { Count: > 0 } notes) Shell.Show(string.Join(". ", notes));
    });
    [RelayCommand] private async Task Toggle(ModRow row)
    {
        if (row.Mod.Enabled && await NeededBy(row.Mod, true) is { } warning && !await Shell.Desktop.Confirm("Mod deaktivieren", $"{row.Mod.Name} deaktivieren? {warning}", "Deaktivieren")) return;
        await Change("Mod umschalten", (_, _) => { Manager.SetEnabled(row.Mod.Key, !row.Mod.Enabled); return Task.CompletedTask; });
    }

    /// <summary>Warnung, wenn andere Mods diese brauchen, sonst null.</summary>
    private async Task<string?> NeededBy(InstalledMod mod, bool onlyEnabled)
    {
        try
        {
            var names = (await Manager.Dependents(mod, Spt)).Where(other => other.Enabled || !onlyEnabled).Select(other => other.Name).ToList();
            return names.Count == 0 ? null : $"Ohne sie funktioniert nicht mehr: {string.Join(", ", names)}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return "Ob andere Mods sie brauchen, ließ sich ohne Verbindung zur Mod-Seite nicht prüfen."; }
    }

    [RelayCommand] private async Task Remove(ModRow row)
    {
        var addons = Manager.List().Where(mod => row.Mod.ForgeId is { } id && mod.ParentId == id).Select(mod => mod.Name).ToList();
        var text = $"{row.Mod.Name} samt seinen Dateien vom Server entfernen? Deine Mitspieler verlieren sie beim nächsten Abgleich ebenfalls."
            + (addons.Count > 0 ? $" Auch weg sind die Addons: {string.Join(", ", addons)}." : "") + (await NeededBy(row.Mod, false) is { } warning ? "\n\n" + warning : "");
        if (await Shell.Desktop.Confirm("Mod entfernen", text, "Entfernen"))
            await Change("Mod entfernen", (_, _) => { Manager.Remove(row.Mod.Key); return Task.CompletedTask; });
    }
    [RelayCommand] private async Task MoveToArchive(ModRow row)
    {
        if (ModArchive.Current is not { } archive) { Shell.Show("Bitte zuerst unter „Mod-Archiv“ einen Ordner wählen", true); return; }
        var addons = Manager.List().Where(mod => row.Mod.ForgeId is { } id && mod.ParentId == id).Select(mod => mod.Name).ToList();
        var text = $"{row.Mod.Name} {row.Mod.Version}{(addons.Count > 0 ? $" samt {string.Join(", ", addons)}" : "")} ins Archiv legen und vom Server entfernen? Deine Mitspieler verlieren sie beim nächsten Abgleich ebenfalls. Zurückholen kannst du sie unter „Mod-Archiv“, deine Einstellungen kommen dann mit."
            + (await NeededBy(row.Mod, false) is { } warning ? "\n\n" + warning : "");
        if (await Shell.Desktop.Confirm("Ins Archiv verschieben", text, "Verschieben"))
            await Change($"{row.Mod.Name} archivieren", (progress, token) => Manager.MoveToArchive(row.Mod.Key, archive, progress, token));
    }
    [RelayCommand] private async Task AddLocal()
    {
        var files = await Shell.Desktop.PickArchives();
        if (files.Count > 0) await Change("Mods hinzufügen", async (_, token) => { foreach (var file in files) Report(await Manager.InstallLocal(file, token)); });
    }
    [RelayCommand] private void OpenPage(string? url) { if (url is not null && url.StartsWith("https://")) Shell.Desktop.Open(url); }

    private void Report(ModInstallResult result)
    {
        List<string> lines = [.. result.Notes];
        if (result.KeptConfigs.Count > 0) lines.Add($"{result.Mod.Name}: Deine Einstellungen in {string.Join(", ", result.KeptConfigs.Select(Path.GetFileName))} bleiben erhalten");
        if (lines.Count > 0) Shell.Show(string.Join(". ", lines));
    }

    private async Task Change(string label, Func<IProgress<StepProgress>, CancellationToken, Task> action)
    {
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden, laufende Mods sind gesperrt", true); return; }
        if (await Shell.Run(label, action) && Shell.Message is null) Shell.Show("Erledigt. Mitspieler bekommen die Änderung beim nächsten Start.");
        await Shell.Guard(Load);
    }
}

public sealed record ReadinessRow(ReadinessItem Item, ReadinessViewModel Owner)
{
    public string State => Item.State switch { ReadyState.Ready => "Bereit", ReadyState.Alternative => "Ersatz", ReadyState.Missing => "Fehlt", _ => "Nicht nötig" };
    public string Color => Item.State switch { ReadyState.Ready => "#8FAE5A", ReadyState.Alternative => "#D0A24C", ReadyState.Missing => "#D0604A", _ => "#77756A" };
    public string Old => string.Join(" · ", new[] { Item.Mod.Old is null ? null : $"3.9.8: {Item.Mod.Old}", Item.Mod.Hint is null ? null : $"bei euch: {Item.Mod.Hint}" }.OfType<string>());
    public bool HasOld => Old.Length > 0;
    public bool CanInstall { get; init; }
    public bool Installed { get; init; }
    public string? Update { get; init; }
    public ForgeVersion? Next { get; init; }
    public bool HasUpdate => Update is not null;
    public bool UpToDate => Installed && !HasUpdate;
    public bool HasPage => Item.Url?.StartsWith("https://") == true;
    public bool CanEdit => !Item.Mod.Required;
    public string OptionalText => Item.Mod.Optional ? "Zählt wieder mit" : "Zählt nicht mit";
}

public sealed partial class ReadinessViewModel(ShellViewModel shell) : PageViewModel(shell, "Mod-Ampel", Icons.Check)
{
    public ObservableCollection<ReadinessRow> Rows { get; } = [];
    public ObservableCollection<VersionOption> Versions { get; } = [];
    private string? _listedFor;
    [ObservableProperty] public partial VersionOption? Selected { get; set; }
    private string? Own => Shell.HostInstall is { HasServer: true } install ? install.Version()?.Spt : null;
    [ObservableProperty] public partial string Verdict { get; set; } = "Wird geprüft …";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial bool CanInstallAll { get; set; }
    public ObservableCollection<ForgeMod> Found { get; } = [];
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial string? InstallHint { get; set; }
    [ObservableProperty] public partial bool IsCustom { get; set; }

    public override async Task Load()
    {
        var own = Own;
        // Nach Einrichtung oder Update stimmen Auswahl und Beschriftung nicht mehr
        if (Versions.Count == 0 || _listedFor != own)
        {
            var options = SptVersions.Options((await ReleaseService.Releases()).Select(release => release.FullVersion), own);
            Selected = null;
            Versions.Clear();
            foreach (var option in options) Versions.Add(option);
            _listedFor = own;
            // Löst über OnSelectedChanged die Prüfung aus
            Selected = options.Find(option => option.Version == (own ?? Shell.Settings.TargetSpt)) ?? options.FirstOrDefault();
        }
        else await Check();
    }

    partial void OnSelectedChanged(VersionOption? value) => _ = Shell.Guard(Check);
    [RelayCommand] private Task Refresh() => Shell.Guard(Check);

    private async Task Check()
    {
        if (Selected?.Version is not { } spt) return;
        var own = Own;
        var manager = own == spt ? new ModManager(Shell.HostInstall!) : null;
        var result = await ReadinessService.Check(spt, manager?.List().Select(mod => mod.ForgeId).OfType<int>().ToList());
        if (spt != Selected?.Version) return;
        InstallHint = own is null ? "Installieren geht, sobald der Server eingerichtet ist." : own != spt ? $"Installieren geht nur für deine Version, also SPT {own}." : null;
        IsCustom = !CatalogChanges.Load().IsEmpty;
        Fill(result, manager, []);
        (Verdict, Percent) = (result.Verdict, result.Percent);
        Summary = $"{result.Ready} bereit, {result.Alternative} als Ersatz, {result.Total - result.Ready - result.Alternative} fehlen von {result.Total} Mods";
        CanInstallAll = Rows.Any(row => row.CanInstall);
        if (manager is null) return;
        var updates = await manager.Updates(spt);
        if (spt == Selected?.Version && updates.Count > 0) Fill(result, manager, updates);
    }

    private void Fill(Readiness result, ModManager? manager, List<ForgeUpdate> updates)
    {
        var installed = manager?.List().Select(mod => mod.ForgeId).ToHashSet();
        Rows.Clear();
        foreach (var item in result.Items.OrderBy(item => item.State))
        {
            var has = item.InstallId is { } id && installed?.Contains(id) == true;
            var update = has ? updates.Find(update => update.Current.ModId == item.InstallId) : null;
            Rows.Add(new ReadinessRow(item, this) { CanInstall = installed is not null && item.InstallId is not null && !has, Installed = has, Update = update is null ? null : ModsViewModel.UpdateText(update.Recommended.Version, update.Hotfix), Next = update?.Recommended });
        }
    }

    [RelayCommand] private void Details(ReadinessRow row) { if (row.HasPage) Shell.Desktop.Open(row.Item.Url!); }
    [RelayCommand] private Task Install(ReadinessRow row) => InstallMods([row.Item.InstallId!.Value], $"{row.Item.InstallName} installieren");
    [RelayCommand] private Task Upgrade(ReadinessRow row) => InstallMods([row.Item.InstallId!.Value], $"{row.Item.InstallName} aktualisieren", row.Next);
    [RelayCommand] private Task Search() => Shell.Guard(async () =>
    {
        // Ohne Versionsfilter: Auf der Liste sollen auch Mods stehen, auf die ihr noch wartet
        var found = await Forge.Search(Query, null);
        var known = Rows.Select(row => row.Item.Mod.ForgeId).ToHashSet();
        Found.Clear();
        foreach (var mod in found.Where(mod => !known.Contains(mod.Id)).Take(8)) Found.Add(mod);
        if (Found.Count == 0) Shell.Show("Nichts gefunden, das nicht schon auf der Liste steht");
    });
    [RelayCommand] private Task Add(ForgeMod mod) { Found.Remove(mod); return Edit(changes => changes.Add(mod)); }
    [RelayCommand] private Task Remove(ReadinessRow row) => Edit(changes => changes.Remove(row.Item.Mod));
    [RelayCommand] private Task ToggleOptional(ReadinessRow row) => Edit(changes => changes with { Optional = new(changes.Optional) { [row.Item.Mod.Name] = !row.Item.Mod.Optional } });
    [RelayCommand] private Task ResetList() => Edit(_ => new CatalogChanges());
    private Task Edit(Func<CatalogChanges, CatalogChanges> change) => Shell.Guard(() => { change(CatalogChanges.Load()).Save(); return Check(); });

    [RelayCommand] private Task InstallAll() => InstallMods(Rows.Where(row => row.CanInstall).Select(row => row.Item.InstallId!.Value).Distinct().ToList(), "Verfügbare Mods installieren");

    private async Task InstallMods(List<int> ids, string label, ForgeVersion? wanted = null)
    {
        if (Selected?.Version is not { } spt) return;
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden", true); return; }
        await Shell.Run(label, async (progress, token) => { foreach (var id in ids) await new ModManager(Shell.HostInstall!).InstallFromForge(id, spt, progress, token, wanted: wanted); });
        await Shell.Guard(Check);
    }
}

public sealed record BoardRow(PlayerStats Stats, RankingMode Mode)
{
    public string Place => Stats.Rank > 0 ? $"{Stats.Rank}" : "–";
    public string Value => Stats.Rating.Placed ? $"{Stats.Rating.Value:0}" : "–";
    public string ValueLabel => Stats.Rating.Placed ? Mode == RankingMode.Elo ? "Elo" : "Leistung"
        : Ratings.RaidsForPlace - Stats.Rating.Raids is var missing && missing == 1 ? "noch 1 Raid" : $"noch {missing} Raids";
    /// <summary>In beiden Wertungen steht die Mitte für „so gut wie die anderen“.</summary>
    public double Bar => !Stats.Rating.Placed ? 0 : Mode == RankingMode.Elo ? 100 * Ratings.Expected(Stats.Rating.Value, Ratings.EloStart) : Math.Min(100, Stats.Rating.Value / 2);
    private static string P(double? value) => value is { } v ? $"{v:P0}" : "–";
    public string Average => $"{Stats.PointsPerRaid:0.0}";
    public string Survival => P(Stats.SurvivalRate);
    public string Kd => $"{Stats.KillsPerDeath:0.0}";
    public string Detail => $"Scavs {Stats.ScavKills} · Elite {Stats.EliteKills} · KI-PMCs {Stats.PmcBotKills} · Spieler {Stats.HumanKills} · Bosse {Stats.BossKills}";
    public string Combat => $"Kopfschüsse {P(Stats.HeadshotRate)} · weitester Kill {Stats.LongestKill:0} m · Lieblingswaffe {Stats.FavouriteWeapon} · bester Raid {Stats.BestRaid} · Run Through {Stats.RunThroughs}";
    public string Team => $"Anteil an Teampunkten {P(Stats.CarryShare)} · Abstand zum Team {(Stats.AverageTeamDistance is { } d ? $"{d:0} m" : "–")} · zusammen unterwegs {P(Stats.TogetherShare)} · Teamkills {Stats.TeamKills} · vom Team erwischt {Stats.KilledByTeammate} · Erzfeind {Stats.Nemesis}";
}

public sealed record DuoRow(DuoStats Duo)
{
    public string Names => $"{Duo.PlayerA} + {Duo.PlayerB}";
    public string Info => $"{Duo.PointsPerRaid:0.0} Punkte je Raid · {Duo.Raids} Raids · beide überlebt {Duo.BothSurvivedRate:P0}{(Duo.TeamKills > 0 ? $" · {Duo.TeamKills} Teamkills" : "")}{(Duo.AverageDistance is { } d ? $" · Ø {d:0} m Abstand" : "")}";
}

public sealed record RaidRow(RaidRecord Raid)
{
    public string Title => $"{Raid.Started.LocalDateTime:dd.MM. HH:mm} · {Maps.Display(Raid.Map)} · {Raid.Mode switch { TeamMode.FreeForAll => "alle gegen alle", TeamMode.Teams => $"{Raid.TeamSize}er-Teams", _ => "ein Team" }}{Raid.Players.Count(player => player.AsScav) switch { 0 => "", var scavs when scavs == Raid.Players.Count => " · Scav-Raid", var scavs => $" · {scavs} als Scav" }}";
    public string Tag => Raid.Ranked ? "Gewertet" : Raid.UnrankedReason ?? "Ohne Wertung";
    public string Result => string.Join("   ", Raid.Players.OrderByDescending(p => Scorer.Points(p, Raid.Rules)).Select(p => $"{p.Name} {Scorer.Points(p, Raid.Rules)}"));
}

public sealed partial class LeaderboardViewModel(ShellViewModel shell) : PageViewModel(shell, "Rangliste", Icons.Trophy)
{
    private List<RaidRecord> _raids = [];
    private RankingMode _mode;
    public ObservableCollection<BoardRow> Board { get; } = [];
    public ObservableCollection<DuoRow> Duos { get; } = [];
    public ObservableCollection<RaidRow> Raids { get; } = [];
    [ObservableProperty] public partial bool IncludeUnranked { get; set; }
    [ObservableProperty] public partial bool Empty { get; set; } = true;
    [ObservableProperty] public partial string Explanation { get; set; } = "";

    public override async Task Load()
    {
        if (Shell.IsHost)
        {
            var control = Shell.HostInstall is { HasServer: true } install ? new RoundControl(install, Shell.Settings.Port) : null;
            _raids = control is null ? [] : await control.Raids();
            if (control is not null) _mode = (await control.Load()).Settings.Ranking;
        }
        else if (Shell.Settings.Invite is { } code)
        {
            using var client = HideoutClient.From(Invite.Decode(code));
            _raids = await client.Raids();
            _mode = (await client.Status()).Round.Settings.Ranking;
        }
        Build();
    }

    partial void OnIncludeUnrankedChanged(bool value) => Build();
    [RelayCommand] private Task Refresh() => Shell.Guard(Load);

    private void Build()
    {
        var board = Statistics.Leaderboard(_raids, !IncludeUnranked, _mode);
        Explanation = (_mode == RankingMode.Elo
            ? $"Elo: Jeder startet mit {Ratings.EloStart:0}. Wer besser abschneidet als erwartet, steigt, gegen Stärkere geht es schneller."
            : $"Leistung: deine Punkte im Vergleich zu den anderen im selben Raid, über die letzten {Ratings.Window} Raids. 100 ist genauso gut, 120 ist 20 % besser.")
            + $" Einen Platz gibt es ab {Ratings.RaidsForPlace} Raids. Raids allein oder als Scav zählen dafür nicht.";
        Board.Clear(); Duos.Clear(); Raids.Clear();
        foreach (var stats in board) Board.Add(new BoardRow(stats, _mode));
        foreach (var duo in Statistics.Duos(_raids, !IncludeUnranked).Take(10)) Duos.Add(new DuoRow(duo));
        foreach (var raid in _raids.Where(raid => raid.Ranked || IncludeUnranked).Take(30)) Raids.Add(new RaidRow(raid));
        Empty = Board.Count == 0;
    }
}

/// <summary>Ein Feld der Gruppentabelle.</summary>
public sealed partial class ShareCell(int value, Action changed) : ObservableObject
{
    [ObservableProperty] public partial string Text { get; set; } = value.ToString();
    partial void OnTextChanged(string value) => changed();
    public int? Value => string.IsNullOrWhiteSpace(Text) ? 0 : int.TryParse(Text, System.Globalization.NumberStyles.None, null, out var number) && number <= 100 ? number : null;
}

public sealed partial class ShareRow : ObservableObject
{
    public ShareRow(string title, int[] shares)
    {
        Title = title;
        Cells = shares.Select(share => new ShareCell(share, () => OnPropertyChanged(nameof(Sum)))).ToList();
    }
    public string Title { get; }
    public List<ShareCell> Cells { get; }
    public string Sum => Cells.Any(cell => cell.Value is null) ? "nur 0–100" : Cells.Sum(cell => cell.Value!.Value) is var sum && sum == 0 ? "Vorgabe" : $"{sum} %";
}

/// <summary>Punkte, Regeln und Servereinstellungen.</summary>
public sealed partial class RulesViewModel(ShellViewModel shell) : PageViewModel(shell, "Regeln", Icons.Rules)
{
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial decimal Scav { get; set; }
    [ObservableProperty] public partial decimal Elite { get; set; }
    [ObservableProperty] public partial decimal PmcBot { get; set; }
    [ObservableProperty] public partial decimal Human { get; set; }
    [ObservableProperty] public partial decimal Boss { get; set; }
    [ObservableProperty] public partial decimal Extract { get; set; }
    [ObservableProperty] public partial decimal RunThrough { get; set; }
    [ObservableProperty] public partial bool RankPerformance { get; set; }
    [ObservableProperty] public partial bool RankElo { get; set; }
    [ObservableProperty] public partial bool EnforceMap { get; set; }
    [ObservableProperty] public partial bool ScaleBots { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NamesInfo))] public partial string BotNames { get; set; } = "";
    [ObservableProperty] public partial bool OnlyOwnNames { get; set; }
    public string NamesInfo => BotNameSettings.Parse(BotNames).Count switch { 0 => "Keine eigenen Namen", 1 => "1 eigener Name", var count => $"{count} eigene Namen" };
    public ObservableCollection<ShareRow> Shares { get; } = [];
    public static IReadOnlyList<int> GroupSizes { get; } = Enumerable.Range(1, BotGroups.LargestGroup).ToList();
    private void ShowShares(int[][] shares)
    {
        Shares.Clear();
        foreach (var (row, index) in BotGroups.Clean(shares).Select((row, index) => (row, index))) Shares.Add(new ShareRow(index == 0 ? "Allein" : $"{index + 1}er-Team", row));
    }
    [ObservableProperty] public partial bool Dice { get; set; }
    [ObservableProperty] public partial decimal HomeBoss { get; set; }
    [ObservableProperty] public partial bool FreePmcs { get; set; }
    [ObservableProperty] public partial decimal MaxBots { get; set; }
    public ObservableCollection<ShareRow> Moods { get; } = [];
    public ObservableCollection<ShareRow> Counts { get; } = [];
    public ObservableCollection<ShareRow> Forms { get; } = [];
    public static IReadOnlyList<string> FormNames => RaidDice.FormNames;
    public static IReadOnlyList<string> MoodNames { get; } = ["ruhig", "normal", "voll", "eskaliert"];
    public static IReadOnlyList<int> CountNames { get; } = Enumerable.Range(0, DiceSettings.BossColumns).ToList();
    private void ShowDice(DiceSettings dice)
    {
        dice = DiceSettings.Clean(dice);
        (Dice, HomeBoss, MaxBots, FreePmcs) = (dice.Enabled, dice.HomeBoss, dice.MaxBots, dice.FreePmcs);
        Moods.Clear();
        Forms.Clear();
        Forms.Add(new ShareRow("KI-PMCs", dice.Skills));
        Counts.Clear();
        Moods.Add(new ShareRow("KI-PMCs", dice.Pmcs));
        Moods.Add(new ShareRow("Scavs", dice.Scavs));
        Counts.Add(new ShareRow("Bosse", dice.Bosses));
        Counts.Add(new ShareRow("Sondergruppen", dice.Groups));
    }
    [RelayCommand] private void ResetDice() => ShowDice(new DiceSettings { Enabled = Dice });
    [ObservableProperty] public partial bool Airdrops { get; set; }
    [ObservableProperty] public partial string? AirdropEffect { get; set; }
    [ObservableProperty] public partial bool Weather { get; set; }
    [ObservableProperty] public partial decimal ClosedExits { get; set; }
    [ObservableProperty] public partial decimal Looted { get; set; }
    [ObservableProperty] public partial decimal Blackout { get; set; }
    [ObservableProperty] public partial decimal Artillery { get; set; }
    [ObservableProperty] public partial decimal Zombies { get; set; }
    [ObservableProperty] public partial bool ZombieSpread { get; set; }
    public ObservableCollection<ShareRow> ZombieStages { get; } = [];
    public static IReadOnlyList<string> ZombieNames { get; } = ["Spuren", "Herd", "Ausbruch"];
    [ObservableProperty] public partial bool Clock { get; set; }
    [ObservableProperty] public partial decimal Fog { get; set; }
    [ObservableProperty] public partial string? WeatherEffect { get; set; }
    public ObservableCollection<ShareRow> Drops { get; } = [];
    public static IReadOnlyList<int> AirdropNames { get; } = Enumerable.Range(0, ConditionSettings.AirdropColumns).ToList();
    private void ShowConditions(ConditionSettings conditions)
    {
        conditions = ConditionSettings.Clean(conditions);
        (Airdrops, Weather, Fog, Clock) = (conditions.Airdrops, conditions.Weather, conditions.Fog, conditions.Time);
        (ClosedExits, Looted, Blackout, Artillery) = (conditions.ClosedExits, conditions.Looted, conditions.Blackout, conditions.Artillery);
        (Zombies, ZombieSpread) = (conditions.Zombies, conditions.ZombieSpread);
        ZombieStages.Clear();
        ZombieStages.Add(new ShareRow("Zombies", conditions.ZombieShares));
        Drops.Clear();
        Drops.Add(new ShareRow("Airdrops", conditions.AirdropShares));
    }
    [RelayCommand] private void ResetConditions() => ShowConditions(new ConditionSettings { Airdrops = Airdrops, Weather = Weather, Time = Clock });
    private static int[] Values(ShareRow row) => row.Cells.Select(cell => cell.Value!.Value).ToArray();
    [RelayCommand] private void ResetShares() => ShowShares(BotGroups.DefaultShares());
    [ObservableProperty] public partial bool TeamPlates { get; set; }
    [ObservableProperty] public partial bool CustomStash { get; set; }
    [ObservableProperty] public partial bool ZeroToHero { get; set; }
    [ObservableProperty] public partial bool QuestsOn { get; set; }
    [ObservableProperty] public partial decimal QuestWeapon { get; set; }
    [ObservableProperty] public partial decimal QuestLocation { get; set; }
    [ObservableProperty] public partial decimal QuestSpecial { get; set; }
    [ObservableProperty] public partial decimal QuestKills { get; set; }
    [ObservableProperty] public partial decimal QuestItems { get; set; }
    [ObservableProperty] public partial decimal QuestExperience { get; set; }
    [ObservableProperty] public partial string QuestDraw { get; set; } = "";
    private int _draw = 1;
    [RelayCommand] private async Task RedrawQuests()
    {
        if (!await Shell.Desktop.Confirm("Quests neu auslosen", "Alle Aufgaben werden neu gewürfelt, für alle Spieler. Begonnene und erledigte Quests bleiben, wie sie sind. Vorher werden deine Regeln gespeichert.", "Neu auslosen")) return;
        _draw++;
        await Save();
    }
    [ObservableProperty] public partial bool TradersOn { get; set; }
    [ObservableProperty] public partial decimal TraderSoldOut { get; set; }
    [ObservableProperty] public partial decimal TraderStockMin { get; set; }
    [ObservableProperty] public partial decimal TraderStockMax { get; set; }
    [ObservableProperty] public partial decimal TraderPrice { get; set; }
    [ObservableProperty] public partial decimal TraderPriceRare { get; set; }
    [ObservableProperty] public partial decimal TraderMinutesMin { get; set; }
    [ObservableProperty] public partial decimal TraderMinutesMax { get; set; }
    [ObservableProperty] public partial bool TraderProtect { get; set; }
    [ObservableProperty] public partial bool WeakFence { get; set; }
    [ObservableProperty] public partial string? TraderEffect { get; set; }
    [ObservableProperty] public partial string? FenceEffect { get; set; }
    private int _delivery = 1;
    private void ShowTraders(TraderDiceSettings traders)
    {
        (TradersOn, TraderSoldOut, TraderStockMin, TraderStockMax, TraderPrice, TraderPriceRare) = (traders.Enabled, traders.SoldOut, traders.StockMin, traders.StockMax, traders.Price, traders.PriceRare);
        (TraderMinutesMin, TraderMinutesMax, TraderProtect) = (traders.MinutesMin, traders.MinutesMax, traders.Protect);
    }
    [RelayCommand] private void ResetTraders() => ShowTraders(new TraderDiceSettings { Enabled = TradersOn });
    [RelayCommand] private async Task RestockTraders()
    {
        if (!await Shell.Desktop.Confirm("Neue Ware jetzt", "Alle Händler bekommen sofort neue Bestände und Preise, für alle Spieler. Auch die Kauflimits beginnen von vorn. Vorher werden deine Regeln gespeichert.", "Neue Ware")) return;
        _delivery++;
        await Save();
    }
    [ObservableProperty] public partial string? DiceEffect { get; set; }
    [ObservableProperty] public partial string? StashEffect { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StashTotal))] public partial decimal StashPerLevel { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StashTotal))] public partial decimal StashLevel { get; set; }
    public string StashTotal => $"Größter Stash: {StashGrowth.Largest(new RoundSettings { StashRows = [(int)Stash4], StashRowsPerLevel = (int)StashPerLevel, StashMaxLevel = (int)StashLevel })} Zeilen";
    /// <summary>Was diese Karte gerade überstimmt, null wenn sich niemand in die Quere kommt.</summary>
    private static string? Clash(Effect? effect) => effect switch
    {
        { State: EffectState.Conflict } => "Konflikt: " + effect.Note,
        { Overruled.Count: > 0 } => $"Gilt gerade und überstimmt: {string.Join(", ", effect.Overruled.Select(entry => $"{entry.Source} „{entry.What}“"))}",
        _ => null,
    };
    [RelayCommand] private void OpenEffects() => Shell.Open<EffectsViewModel>();
    [ObservableProperty] public partial decimal Stash1 { get; set; }
    [ObservableProperty] public partial decimal Stash2 { get; set; }
    [ObservableProperty] public partial decimal Stash3 { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StashTotal))] public partial decimal Stash4 { get; set; }
    [ObservableProperty] public partial bool FriendlyFire { get; set; }
    [ObservableProperty] public partial bool Transits { get; set; }
    [ObservableProperty] public partial bool SharedQuests { get; set; }
    [ObservableProperty] public partial bool ItemSending { get; set; }
    [ObservableProperty] public partial bool FreeCam { get; set; }
    [ObservableProperty] public partial bool AnyoneStarts { get; set; }
    [ObservableProperty] public partial bool Revive { get; set; }

    public override async Task Load()
    {
        Available = Shell.HostInstall is { HasServer: true };
        if (!Available) return;
        var settings = (await new RoundControl(Shell.HostInstall!, Shell.Settings.Port).Load()).Settings;
        var rules = settings.Rules;
        (Scav, Elite, PmcBot, Human, Boss, Extract, RunThrough) = (rules.Scav, rules.Elite, rules.PmcBot, rules.Human, rules.Boss, rules.Extract, rules.RunThrough);
        (EnforceMap, ScaleBots, TeamPlates, CustomStash, ZeroToHero) = (settings.EnforceMap, settings.ScaleBotGroups, settings.TeamOnlyNamePlates, settings.CustomStash, settings.ZeroToHeroOnly);
        (RankPerformance, RankElo) = (settings.Ranking != RankingMode.Elo, settings.Ranking == RankingMode.Elo);
        var names = BotNameSettings.Clean(settings.BotNames);
        (BotNames, OnlyOwnNames) = (string.Join("\n", names.Names), names.OnlyOwn);
        ShowShares(settings.BotGroupShares);
        ShowDice(settings.Dice);
        ShowConditions(settings.Conditions);
        var quests = QuestDiceSettings.Clean(settings.Quests);
        (QuestsOn, QuestWeapon, QuestLocation, QuestSpecial, QuestKills, QuestItems, QuestExperience) = (quests.Enabled, quests.Weapon, quests.Location, quests.Special, quests.AddKills, quests.Items, quests.Experience);
        (_draw, QuestDraw) = (quests.Draw, $"Auslosung Nr. {quests.Draw}");
        var traders = TraderDiceSettings.Clean(settings.Traders);
        ShowTraders(traders);
        (_delivery, WeakFence) = (traders.Draw, settings.WeakFence);
        var rows = settings.StashRows.Concat(new[] { 10, 20, 30, 40 }.Skip(settings.StashRows.Length)).ToArray();
        (Stash1, Stash2, Stash3, Stash4) = (rows[0], rows[1], rows[2], rows[3]);
        (StashPerLevel, StashLevel) = (settings.StashRowsPerLevel, settings.StashMaxLevel);
        var effects = await EffectsViewModel.Read(Shell);
        (AirdropEffect, WeatherEffect) = (Clash(effects["airdrops"]), Clash(effects["weather"]));
        (DiceEffect, StashEffect, TraderEffect, FenceEffect) = (Clash(effects["bosses"]), Clash(effects["stash"]), Clash(effects["stock"]), Clash(effects["fence"]));
        var fika = FikaConfigFile.Load(Shell.HostInstall!.FikaConfig);
        (FriendlyFire, Transits, SharedQuests, ItemSending, FreeCam, AnyoneStarts, Revive) = (fika.FriendlyFire, fika.Transits, fika.SharedQuests, fika.ItemSending, fika.FreeCam, fika.AnyoneCanStart, fika.Revive);
    }

    [RelayCommand] private Task Save() => Shell.Guard(async () =>
    {
        if (Shares.Any(row => row.Cells.Any(cell => cell.Value is null))) throw new HideoutException("Bei den KI-PMC-Gruppen sind nur ganze Zahlen von 0 bis 100 erlaubt");
        if (Moods.Concat(Forms).Concat(Counts).Concat(Drops).Concat(ZombieStages).Any(row => row.Cells.Any(cell => cell.Value is null))) throw new HideoutException("Beim Raid-Würfel sind nur ganze Zahlen von 0 bis 100 erlaubt");
        var install = Shell.HostInstall!;
        var control = new RoundControl(install, Shell.Settings.Port);
        var settings = (await control.Load()).Settings;
        await control.Configure(settings with
        {
            Rules = settings.Rules with { Scav = (int)Scav, Elite = (int)Elite, PmcBot = (int)PmcBot, Human = (int)Human, Boss = (int)Boss, Extract = (int)Extract, RunThrough = (int)RunThrough },
            EnforceMap = EnforceMap, ScaleBotGroups = ScaleBots, BotGroupShares = Shares.Select(row => row.Cells.Select(cell => cell.Value!.Value).ToArray()).ToArray(), TeamOnlyNamePlates = TeamPlates, CustomStash = CustomStash, ZeroToHeroOnly = ZeroToHero,
            Quests = new QuestDiceSettings { Enabled = QuestsOn, Weapon = (int)QuestWeapon, Location = (int)QuestLocation, Special = (int)QuestSpecial, AddKills = (int)QuestKills, Items = (int)QuestItems, Experience = (int)QuestExperience, Draw = _draw },
            BotNames = new BotNameSettings { Names = BotNameSettings.Parse(BotNames), OnlyOwn = OnlyOwnNames },
            WeakFence = WeakFence, Ranking = RankElo ? RankingMode.Elo : RankingMode.Performance,
            Traders = new TraderDiceSettings
            {
                Enabled = TradersOn, SoldOut = (int)TraderSoldOut, StockMin = (int)TraderStockMin, StockMax = (int)TraderStockMax, Price = (int)TraderPrice, PriceRare = (int)TraderPriceRare,
                MinutesMin = (int)TraderMinutesMin, MinutesMax = (int)TraderMinutesMax, Protect = TraderProtect, Draw = _delivery,
            },
            Dice = new DiceSettings { Enabled = Dice, Pmcs = Values(Moods[0]), Scavs = Values(Moods[1]), Skills = Values(Forms[0]), Bosses = Values(Counts[0]), Groups = Values(Counts[1]), HomeBoss = (int)HomeBoss, MaxBots = (int)MaxBots, FreePmcs = FreePmcs },
            Conditions = new ConditionSettings { Airdrops = Airdrops, AirdropShares = Values(Drops[0]), Weather = Weather, Fog = (int)Fog, Time = Clock, ClosedExits = (int)ClosedExits, Looted = (int)Looted, Blackout = (int)Blackout, Artillery = (int)Artillery, Zombies = (int)Zombies, ZombieShares = Values(ZombieStages[0]), ZombieSpread = ZombieSpread },
            StashRows = [(int)Stash1, (int)Stash2, (int)Stash3, (int)Stash4], StashRowsPerLevel = (int)StashPerLevel, StashMaxLevel = (int)StashLevel,
        });
        FikaConfigFile.Save(install.FikaConfig, FikaConfigFile.Load(install.FikaConfig) with { FriendlyFire = FriendlyFire, Transits = Transits, SharedQuests = SharedQuests, ItemSending = ItemSending, FreeCam = FreeCam, AnyoneCanStart = AnyoneStarts, Revive = Revive });
        await Load();
        Shell.Show(Shell.Server is { IsRunning: true } ? "Gespeichert. Punkte und Raid-Würfel gelten ab dem nächsten Raid, Rangliste und Händler sofort, Fika- und Stash-Einstellungen und Namen nach einem Neustart des Servers." : "Gespeichert");
    });

    [RelayCommand] private void OpenMods() => Shell.Desktop.Open(Shell.HostInstall!.ServerMods);
    [RelayCommand] private void OpenConfigs() => Shell.Desktop.Open(Path.Combine(Shell.HostInstall!.SyncRoot, "BepInEx"));
}

public sealed record StepRow(PlanStep Step)
{
    public string Color => Step.State switch { PlanState.Ok => "#8FAE5A", PlanState.Warning => "#D0A24C", _ => "#D0604A" };
}

public sealed partial class UpdateViewModel(ShellViewModel shell) : PageViewModel(shell, "Updates", Icons.Update)
{
    private List<SptRelease> _releases = [];
    private UpdatePlan? _plan;
    public ObservableCollection<string> Versions { get; } = [];
    public ObservableCollection<StepRow> Steps { get; } = [];
    [ObservableProperty] public partial string? Selected { get; set; }
    [ObservableProperty] public partial string CurrentText { get; set; } = "Noch nichts installiert";
    [ObservableProperty] public partial string NewFolder { get; set; } = "";
    [ObservableProperty] public partial bool NeedsFolder { get; set; }
    [ObservableProperty] public partial bool CanRun { get; set; }

    public override async Task Load()
    {
        if (Shell.HostInstall is not { HasServer: true } install) return;
        CurrentText = $"Installiert: SPT {install.Version()?.Spt} für EFT {install.Version()?.Eft}";
        _releases = await ReleaseService.Releases();
        if (SptBuild.IsOutdated(install, offered: _releases.Find(release => release.FullVersion == install.Version()?.Spt))) CurrentText += ". SPT hat diese Version noch einmal neu veröffentlicht, ein Plan dafür lohnt sich.";
        Versions.Clear();
        foreach (var version in _releases.Select(release => release.FullVersion).Distinct()) Versions.Add(version);
        Selected ??= Versions.FirstOrDefault();
    }

    [RelayCommand] private Task Plan() => Shell.Guard(async () =>
    {
        if (Shell.HostInstall is not { HasServer: true } install) throw new HideoutException("Bitte zuerst den Server installieren");
        var release = _releases.Find(entry => entry.FullVersion == Selected) ?? throw new HideoutException("Bitte eine Version wählen");
        _plan = await UpdatePlanner.Create(install, release, GameLocator.Find(Shell.Settings.GamePath));
        Steps.Clear();
        foreach (var step in _plan.Steps) Steps.Add(new StepRow(step));
        (CanRun, NeedsFolder) = (_plan.CanRun, !_plan.InPlace);
        NewFolder = Path.Combine(Path.GetDirectoryName(install.Root) ?? install.Root, $"SPT-{release.FullVersion}");
    });

    [RelayCommand] private async Task Execute()
    {
        if (_plan is not { } plan || Shell.HostInstall is not { } install) return;
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden", true); return; }
        if (!await Shell.Desktop.Confirm(plan.From == plan.To ? $"SPT {plan.To} auffrischen" : $"Auf SPT {plan.To} wechseln", plan.InPlace ? "Die Installation wird direkt aktualisiert, vorher entsteht ein Backup." : $"Die neue Version kommt nach {NewFolder}. Die alte bleibt unverändert.", "Starten")) return;
        var done = await Shell.Run($"Update auf {plan.To}", async (progress, token) =>
        {
            if (!plan.InPlace) SptInstaller.CheckTarget(new InstallRequest(NewFolder, plan.Release, install.HasGame ? GameLocator.Find(Shell.Settings.GamePath) : null), install.HasGame);
            var game = install.HasGame && !plan.InPlace ? await GameUpdater.Ensure(Shell.Settings.GamePath, plan.Release.Build, progress, token) : null;
            var next = await UpdatePlanner.Execute(plan, install, NewFolder, game, HostViewModel.Backups(Shell), Shell.InstallCompanion, progress, token);
            Shell.Update(settings => settings with { HostRoot = next.Root, PlayerRoot = next.HasGame ? next.Root : settings.PlayerRoot, TargetSpt = plan.To });
        });
        if (!done) return;
        Steps.Clear();
        CanRun = false;
        Shell.Show($"SPT {plan.To} ist bereit{(plan.MissingMods.Count > 0 ? ". Noch ohne: " + string.Join(", ", plan.MissingMods) : "")}");
        await Shell.Guard(Load);
    }
}

public sealed record BackupRow(BackupInfo Backup) { public string Info => $"{Backup.Created:dd.MM.yyyy HH:mm} · {Text.Size(Backup.Size)}"; }

public sealed partial class BackupViewModel(ShellViewModel shell) : PageViewModel(shell, "Backups", Icons.Backup)
{
    public ObservableCollection<BackupRow> Rows { get; } = [];
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty] public partial string FullFolder { get; set; } = "";

    public override Task Load()
    {
        Rows.Clear();
        FullFolder = Shell.Settings.FullBackupRoot ?? "Noch kein Ordner gewählt";
        Folder = Shell.Settings.BackupRoot ?? Path.Combine(AppPaths.Root, "backups");
        if (Shell.HostInstall is not null) foreach (var backup in HostViewModel.Backups(Shell).List()) Rows.Add(new BackupRow(backup));
        return Task.CompletedTask;
    }

    [RelayCommand] private async Task Create()
    {
        if (Shell.HostInstall is not { HasServer: true }) { Shell.Show("Es gibt noch keinen Server zum Sichern", true); return; }
        await Shell.Run("Backup anlegen", async (_, token) => await HostViewModel.Backups(Shell).Create("manuell", token));
        await Load();
    }
    [RelayCommand] private async Task Browse() { if (await Shell.Desktop.PickFolder("Ordner für Backups") is { } folder) { Shell.Update(settings => settings with { BackupRoot = folder }); await Load(); } }
    [RelayCommand] private async Task CreateFull()
    {
        if ((Shell.HostInstall ?? Shell.PlayerInstall) is not { } install) { Shell.Show("Es gibt noch keine Installation zum Sichern", true); return; }
        if (Shell.Settings.FullBackupRoot is null) await BrowseFull();
        if (Shell.Settings.FullBackupRoot is not { } folder) return;
        FullBackupResult? result = null;
        if (await Shell.Run("Vollsicherung", async (progress, token) =>
        {
            FullBackup.EnsureIdle();
            result = await FullBackup.Create(install, folder, progress, token);
        })) Shell.Show($"Vollsicherung fertig und geprüft: {result!.Parts} Teile, {Text.Size(result.Size)}");
    }
    [RelayCommand] private async Task BrowseFull() { if (await Shell.Desktop.PickFolder("Ordner für Vollsicherungen") is { } folder) { Shell.Update(settings => settings with { FullBackupRoot = folder }); await Load(); } }
    [RelayCommand] private Task RestoreProfiles(BackupRow row) => Restore(row, true);
    [RelayCommand] private Task RestoreAll(BackupRow row) => Restore(row, false);

    private async Task Restore(BackupRow row, bool profilesOnly)
    {
        if (Shell.Server is { IsRunning: true }) { Shell.Show("Bitte erst den Server beenden", true); return; }
        if (!await Shell.Desktop.Confirm("Backup zurückspielen", $"{(profilesOnly ? "Alle Profile" : "Profile, Rangliste und Einstellungen")} auf den Stand vom {row.Backup.Created:dd.MM. HH:mm} setzen? Der jetzige Stand wird vorher gesichert.", "Zurückspielen")) return;
        if (await Shell.Run("Backup zurückspielen", async (_, token) => await HostViewModel.Backups(Shell).Restore(row.Backup, profilesOnly, token))) Shell.Show("Zurückgespielt");
        await Load();
    }
}

public sealed record CheckRow(SystemCheck Check)
{
    public string Color => Check.Ok ? "#8FAE5A" : Check.Required ? "#D0604A" : "#D0A24C";
    public bool ShowFix => !Check.Ok && Check.CanFix;
}

public sealed partial class SystemViewModel(ShellViewModel shell) : PageViewModel(shell, "System", Icons.System)
{
    public ObservableCollection<CheckRow> Checks { get; } = [];
    [ObservableProperty] public partial string GameText { get; set; } = "";

    public override async Task Load()
    {
        var checks = await SystemSetup.Check(Shell.IsHost, Shell.Settings.Port, Shell.Settings);
        Checks.Clear();
        foreach (var check in checks) Checks.Add(new CheckRow(check));
        GameText = GameLocator.Find(Shell.Settings.GamePath)?.Path ?? "Kein EFT gefunden";
    }

    [RelayCommand] private async Task Fix(CheckRow row)
    {
        await Shell.Run(row.Check.Title, (progress, token) => SystemSetup.Fix(row.Check.Id, Shell.Settings.Port, Shell.Settings, progress, token));
        await Shell.Guard(Load);
    }
    [RelayCommand] private async Task PickGame()
    {
        if (await Shell.Desktop.PickFolder("Ordner deiner EFT-Installation") is not { } folder) return;
        await Shell.Guard(async () =>
        {
            if (GameLocator.Inspect(folder, "Ausgewählt") is null) throw new HideoutException("In diesem Ordner liegt kein vollständiges EFT");
            Shell.Update(settings => settings with { GamePath = folder });
            await Load();
        });
    }
    [RelayCommand] private Task Refresh() => Shell.Guard(Load);
    [RelayCommand] private void OpenData() { Directory.CreateDirectory(AppPaths.Root); Shell.Desktop.Open(AppPaths.Root); }
}
