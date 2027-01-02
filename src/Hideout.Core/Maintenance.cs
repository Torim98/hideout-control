using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Hideout.Core;

public sealed record BackupInfo(string Path, string Name, DateTime Created, long Size);

/// <summary>Sichert Profile, Rangliste und alle Einstellungen. Mods selbst lassen sich jederzeit neu laden.</summary>
public sealed class BackupService(SptInstall install, string folder, int keep)
{
    private static readonly HashSet<string> ConfigTypes = new(StringComparer.OrdinalIgnoreCase) { ".json", ".jsonc", ".json5", ".cfg", ".ini", ".yaml", ".yml", ".toml", ".crt", ".key" };
    private const long MaxConfigSize = 5 << 20;

    public List<BackupInfo> List() => !Directory.Exists(folder) ? [] : new DirectoryInfo(folder).GetFiles("spt-*.zip")
        .Select(file => new BackupInfo(file.FullName, Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTime, file.Length)).OrderByDescending(backup => backup.Created).ToList();

    public async Task<BackupInfo> Create(string reason, CancellationToken token = default)
    {
        Directory.CreateDirectory(folder);
        var name = $"spt-{DateTime.Now:yyyyMMdd-HHmmss}-{string.Concat(reason.Where(char.IsLetterOrDigit))}";
        var path = Path.Combine(folder, name + ".zip");
        await Task.Run(() =>
        {
            using (var zip = ZipFile.Open(path + ".tmp", ZipArchiveMode.Create))
                foreach (var file in Files())
                {
                    token.ThrowIfCancellationRequested();
                    // Der Server darf dabei laufen
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var target = zip.CreateEntry(Path.GetRelativePath(install.Root, file).Replace('\\', '/')).Open();
                    source.CopyTo(target);
                }
            File.Move(path + ".tmp", path, true);
        }, token);
        foreach (var old in List().Skip(Math.Max(3, keep))) File.Delete(old.Path);
        var info = new FileInfo(path);
        return new BackupInfo(path, name, info.LastWriteTime, info.Length);
    }

    /// <summary>Sichert zuerst den aktuellen Stand, ein versehentliches Zurückspielen ist also umkehrbar.</summary>
    public async Task Restore(BackupInfo backup, bool profilesOnly, CancellationToken token = default)
    {
        await Create("vor-Wiederherstellung", token);
        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(backup.Path);
            var entries = zip.Entries.Where(entry => !profilesOnly || entry.FullName.StartsWith("SPT_Runtime/user/profiles/")).ToList();
            if (entries.Count == 0) throw new HideoutException("Das Backup enthält keine Profile");
            // Profile, die es im Backup nicht gibt, würden sonst mit altem Stand vermischt
            if (Directory.Exists(install.Profiles)) foreach (var profile in Directory.GetFiles(install.Profiles, "*.json")) File.Delete(profile);
            foreach (var entry in entries)
            {
                var target = SafePath.Combine(install.Root, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
        }, token);
    }

    private IEnumerable<string> Files()
    {
        IEnumerable<string> All(string root) => Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : [];
        bool Config(string file) => ConfigTypes.Contains(Path.GetExtension(file)) && new FileInfo(file).Length <= MaxConfigSize;
        return All(install.Profiles)
            .Concat(All(Path.Combine(install.User, "certs"))).Concat(All(Path.Combine(install.User, "credentials")))
            .Concat(All(Path.Combine(install.ModRoot, "data")))
            .Concat(All(install.ServerMods).Where(file => !file.StartsWith(install.ModRoot) && Config(file)))
            .Concat(All(Path.Combine(install.SyncRoot, "BepInEx", "config")).Where(Config))
            .Concat(All(Path.Combine(install.Root, "BepInEx", "config")).Where(Config)).Concat(All(Path.Combine(install.User, "sptSettings")).Where(Config))
            .Concat(All(Path.Combine(install.Runtime, "SPT_Data", "configs")).Where(Config))
            .Concat(new[] { Path.Combine(install.State, "mods.json") }.Where(File.Exists))
            .Distinct();
    }
}

public enum PlanState { Ok, Warning, Blocked }
public sealed record PlanStep(PlanState State, string Title, string Detail);
public sealed record UpdatePlan(string From, string To, bool InPlace, SptRelease Release, List<PlanStep> Steps, List<int> ReadyMods, List<string> MissingMods)
{
    public List<int> ReadyAddons { get; init; } = [];
    public bool CanRun => Steps.All(step => step.State != PlanState.Blocked);
}

