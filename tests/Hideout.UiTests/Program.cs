// Rendert jede Seite ohne Bildschirm und meldet Bindungsfehler. Aufruf: Hideout.UiTests <SPT-Ordner> <Bildordner> [neu|leer|host|player]
// Mit „anmeldung <Port>“ statt der Rolle läuft der Profilschutz gegen den dort laufenden Server eines Wegwerf-Ordners.
// „start <Port>“ startet dort selbst einen Server und prüft, dass die App ihn als fertig erkennt, auch bei anderem Startsatz
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Logging;
using Avalonia.Threading;
using Hideout.App.ViewModels;
using Hideout.App.Views;
using Hideout.Core;
using Hideout.Shared;

var (root, target) = (args[0], Directory.CreateDirectory(args[1]).FullName);
// Die Seiten speichern Einstellungen. Ohne eigenen Ordner träfe das die echten dieses Rechners
Environment.SetEnvironmentVariable("HIDEOUT_HOME", Directory.CreateTempSubdirectory("hideout-ui-").FullName);
var sink = new BindingErrors();
var session = HeadlessUnitTestSession.StartNew(typeof(Entry));
await session.Dispatch<int>(async () =>
{
    Logger.Sink = sink;
    if (args.ElementAtOrDefault(2) == "anmeldung") { await SignIn(int.Parse(args[3])); return 0; }
    if (args.ElementAtOrDefault(2) == "start") { await StartServer(int.Parse(args[3])); return 0; }
    var install = new SptInstall(root);
    var raids = Path.Combine(install.ModRoot, "data", "raids");
    if (Directory.Exists(raids)) Directory.Delete(raids, true);
    foreach (var raid in Demo.Raids(await new RoundControl(install, 6999).Players())) CoreJson.Save(Path.Combine(raids, raid.Id + ".json"), raid);

    // Beispieldaten, damit auch die Verwaltungsseiten etwas zeigen
    void Sample(string path, string text) { path = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); if (!File.Exists(path)) File.WriteAllText(path, text); }
    foreach (var program in new[] { install.ServerExe, install.GameExe }) Sample(program, "x");
    Sample("SPT_Runtime/user/mods/Beispiel/config/config.json", "{\n  \"showBarter\": true, // Tauschangebote zeigen\n  \"grenze\": 680,\n  \"bots\": { \"schwierigkeit\": \"normal\", \"anteil\": 0.35 }\n}");
    Sample("BepInEx/config/fov.cfg", "## Settings file was created by plugin FOV Fix v2.1\n\n[1. Allgemein]\n\n## Größtes Sichtfeld\n# Setting type: Int32\n# Default value: 75\n# Acceptable value range: From 1 to 1500\nFOV Max = 900\n\n# Setting type: Boolean\n# Default value: true\nAktiv = true\n\n# Setting type: Stufe\n# Default value: Low\n# Acceptable values: Low, High\nStufe = High\n");
    Sample("SPT_Runtime/user/profiles/6789abcdef0123456789abcd.json", "{\"info\":{\"username\":\"tom\",\"wipe\":false,\"edition\":\"Standard\",\"totalInGame\":7200},\"characters\":{\"pmc\":{\"Info\":{\"Nickname\":\"Jaeger\",\"Level\":12,\"Side\":\"Usec\"}}}}");
    Sample("SPT_Runtime/user/profiles/6789abcdef0123456789abce.json", "{\"info\":{\"username\":\"max\",\"wipe\":true,\"edition\":\"Standard\"},\"characters\":{\"pmc\":{\"Info\":{\"Nickname\":\"Bravo\",\"Level\":3,\"Side\":\"Bear\"}}}}");

    Sample("archiv/SPT-Pakete/SPT-5.0.1-1-abc.7z", "x");
    Sample("archiv2/Quellcode/a__b.bundle", "x");
    Sample("archiv/Mods/902-BigBrain-2.0.0.7z", "x");

    var first = new ShellViewModel(new MainWindow(), new AppSettings { Role = "host", Port = 6999 });
    var chosen = Path.Combine(Path.GetTempPath(), "hideout-gewaehlt");
    first.Pages.OfType<PlayerViewModel>().Single().Folder = chosen;
    var second = new ShellViewModel(new MainWindow(), AppSettings.Load());
    await second.Pages.OfType<HostViewModel>().Single().Load();
    if (second.Pages.OfType<PlayerViewModel>().Single().Folder != chosen || second.Pages.OfType<HostViewModel>().Single().NewFolder != chosen) throw new InvalidOperationException("Der gewählte Zielordner ging beim Neustart verloren");
    Console.WriteLine("Zielordner übersteht den Neustart");

    foreach (var (role, settings) in new[] { ("neu", new AppSettings()), ("leer", new AppSettings { Role = "host", Port = 6999 }), ("host", new AppSettings { Role = "host", HostRoot = root, PlayerRoot = root, Port = 6999, PublicAddress = "10.0.0.5", ArchiveRoots = [Path.Combine(root, "archiv"), Path.Combine(root, "archiv2")] }), ("player", new AppSettings { Role = "player", Port = 6999 }) })
    {
        if (args.Length > 2 && args[2] != role) continue;
        var window = new MainWindow { Width = 1180, Height = 900 };
        var shell = new ShellViewModel(window, settings);
        window.DataContext = shell;
        window.Show();
        if (role == "host") { await Task.Delay(300); var host = (HostViewModel)shell.Pages[0]; host.TeamMode = true; await Task.Delay(300); await host.DrawTeamsCommand.ExecuteAsync(null); }
        if (shell.Pages.Count == 0) Shot(window, role);
        foreach (var page in shell.Pages.ToList())
        {
            if (role == "leer" && page is not (HostViewModel or PlayerViewModel)) continue;
            shell.SelectCommand.Execute(page);
            await Task.Delay(400);
            for (var wait = 0; wait < 60 && page is ModsViewModel { Checked: false } or ArchiveViewModel { Rows.Count: 0 } or ReadinessViewModel { Rows.Count: 0 } or UpdateViewModel { Versions.Count: 0 } && role == "host"; wait++) await Task.Delay(250);
            await Task.Delay(400);
            if (page is UpdateViewModel update && role == "host") { update.Selected = update.Versions.FirstOrDefault(v => v != "5.0.0"); await update.PlanCommand.ExecuteAsync(null); }
            if (role == "leer" && page is HostViewModel setup) { for (var wait = 0; wait < 60 && setup.SelectedVersion is null; wait++) await Task.Delay(250); if (setup.SelectedVersion is not { Playable: true }) throw new InvalidOperationException("Keine spielbare SPT-Version vorgewählt"); }
            // Regler und Auswahlen dürfen beim Anzeigen nichts verändern
            var rows = page switch { ConfigViewModel config => config.Rows, GameSettingsViewModel game => game.Rows, _ => null };
            if (rows?.FirstOrDefault(row => row.IsChanged) is { } touched) throw new InvalidOperationException($"{touched.Title} änderte sich beim Anzeigen von {touched.Entry.Value} auf {touched.Value}");
            Shot(window, $"{role}-{page.Title.TrimEnd('?')}");
            if (page is ArchiveViewModel archive && role == "host")
            {
                archive.SelectShownCommand.Execute(null);
                if (archive.Folders.Count != 2 || archive.Groups.Single(group => group.Section.Title == "Quellcode").Section.Items.Count != 1) throw new InvalidOperationException("Zweiter Archivordner fehlt");
                if (!archive.HasSelection || archive.Rows.Count != 50) throw new InvalidOperationException("Auswahl im Mod-Archiv fehlt");
                Shot(window, $"{role}-{page.Title}-auswahl");
                archive.SelectNoneCommand.Execute(null);
                archive.Filter = "Im Archiv";
                if (archive.HasSelection || archive.Rows.Count != 1 || archive.Rows[0].Mod.Id != 902) throw new InvalidOperationException("Vorhandene Mod wird im Archiv nicht erkannt");
                // Die ältere Linie zeigt nur, was es für die neueste noch nicht gibt
                archive.Filter = "Alle";
                archive.Version = archive.Versions[1];
                for (var wait = 0; wait < 60 && archive.Rows.Count == 0; wait++) await Task.Delay(250);
                if (archive.Rows.Any(row => row.Mod.Id == 902) || !archive.Summary.Contains("weitere gibt es schon")) throw new InvalidOperationException("Portierte Mods stehen noch in der alten Liste");
                Console.WriteLine("  " + archive.Summary);
                Shot(window, $"{role}-{page.Title}-alt");
            }
            if (page is RulesViewModel && role == "host") { window.Height = 3600; Shot(window, $"{role}-{page.Title}-ganz"); window.Height = 900; }
            if (page is EffectsViewModel effects && role == "host" && (effects.Groups.Count < 2 || effects.Groups.Sum(group => group.Rows.Count) < 9)) throw new InvalidOperationException("„Was gilt?“ ist leer");
            if (page is ModsViewModel mods && mods.Installed.FirstOrDefault(row => row.HasMore) is { } many) { many.ToggleAddonsCommand.Execute(null); Shot(window, $"{role}-{page.Title}-addons"); }
            if (page is RulesViewModel rules && role == "host")
            {
                rules.Shares[1].Cells[9].Text = "30";
                rules.Counts[0].Cells[4].Text = "50";
                rules.Forms[0].Cells[3].Text = "40";
                rules.Drops[0].Cells[3].Text = "40";
                (rules.Weather, rules.Fog, rules.Clock, rules.ClosedExits, rules.Looted, rules.Blackout, rules.Artillery) = (false, 50, false, 12, 0, 100, 7);
                (rules.Zombies, rules.ZombieSpread, rules.ZombieStages[0].Cells[2].Text) = (9, false, "60");
                (rules.TraderSoldOut, rules.TraderStockMin, rules.TraderStockMax, rules.WeakFence) = (55, 80, 40, false);
                if (!rules.RankPerformance || rules.RankElo) throw new InvalidOperationException("Leistungswert ist nicht die Vorgabe");
                rules.RankElo = true;
                await rules.SaveCommand.ExecuteAsync(null);
                await rules.Load();
                if (!rules.RankElo || rules.RankPerformance) throw new InvalidOperationException("Art der Rangliste wurde nicht gespeichert");
                shell.Open<LeaderboardViewModel>();
                await Task.Delay(400);
                Shot(window, $"{role}-Rangliste-elo");
                shell.SelectCommand.Execute(rules);
                await Task.Delay(400);
                rules.RankPerformance = true;
                if (rules.RankElo) throw new InvalidOperationException("Beide Wertungen gleichzeitig gewählt");
                if (rules.Shares[1].Cells[9].Value != 30 || rules.Shares[1].Sum != "130 %") throw new InvalidOperationException("Gruppentabelle wurde nicht gespeichert");
                if (rules.Forms[0].Cells[3].Value != 40) throw new InvalidOperationException("Tagesform wurde nicht gespeichert");
                if (rules.Counts[0].Cells[4].Value != 50 || rules.Counts[1].Cells.Count != DiceSettings.GroupColumns) throw new InvalidOperationException("Raid-Würfel wurde nicht gespeichert");
                if (rules.Drops[0].Cells[3].Value != 40 || (rules.Weather, rules.Fog, rules.Clock, rules.ClosedExits, rules.Looted, rules.Blackout, rules.Artillery) != (false, 50, false, 12, 0, 100, 7)) throw new InvalidOperationException("Airdrops, Wetter, Uhrzeit oder Ereignisse wurden nicht gespeichert");
                if ((rules.Zombies, rules.ZombieSpread, rules.ZombieStages[0].Cells[2].Value) != (9, false, 60)) throw new InvalidOperationException("Zombies wurden nicht gespeichert");
                if ((rules.TraderSoldOut, rules.TraderStockMin, rules.TraderStockMax, rules.WeakFence) != (55, 80, 80, false)) throw new InvalidOperationException("Händler wurden nicht gespeichert");
                rules.ResetTradersCommand.Execute(null);
                rules.WeakFence = true;
                if (rules.TraderSoldOut != 35) throw new InvalidOperationException("Vorgabe der Händler fehlt");
                rules.ResetDiceCommand.Execute(null);
                rules.ResetConditionsCommand.Execute(null);
                (rules.Weather, rules.Clock) = (true, true);
                if (rules.Drops[0].Cells[3].Value != 1 || (rules.Fog, rules.ClosedExits, rules.Looted, rules.Blackout, rules.Artillery, rules.Zombies, rules.ZombieSpread, rules.ZombieStages[0].Cells[2].Value) != (35, 6, 6, 5, 3, 4, true, 15)) throw new InvalidOperationException("Vorgabe der Raid-Bedingungen fehlt");
                rules.ResetSharesCommand.Execute(null);
                await rules.SaveCommand.ExecuteAsync(null);
            }
            if (page is ConfigViewModel files && role == "host")
            {
                // Mit echten Mods im SPT-Ordner: jeden Bereich jeder Mod anzeigen, nichts darf sich dabei ändern
                foreach (var mod in files.Navigation.OfType<ConfigMod>().ToList())
                {
                    await files.OpenModCommand.ExecuteAsync(mod);
                    if (files.CanCreate) { Shot(window, $"{role}-{page.Title}-svm-leer"); await files.CreatePresetCommand.ExecuteAsync(null); }
                    foreach (var area in files.Mod!.Areas.Select(area => (ConfigArea?)area).DefaultIfEmpty().ToList())
                    {
                        if (area is not null) files.OpenAreaCommand.Execute(area);
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        Shot(window, $"{role}-{page.Title}-{string.Concat($"{mod.Category}-{mod.Title}-{area?.Title}".Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_'))}");
                        if (clock.ElapsedMilliseconds > 1000) Console.WriteLine($"  langsam: {clock.ElapsedMilliseconds} ms bei {files.Rows.Count} Werten");
                        if (files.HasChanges || files.Rows.Any(row => row.IsChanged)) throw new InvalidOperationException($"{mod.Title} ändert sich beim Anzeigen: {files.Rows.FirstOrDefault(row => row.IsChanged)?.Entry.Id}");
                    }
                }
                files.Selected = files.Files.Single(file => file.Path.EndsWith("fov.cfg"));
                await Task.Delay(400);
                Dispatcher.UIThread.RunJobs();
                if (files.HasChanges || files.Rows.Count != 3) throw new InvalidOperationException("BepInEx-Werte ändern sich beim Anzeigen");
                files.Rows[0].Slide = 90;
                await files.SaveCommand.ExecuteAsync(null);
                if (!File.ReadAllText(files.Selected.Path).Contains("FOV Max = 90\n")) throw new InvalidOperationException("Mod-Einstellung wurde nicht gespeichert");
                Shot(window, $"{role}-{page.Title}-client");
            }
            if (page is GameSettingsViewModel own && role == "host" && own.Old.FirstOrDefault(old => old.Name.StartsWith("SPT 3") || old.Name.StartsWith("SPT ·")) is { } earlier)
            {
                await own.UseOldCommand.ExecuteAsync(earlier);
                Console.WriteLine("  Übernommen: " + string.Join(", ", own.Rows.Where(row => row.IsChanged).Select(row => $"{row.Title} {row.Value}").Concat(own.Extras.Select(extra => extra.Name))));
                Shot(window, $"{role}-{page.Title}-alt");
                await own.SaveCommand.ExecuteAsync(null);
                var saved = new GameSettings(install);
                if (!saved.HasWaiting && (saved.ChangedBindings(earlier.Folder) is > 0 || saved.Extras(earlier.Folder).Count > 0)) throw new InvalidOperationException("Alte Spieleinstellungen kamen nicht vollständig an");
            }
            if (shell.Message is not null) { Console.WriteLine($"  Meldung auf {role}-{page.Title}: {shell.Message}"); shell.Message = null; }
        }
        window.Close();
    }
    return 0;
}, CancellationToken.None);
Console.WriteLine(sink.Errors.Count == 0 ? "Keine Bindungsfehler" : string.Join("\n", sink.Errors.Distinct().Take(20)));
return sink.Errors.Count == 0 ? 0 : 1;

