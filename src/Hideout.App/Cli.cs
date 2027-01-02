using System.Runtime.InteropServices;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App;

/// <summary>Bedienung ohne Oberfläche, gedacht für einen Linux-Server.</summary>
internal static class Cli
{
    private const string Help = """
        Hideout Control ohne Oberfläche

          install <ordner> [version]     Server mit Fika installieren, mit --spiel=<EFT-Ordner> samt Spiel
          run <ordner>                   Server starten, Strg+C beendet ihn sauber
          mods <ordner>                  Installierte Mods und Updates zeigen
          add <ordner> <forge-id|datei>  Mod installieren
          addon <ordner> <addon-id>      Addon zu einer installierten Mod installieren
          remove <ordner> <forge-id>     Mod samt Addons entfernen, einzelnes Addon mit addon:<id>
          update-spt <ordner>            Neu veröffentlichte Ausgabe derselben SPT-Version einspielen
          update-mods <ordner>           Alle Mods aktualisieren
          round <ordner> <modus> [größe] ein-team, teams oder ffa; --ungewertet für ohne Wertung
                                         Scavs: --scavs=ffa (Vorgabe), --scavs=teams oder --scavs=ein-team
          invite <ordner> <adresse>      Einladungscode ausgeben
          backup <ordner>                Backup anlegen
          full-backup <ordner> <ziel>    Ganzen Spielordner als ZIP in 4-GB-Teilen sichern und prüfen
          archive-check [--laden]        Mod-Archiv auf Updates prüfen und sie auf Wunsch holen
          ready [version]                Mod-Ampel anzeigen
        """;