public static class UpdatePlanner
{
    public static async Task<UpdatePlan> Create(SptInstall install, SptRelease release, GameInstall? game, CancellationToken token = default)
    {
        var current = install.Version() ?? throw new HideoutException("Die vorhandene Installation ist unvollständig");
        var mods = new ModManager(install).List();
        var forge = mods.Where(mod => mod.ForgeId is not null).ToList();
        var compatible = forge.Count == 0 ? [] : (await Forge.ByIds(forge.Select(mod => mod.ForgeId!.Value), release.FullVersion, token)).Select(mod => mod.Id).ToHashSet();
        var plan = Build(current, release, game, install.HasGame, mods, compatible, install.HasGame && game is not null ? await ReleaseService.Patches(token) : [], await ReadyAddons(mods, compatible, release.FullVersion, token), SptBuild.IsOutdated(install, offered: release));
        return SptVersions.Supported(release.FullVersion) ? plan
            : plan with { Steps = [new PlanStep(PlanState.Blocked, "Hideout Control", $"Diese Version unterstützt SPT {Hideout.Shared.SptSupport.Line}. Für SPT {release.FullVersion} bitte eine passende Version von Hideout Control verwenden."), .. plan.Steps] };
    }

    private static async Task<HashSet<int>> ReadyAddons(List<InstalledMod> mods, HashSet<int> compatible, string spt, CancellationToken token)
    {
        var parents = mods.Where(mod => mod.ParentId is { } id && compatible.Contains(id)).Select(mod => mod.ParentId!.Value).ToHashSet();
        if (parents.Count == 0) return [];
        var ready = new HashSet<int>();
        var addons = await Forge.AddonsOf(parents, token);
        foreach (var id in parents)
            if (await Forge.BestVersion(id, spt, token) is { } version) ready.UnionWith(addons.Where(addon => addon.ModId == id && addon.Best(version.Version) is not null).Select(addon => addon.Id));
        return ready;
    }

    internal static UpdatePlan Build((string Spt, string Eft) current, SptRelease release, GameInstall? game, bool withGame, List<InstalledMod> mods, HashSet<int> compatible, List<SptPatch> patches, HashSet<int>? readyAddons = null, bool outdated = false)
    {
        var to = release.FullVersion;
        var inPlace = SptInstaller.SameLine(current.Spt, to) && current.Eft.EndsWith("." + release.ClientVersion);
        var steps = new List<PlanStep>();
        if (current.Spt == to && outdated) steps.Add(new PlanStep(PlanState.Ok, "Neue Ausgabe", $"SPT hat {to} unter gleicher Nummer noch einmal veröffentlicht, du hast die ältere"));
        else if (current.Spt == to) steps.Add(new PlanStep(PlanState.Blocked, "Schon aktuell", $"SPT {to} ist bereits installiert"));
        else if (Version.TryParse(current.Spt, out var have) && Version.TryParse(to, out var want) && want < have)
            steps.Add(new PlanStep(PlanState.Blocked, "Ältere Version", $"SPT {to} ist älter als {current.Spt}. Profile lassen sich nicht zurückstufen, dafür bitte getrennt neu installieren."));
        steps.Add(new PlanStep(PlanState.Ok, "Backup", "Profile, Rangliste und Einstellungen werden vorher gesichert"));

        if (inPlace) steps.Add(new PlanStep(PlanState.Ok, "Direktes Update", "Gleiche EFT-Version, die Installation wird an Ort und Stelle aktualisiert"));
        else
        {
            steps.Add(new PlanStep(PlanState.Ok, "Neue Installation daneben", "Die alte bleibt unverändert spielbar, bis du sie selbst löschst"));
            if (withGame)
            {
                if (game is null) steps.Add(new PlanStep(PlanState.Warning, "EFT nicht gefunden", "Beim Start öffnet sich der BSG-Launcher oder Steam zum Installieren"));
                else
                {
                    try { ReleaseService.Route(patches, game.Build, release.Build); steps.Add(new PlanStep(PlanState.Ok, "EFT passt", $"Build {game.Build} lässt sich auf {release.Build} bringen")); }
                    catch (OutdatedGameException) { steps.Add(new PlanStep(PlanState.Warning, "EFT wird aktualisiert", $"Build {game.Build} ist zu alt, das Update startet automatisch mit")); }
                    catch (HideoutException ex) { steps.Add(new PlanStep(PlanState.Blocked, "EFT passt nicht", ex.Message)); }
                }
            }
            var major = current.Spt.Split('.')[0] == to.Split('.')[0];
            steps.Add(new PlanStep(major ? PlanState.Ok : PlanState.Warning, "Profile", major ? "Profile werden übernommen" : "Profile werden kopiert. Bei einem großen Versionssprung bitte vorher die SPT-Hinweise lesen."));
        }

        var forge = mods.Where(mod => mod.ForgeId is not null).ToList();
        var ready = forge.Where(mod => compatible.Contains(mod.ForgeId!.Value)).ToList();
        var addons = mods.Where(mod => mod.AddonId is not null).ToList();
        var addonsReady = addons.Where(mod => readyAddons?.Contains(mod.AddonId!.Value) == true).ToList();
        var missing = forge.Except(ready).Select(mod => mod.Name).Concat(addons.Except(addonsReady).Select(mod => mod.Name + " (Addon)")).Concat(mods.Where(mod => mod.ForgeId is null && mod.AddonId is null).Select(mod => mod.Name + " (von Hand installiert)")).ToList();
        var fikaMissing = forge.Any(mod => mod.ForgeId is 2326 or 2357 && !compatible.Contains(mod.ForgeId.Value));
        steps.Add(new PlanStep(fikaMissing ? PlanState.Blocked : missing.Count > 0 ? PlanState.Warning : PlanState.Ok, $"{ready.Count + addonsReady.Count} von {mods.Count} Mods bereit",
            fikaMissing ? "Fika fehlt noch, ohne geht kein Mehrspieler" : missing.Count > 0 ? "Es fehlen: " + string.Join(", ", missing) : "Alle Mods gibt es für die neue Version"));
        return new UpdatePlan(current.Spt, to, inPlace, release, steps, ready.Select(mod => mod.ForgeId!.Value).ToList(), missing) { ReadyAddons = addonsReady.Select(mod => mod.AddonId!.Value).ToList() };
    }