async Task StartServer(int port)
{
    var shell = new ShellViewModel(new MainWindow(), new AppSettings { Role = "host", HostRoot = root, Port = port, BackupRoot = Path.Combine(root, "backups") });
    var host = shell.Pages.OfType<HostViewModel>().Single();
    await host.Load();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    await host.ToggleCommand.ExecuteAsync(null);
    Dispatcher.UIThread.RunJobs();
    var line = shell.Server!.Lines.FirstOrDefault(line => LogAnalyzer.IsStarted(line.Text))?.Text;
    Console.WriteLine($"Nach {clock.Elapsed.TotalSeconds:0.0} s: {host.State}. Üblicher Startsatz im Log: {line ?? "nein"}");
    if (host.State != "Läuft" || !host.Ready || shell.IsBusy || shell.MessageIsError) throw new InvalidOperationException($"Server nicht als fertig erkannt: {shell.Message}");
    await host.ToggleCommand.ExecuteAsync(null);
    Dispatcher.UIThread.RunJobs();
    if (host.State != "Aus" || host.Ready) throw new InvalidOperationException("Server nicht beendet");
}

async Task SignIn(int port)
{
    var window = new MainWindow { Width = 1180, Height = 1100 };
    var shell = new ShellViewModel(window, new AppSettings { Role = "host", HostRoot = root, PlayerRoot = root, Port = port });
    window.DataContext = shell;
    window.Show();
    var page = shell.Pages.OfType<PlayerViewModel>().Single();
    shell.SelectCommand.Execute(page);
    var login = page.Login;
    for (var wait = 0; wait < 60 && !login.Available; wait++) await Task.Delay(250);
    void Expect(bool ok, string what) { if (!ok) throw new InvalidOperationException($"{what}. Meldung: {shell.Message}"); }
    Expect(login.Available && login.Selected is null, "Profile fehlen oder eins ist ungefragt gewählt");
    login.Selected = login.Profiles.First();
    var id = login.Selected.Entry.Id;
    Expect(login.IsOpen, "Profil ist schon geschützt");
    Shot(window, "anmeldung-offen");
    (login.Wanted, login.Repeated) = ("geheim", "geheim2");
    await login.ProtectCommand.ExecuteAsync(null);
    Expect(login.IsOpen && shell.MessageIsError, "Tippfehler beim Wiederholen fiel nicht auf");
    login.Repeated = "geheim";
    await login.ProtectCommand.ExecuteAsync(null);
    Expect(login.SignedIn && login.Password + login.Wanted + login.Repeated == "" && AppSettings.Load().ProfileTokens.ContainsKey(id), "Schutz nicht angelegt");
    Shot(window, "anmeldung-angemeldet");
    // Wie auf einem anderen PC: ohne Schlüssel
    shell.Update(settings => settings with { ProfileTokens = [] });
    await page.Load();
    Expect(login.Selected?.Entry.Id == id && login.NeedsLogin, "Fremder PC muss sich anmelden");
    Shot(window, "anmeldung-gesperrt");
    login.Password = "falsch";
    await login.SignInNowCommand.ExecuteAsync(null);
    Expect(login.NeedsLogin && shell.Message == "Das Kennwort ist falsch", "Falsches Kennwort");
    login.Password = "geheim";
    await login.SignInNowCommand.ExecuteAsync(null);
    Expect(login.SignedIn, "Anmeldung");
    var profiles = shell.Pages.OfType<ProfilesViewModel>().Single();
    await profiles.Load();
    Expect(profiles.Rows.Count(row => row.Locked) == 1, "Seite „Profile“ zeigt den Schutz nicht");
    shell.SelectCommand.Execute(profiles);
    await Task.Delay(300);
    Shot(window, "anmeldung-profile");
    login.Password = "geheim";
    await login.UnprotectCommand.ExecuteAsync(null);
    Expect(login.IsOpen && shell.Settings.ProfileTokens.Count == 0, "Schutz nicht aufgehoben");
    Console.WriteLine("Profilschutz in der Oberfläche geprüft");
}