    public static async Task<int> Run(string[] args)
    {
        var options = args.Where(arg => arg.StartsWith("--")).ToHashSet();
        args = args.Where(arg => !arg.StartsWith("--")).ToArray();
        try
        {
            var command = args.FirstOrDefault() ?? "help";
            ModArchive.Current = ModArchive.From(AppSettings.Load());
            if (command == "archive-check") return await CheckArchive(options.Contains("--laden"));
            if (command == "ready") { await Ready(args.ElementAtOrDefault(1) ?? AppSettings.Load().TargetSpt); return 0; }
            if (args.Length < 2) { Console.WriteLine(Help); return command == "help" || options.Contains("--help") ? 0 : 1; }
            var install = new SptInstall(Path.GetFullPath(args[1]));
            if (command != "install" && !install.HasServer) throw new HideoutException($"In {install.Root} liegt kein SPT-Server");
            var port = FikaConfigFile.Load(install.FikaConfig).Port;
            var mods = new ModManager(install);
            var spt = install.Version()?.Spt ?? "";
            string Arg(int index) => args.ElementAtOrDefault(index) ?? throw new HideoutException("Es fehlt eine Angabe, siehe --help");
            using var stop = new CancellationTokenSource();
            using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => { context.Cancel = true; stop.Cancel(); });
            using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });

            switch (command)
            {
                case "install":
                    var release = SptVersions.Pick(await SptVersions.Choices(stop.Token), args.ElementAtOrDefault(2)).Release;
                    var source = options.FirstOrDefault(option => option.StartsWith("--spiel="))?[8..];
                    var game = source is null ? null : GameLocator.Inspect(source, "Ausgewählt") ?? throw new HideoutException($"In {source} liegt kein vollständiges EFT");
                    await SptInstaller.Install(new InstallRequest(install.Root, release, game), new ConsoleProgress(), stop.Token);
                    Companion(mods);
                    foreach (var id in SptVersions.FikaMods) await mods.InstallFromForge(id, release.FullVersion, new ConsoleProgress(), stop.Token);
                    FikaConfigFile.Save(install.FikaConfig, new FikaOptions());
                    Console.WriteLine($"\nSPT {release.FullVersion} mit Fika liegt in {install.Root}");
                    break;
                case "run": return await Serve(install, port, mods, stop.Token);
                case "mods":
                    var updates = (await mods.Updates(spt, stop.Token)).ToDictionary(update => update.Current.ModId, update => update.Recommended.Version + (update.Hotfix ? " (Hotfix)" : ""));
                    foreach (var mod in mods.List().Where(mod => mod.AddonId is null)) Console.WriteLine($"{mod.ForgeId,6}  {mod.Name} {mod.Version}{(mod.Enabled ? "" : " (aus)")}{(mod.ForgeId is { } id && updates.TryGetValue(id, out var next) ? $"  -> {next}" : "")}");
                    foreach (var offer in (await mods.Addons(stop.Token)).Where(offer => offer.Installed is not null || offer is { CanInstall: true, Addon.ForFika: true }))
                        Console.WriteLine($"{offer.Addon.Id,6}  Addon {offer.Addon.Name.Trim()} zu {offer.Parent.Name} {(offer.Installed is { } own ? own.Version + (own.Enabled ? "" : " (aus)") + (offer.HasUpdate ? $"  -> {offer.Fit!.Version}{(offer.Hotfix ? " (Hotfix)" : "")}" : "") : "fehlt, für Fika empfohlen")}");
                    break;
                case "add":
                    var added = int.TryParse(Arg(2), out var forge) ? await mods.InstallFromForge(forge, spt, new ConsoleProgress(), stop.Token) : await mods.InstallLocal(Path.GetFullPath(Arg(2)), stop.Token);
                    Console.WriteLine($"\n{added.Mod.Name} {added.Mod.Version} installiert");
                    foreach (var note in added.Notes) Console.WriteLine(note);
                    foreach (var offer in (await mods.Addons(stop.Token)).Where(offer => offer.Parent.Key == added.Mod.Key && offer is { CanInstall: true, Addon.ForFika: true })) Console.WriteLine($"Für Fika gibt es dazu ein Addon: addon <ordner> {offer.Addon.Id}");
                    break;
                case "addon":
                    var extra = await mods.InstallAddon(int.TryParse(Arg(2), out var addon) ? addon : throw new HideoutException("Bitte die Nummer des Addons angeben"), new ConsoleProgress(), stop.Token);
                    Console.WriteLine($"\n{extra.Mod.Name} {extra.Mod.Version} installiert");
                    break;
                case "remove":
                    var gone = mods.List().Find(mod => mod.Key == (Arg(2).StartsWith("addon:") ? Arg(2) : $"forge:{Arg(2)}")) ?? throw new HideoutException("Diese Mod ist nicht installiert");
                    try { if (await mods.Dependents(gone, spt, stop.Token) is { Count: > 0 } needed) Console.WriteLine($"Achtung, wird gebraucht von: {string.Join(", ", needed.Select(mod => mod.Name))}"); }
                    catch (HttpRequestException) { Console.WriteLine("Abhängigkeiten ließen sich ohne Verbindung nicht prüfen"); }
                    mods.Remove(gone.Key);
                    Console.WriteLine("Entfernt");
                    break;
                case "update-spt":
                    if (!SptBuild.IsOutdated(install, offered: (await ReleaseService.Releases(stop.Token)).Find(offer => offer.FullVersion == spt))) { Console.WriteLine($"SPT {spt} ist aktuell{(SptBuild.Of(install) is { } built ? $", Ausgabe vom {SptBuild.Date(built)}" : "")}"); break; }
                    if (Directory.Exists(install.Profiles)) await Backups(install).Create("SPT-Ausgabe", stop.Token);
                    if (await SptBuild.Refresh(install, new ConsoleProgress(), stop.Token) is { } reason) throw new HideoutException(reason);
                    Console.WriteLine($"\nSPT {spt} ist jetzt die Ausgabe vom {SptBuild.Date(SptBuild.Of(install) ?? 0)}");
                    break;
                case "update-mods":
                    foreach (var note in await mods.UpdateAll(spt, new ConsoleProgress(), stop.Token)) Console.WriteLine("\n" + note);
                    Console.WriteLine("\nMods sind aktuell");
                    break;
                case "round":
                    static TeamMode Mode(string name) => name switch { "ein-team" => TeamMode.OneTeam, "teams" => TeamMode.Teams, "ffa" => TeamMode.FreeForAll, _ => throw new HideoutException("Modus: ein-team, teams oder ffa") };
                    var mode = Mode(Arg(2));
                    var scavs = options.FirstOrDefault(option => option.StartsWith("--scavs="))?[8..];
                    var control = new RoundControl(install, port);
                    var before = (await control.Load()).Settings;
                    var state = await control.Configure(before with { ScavMode = scavs is null ? before.ScavMode : Mode(scavs), Mode = mode, TeamSize = int.TryParse(args.ElementAtOrDefault(3), out var size) ? size : 2, Ranked = !options.Contains("--ungewertet") });
                    Console.WriteLine($"PMCs {state.Settings.Mode}, Scavs {state.Settings.ScavMode}, {(state.Settings.Ranked ? "gewertet" : "ohne Wertung")}, Karte {Maps.Display(state.NextMap)}");
                    break;
                case "invite": Console.WriteLine((HideoutClient.CreateInvite(install, "SPT-Server", Arg(2), port) ?? throw new HideoutException("Bitte den Server einmal starten")).Encode()); break;
                case "backup": Console.WriteLine((await Backups(install).Create("cli", stop.Token)).Path); break;
                case "full-backup":
                    var goal = Arg(2);
                    FullBackup.EnsureIdle();
                    var full = await FullBackup.Create(install, goal, new ConsoleProgress(), stop.Token);
                    Console.WriteLine($"\n{full.Files} Dateien, {Text.Size(full.SourceSize)} auf {Text.Size(full.Size)} in {full.Parts} Teilen, geprüft: {full.FirstPart}");
                    break;
                default: Console.WriteLine(Help); return 1;
            }
            return 0;
        }
        catch (HideoutException ex) { Console.Error.WriteLine($"Fehler: {ex.Message}"); return 1; }
        catch (OperationCanceledException) { Console.Error.WriteLine("Abgebrochen"); return 130; }
    }

    private static BackupService Backups(SptInstall install) => new(install, Path.Combine(AppPaths.Root, "backups"), AppSettings.Load().KeepBackups);

    private static async Task<int> Serve(SptInstall install, int port, ModManager mods, CancellationToken stop)
    {
        Companion(mods);
        if (Directory.Exists(install.Profiles) && Directory.EnumerateFiles(install.Profiles, "*.json").Any()) await Backups(install).Create("Serverstart", stop);
        var server = new ServerController(install, port);
        server.LineReceived += line => Console.WriteLine(line.Text);
        await server.Start();
        try { while (server.IsRunning) await Task.Delay(500, stop); }
        catch (OperationCanceledException) { Console.WriteLine("Server wird beendet"); await server.Stop(); return 0; }
        foreach (var finding in LogAnalyzer.Analyze(server.Lines)) Console.Error.WriteLine($"{finding.Title}: {finding.Advice}");
        return 1;
    }

    private static async Task<int> CheckArchive(bool load)
    {
        var archive = ModArchive.Current ?? throw new HideoutException("Es ist noch kein Ordner für das Archiv gewählt");
        var check = await ArchiveUpdates.Check(archive, new ConsoleProgress());
        foreach (var update in check.Updates) Console.WriteLine($"{update.Kind,-12} {update.Name}: {update.Reason}");
        foreach (var problem in check.Problems) Console.Error.WriteLine("Nicht prüfbar: " + problem);
        Console.WriteLine($"\n{check.Updates.Count} Einträge sind nicht mehr aktuell");
        if (!load) return 0;
        var failed = 0;
        // Pakete und Patches lädt ein Durchgang gemeinsam
        foreach (var update in check.Updates.DistinctBy(update => update.Kind is "SPT-Paket" or "Patch" ? "SPT" : update.Kind + update.Name + update.Reason))
            try { await update.Load(new ConsoleProgress(), default); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or HideoutException and not RateLimitException) { failed++; Console.Error.WriteLine($"{update.Name}: {ex.Message}"); }
        return failed == 0 ? 0 : 1;
    }

    private static async Task Ready(string spt)
    {
        var result = await ReadinessService.Check(spt);
        foreach (var item in result.Items) Console.WriteLine($"{item.State,-12}{item.Mod.Name} - {item.Detail}");
        Console.WriteLine($"\nSPT {spt}: {result.Verdict} ({result.Ready} bereit, {result.Alternative} Ersatz, {result.Total} gesamt)");
    }

    private static void Companion(ModManager mods)
    {
        using var server = typeof(Cli).Assembly.GetManifestResourceStream("server.dll")!;
        using var client = typeof(Cli).Assembly.GetManifestResourceStream("client.dll")!;
        mods.InstallCompanion(server, client);
    }

    private sealed class ConsoleProgress : IProgress<StepProgress>
    {
        private string _last = "";
        public void Report(StepProgress value)
        {
            var text = $"{value.Step}{(value.Percent is { } percent ? $" {Math.Floor(percent / 10) * 10:0} %" : "")}";
            if (text == _last) return;
            _last = text;
            Console.WriteLine(text);
        }
    }
}