    /// <summary>Führt den Plan aus und liefert die danach gültige Installation.</summary>
    public static async Task<SptInstall> Execute(UpdatePlan plan, SptInstall install, string newRoot, GameInstall? game, BackupService backups, Action<ModManager> companion,
        IProgress<StepProgress> progress, CancellationToken token = default)
    {
        if (!plan.CanRun) throw new HideoutException("Der Plan hat noch offene Punkte");
        progress.Report(new StepProgress("Backup anlegen"));
        await backups.Create($"vor-{plan.To}", token);
        if (plan.InPlace)
        {
            await SptInstaller.UpdateInPlace(install, plan.Release, progress, token);
            var manager = new ModManager(install);
            await manager.UpdateAll(plan.To, progress, token);
            companion(manager);
            return install;
        }

        await SptInstaller.Install(new InstallRequest(newRoot, plan.Release, install.HasGame ? game : null), progress, token);
        var next = new SptInstall(newRoot);
        CopyFolder(install.Profiles, next.Profiles);
        CopyFolder(Path.Combine(install.ModRoot, "data"), Path.Combine(next.ModRoot, "data"));
        // Gleiches Zertifikat, damit alte Einladungscodes weiter gelten
        CopyFolder(Path.Combine(install.User, "certs"), Path.Combine(next.User, "certs"));
        var target = new ModManager(next);
        foreach (var id in plan.ReadyMods) await target.InstallFromForge(id, plan.To, progress, token);
        foreach (var id in plan.ReadyAddons) await target.InstallAddon(id, progress, token);
        companion(target);
        if (File.Exists(install.FikaConfig)) FikaConfigFile.Save(next.FikaConfig, FikaConfigFile.Load(install.FikaConfig));
        return next;
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }
}

public sealed record SystemCheck(string Id, string Title, bool Ok, string Detail, bool CanFix, bool Required = true);

/// <summary>Voraussetzungen des Rechners: Laufzeiten, Firewall und unter Linux die Proton-Werkzeuge.</summary>
public static class SystemSetup
{
    private static readonly Version MinimumRuntime = new(10, 0, 9);
    private const string RuleName = "Hideout Control";