void Shot(Window window, string name)
{
    Dispatcher.UIThread.RunJobs();
    window.CaptureRenderedFrame()?.Save(Path.Combine(target, name + ".png"));
    Console.WriteLine(name);
}

public static class Entry { public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Hideout.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithInterFont(); }

internal sealed class BindingErrors : ILogSink
{
    public List<string> Errors { get; } = [];
    public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning && area == LogArea.Binding;
    public void Log(LogEventLevel level, string area, object? source, string message) => Errors.Add($"{source}: {message}");
    public void Log(LogEventLevel level, string area, object? source, string message, params object?[] values)
    { // Beim Seitenwechsel ist der Datenkontext kurz leer
        if (values.LastOrDefault() is not "Value is null.") Errors.Add($"{source?.GetType().Name}: {message} [{string.Join(" | ", values)}]"); }
}

internal static class Demo
{
    public static IEnumerable<RaidRecord> Raids(List<PlayerInfo> people)
    {
        var random = new Random(4);
        var kinds = new[] { VictimKind.Scav, VictimKind.Scav, VictimKind.Scav, VictimKind.PmcBot, VictimKind.PmcBot, VictimKind.Elite, VictimKind.Boss, VictimKind.Human };
        for (var index = 0; index < 14; index++)
        {
            var teams = TeamDraw.Draw(people.Select(p => p.Id), index % 4 == 3 ? TeamMode.FreeForAll : TeamMode.Teams, 2, index);
            yield return new RaidRecord
            {
                Id = "demo" + index, Map = Maps.DefaultPool[index % Maps.DefaultPool.Count], Started = DateTimeOffset.Now.AddDays(-index), Ranked = index % 5 != 4, Mode = index % 4 == 3 ? TeamMode.FreeForAll : TeamMode.Teams, TeamSize = 2, Teams = teams,
                Players = people.Select(p => new PlayerRaid
                {
                    PlayerId = p.Id, Name = p.Name, Team = teams.First(t => t.Members.Contains(p.Id)).Index, Exit = (RaidExit)random.Next(1, 4),
                    AverageTeamDistance = random.Next(10, 120), SecondsTogether = random.Next(100, 800), SecondsMeasured = 900,
                    Kills = Enumerable.Range(0, random.Next(0, 9)).Select(_ => new KillRecord { Kind = kinds[random.Next(kinds.Length)], Weapon = new[] { "AK-74M", "M4A1", "MP7A2" }[random.Next(3)], BodyPart = random.Next(3) == 0 ? "Head" : "Chest", Distance = random.Next(5, 240) }).ToList(),
                }).ToList(),
            };
        }
    }
}