    public static async Task<List<SystemCheck>> Check(bool host, int port, AppSettings settings)
    {
        var checks = new List<SystemCheck>();
        if (OperatingSystem.IsWindows())
        {
            checks.Add(Runtime("desktop", "Microsoft.WindowsDesktop.App", ".NET 10 Desktop Runtime"));
            checks.Add(Runtime("aspnet", "Microsoft.AspNetCore.App", "ASP.NET Core 10 Runtime"));
            var rule = await Output("netsh.exe", "advfirewall", "firewall", "show", "rule", $"name={RuleName} UDP");
            checks.Add(new SystemCheck("firewall", "Firewall-Freigabe", rule.Code == 0, rule.Code == 0 ? "eingerichtet" : host ? $"TCP {port} und UDP 25565 sind nicht freigegeben" : "UDP 25565 ist nicht freigegeben, nötig, wenn du selbst einen Raid hostest", true, host));
        }
        else
        {
            checks.Add(Runtime("aspnet", "Microsoft.AspNetCore.App", "ASP.NET Core 10 Runtime"));
            if (!host || settings.PlayerRoot is not null)
            {
                checks.Add(new SystemCheck("umu", "umu-launcher", Which("umu-run") is not null, Which("umu-run") ?? "fehlt, startet das Spiel über Proton", Which("pacman") is not null));
                var proton = NewestProton();
                checks.Add(new SystemCheck("proton", "Proton", proton is not null, proton is null ? "fehlt, z. B. proton-cachyos oder GE-Proton" : Path.GetFileName(proton), Which("pacman") is not null));
            }
        }
        if (!host || settings.HostRoot is not null && settings.PlayerRoot is not null)
        {
            var game = GameLocator.Find(settings.GamePath);
            checks.Add(new SystemCheck("eft", "Escape from Tarkov", game is not null, game is null ? "nicht gefunden. Bitte über BSG-Launcher oder Steam installieren oder den Ordner auswählen." : $"{game.Version} ({game.Source})", false));
            var marker = OperatingSystem.IsWindows() ? ClientMarker.Inspect(settings.PlayerRoot ?? settings.HostRoot) : null;
            if (OperatingSystem.IsWindows() && game is { Source: not "Steam" } && marker?.Kind != ClientMarkerKind.Marker && !string.Equals(GameLocator.RegisteredPath()?.TrimEnd('\\'), game.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                checks.Add(new SystemCheck("registry", "Registry-Eintrag von EFT", false, "zeigt nicht auf deine Installation", true, false));
        }
        // Optional: ohne lokales EFT genügt ein Platzhalter-Marker für die Launcher-Prüfung.
        if (OperatingSystem.IsWindows() && settings.PlayerRoot is { } playRoot)
        {
            var status = ClientMarker.Inspect(playRoot);
            checks.Add(status.Kind switch
            {
                ClientMarkerKind.Official => new SystemCheck("client-marker", "Client-Präsenz für den SPT-Launcher", true, $"offizieller Client: {status.InstallLocation}", false, false),
                ClientMarkerKind.Marker => new SystemCheck("client-marker", "Client-Präsenz für den SPT-Launcher", true, $"Platzhalter-Marker aktiv: {status.InstallLocation}", false, false),
                ClientMarkerKind.Danger => new SystemCheck("client-marker", "Client-Präsenz für den SPT-Launcher", false, $"zeigt in den SPT-Ordner ({status.InstallLocation}) – bitte Marker entfernen", false),
                ClientMarkerKind.Incomplete => new SystemCheck("client-marker", "Client-Präsenz für den SPT-Launcher", false, $"fehlt: {string.Join(", ", status.MissingFiles)}", true, false),
                _ => new SystemCheck("client-marker", "Client-Präsenz für den SPT-Launcher", false, "kein lokales EFT und kein Marker – der Launcher verweigert den Start. Optional anlegen?", true, false),
            });
        }
        return checks;
    }

    /// <summary>Behebt alles, was zum Hosten oder Mitspielen zwingend fehlt.</summary>
    public static async Task FixMissing(bool host, bool play, int port, AppSettings settings, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var checks = (host ? await Check(true, port, settings) : []).Concat(play ? await Check(false, port, settings) : []);
        foreach (var check in checks.Where(check => check is { Ok: false, CanFix: true, Required: true }).DistinctBy(check => check.Id))
        {
            token.ThrowIfCancellationRequested();
            progress.Report(new StepProgress(check.Title + " einrichten"));
            await Fix(check.Id, port, settings, progress, token);
        }
    }

    public static async Task Fix(string id, int port, AppSettings settings, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        switch (id)
        {
            case "desktop": await InstallRuntime("Microsoft.WindowsDesktop.App", progress, token); break;
            case "aspnet" when OperatingSystem.IsWindows(): await InstallRuntime("Microsoft.AspNetCore.App", progress, token); break;
            case "aspnet": await LinuxPackage("aspnet-runtime"); break;
            case "umu": await LinuxPackage("umu-launcher"); break;
            case "proton": await LinuxPackage("proton-cachyos"); break;
            case "firewall":
                // Als kodierter Befehl, damit keine Anführungszeichen verloren gehen
                var script = $"Remove-NetFirewallRule -DisplayName '{RuleName} *' -ErrorAction SilentlyContinue; " +
                    $"New-NetFirewallRule -DisplayName '{RuleName} TCP' -Direction Inbound -Action Allow -Protocol TCP -LocalPort {port} -ErrorAction Stop; " +
                    $"New-NetFirewallRule -DisplayName '{RuleName} UDP' -Direction Inbound -Action Allow -Protocol UDP -LocalPort 25565 -ErrorAction Stop";
                await Elevated.Run([["powershell.exe", "-NoProfile", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))]]);
                break;
            case "registry": await GameLocator.RepairRegistry(GameLocator.Find(settings.GamePath) ?? throw new HideoutException("EFT nicht gefunden")); break;
            case "client-marker":
                var root = settings.PlayerRoot ?? settings.HostRoot ?? throw new HideoutException("Bitte zuerst eine Installation einrichten");
                await ClientMarker.Apply(root, settings, progress, token); break;
            default: throw new HideoutException("Dafür gibt es keine automatische Lösung");
        }
    }

    private static SystemCheck Runtime(string id, string framework, string title)
    {
        var best = DotnetRoots().Select(root => Path.Combine(root, "shared", framework)).Where(Directory.Exists).SelectMany(Directory.GetDirectories)
            .Select(path => Version.TryParse(Path.GetFileName(path), out var version) ? version : null).OfType<Version>().Where(version => version.Major == 10).DefaultIfEmpty().Max();
        return new SystemCheck(id, title, best >= MinimumRuntime, best is null ? "nicht installiert" : best >= MinimumRuntime ? best.ToString() : $"{best} ist zu alt, nötig ist {MinimumRuntime}", OperatingSystem.IsWindows() || Which("pacman") is not null);
    }

    private static IEnumerable<string> DotnetRoots() => OperatingSystem.IsWindows()
        ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")]
        : ["/usr/share/dotnet", "/usr/lib/dotnet", "/opt/dotnet", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet")];

    /// <summary>Holt den Installer von Microsoft und prüft dessen Signatur, bevor er mit Adminrechten läuft.</summary>
    private static async Task InstallRuntime(string framework, IProgress<StepProgress>? progress, CancellationToken token)
    {
        var (part, file) = framework == "Microsoft.AspNetCore.App" ? ("aspnetcore/Runtime", "aspnetcore-runtime") : ("WindowsDesktop", "windowsdesktop-runtime");
        var folder = part.Replace("/Runtime", "") == "aspnetcore" ? "aspnetcore/Runtime" : "WindowsDesktop";
        var latest = (await Net.Client.GetStringAsync($"https://builds.dotnet.microsoft.com/dotnet/{folder}/10.0/latest.version", token)).Trim().Split('\n')[^1].Trim();
        if (!Regex.IsMatch(latest, @"^10\.0\.\d+$")) throw new HideoutException("Microsoft liefert gerade keine gültige .NET-Version");
        var target = Path.Combine(AppPaths.Cache, $"{file}-{latest}-win-x64.exe");
        await Net.Download([$"https://builds.dotnet.microsoft.com/dotnet/{folder}/{latest}/{file}-{latest}-win-x64.exe"], target, null, progress, $".NET {latest} laden", token);
        if (!await SignedBy(target, "Microsoft Corporation")) { File.Delete(target); throw new HideoutException("Die Signatur des .NET-Installers ist ungültig, er wurde nicht ausgeführt"); }
        progress?.Report(new StepProgress($".NET {latest} installieren"));
        await Elevated.Run([[target, "/install", "/quiet", "/norestart"]]);
    }

    internal static async Task<bool> SignedBy(string file, string organization)
    {
        var signature = await Output("powershell.exe", "-NoProfile", "-Command", $"$s=Get-AuthenticodeSignature -LiteralPath '{file.Replace("'", "''")}'; \"$($s.Status)|$($s.SignerCertificate.Subject)\"");
        return signature.Text.StartsWith("Valid|") && signature.Text.Contains($", O={organization},");
    }

    internal static Task LinuxPackage(string package) => Which("pacman") is null ? throw new HideoutException($"Bitte {package} über die Paketverwaltung installieren") : Elevated.Run([["pacman", "-S", "--needed", "--noconfirm", package]]);

    public static string? Which(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists);

    public static string? NewestProton()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(home, ".steam/steam/compatibilitytools.d"), "/usr/share/steam/compatibilitytools.d", Path.Combine(home, ".local/share/Steam/compatibilitytools.d"), Path.Combine(home, ".local/share/umu/compatibilitytools") }
            .Where(Directory.Exists).SelectMany(Directory.GetDirectories).Where(folder => File.Exists(Path.Combine(folder, "proton"))).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private static async Task<(int Code, string Text)> Output(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var text = await process.StandardOutput.ReadToEndAsync();
        await errors;
        await process.WaitForExitAsync();
        return (process.ExitCode, text.Trim());
    }
}
