// Rendert jede Seite ohne Bildschirm und meldet Bindungsfehler. Aufruf: Hideout.UiTests <SPT-Ordner> <Bildordner>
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
var sink = new BindingErrors();
var session = HeadlessUnitTestSession.StartNew(typeof(Entry));
await session.Dispatch<int>(async () =>
{
    Logger.Sink = sink;
    var install = new SptInstall(root);
    var raids = Path.Combine(install.ModRoot, "data", "raids");
    if (Directory.Exists(raids)) Directory.Delete(raids, true);
    foreach (var raid in Demo.Raids(await new RoundControl(install, 6999).Players())) CoreJson.Save(Path.Combine(raids, raid.Id + ".json"), raid);

    var first = new ShellViewModel(new MainWindow(), new AppSettings { Role = "host", Port = 6999 });
    var chosen = Path.Combine(Path.GetTempPath(), "hideout-gewaehlt");
    first.Pages.OfType<PlayerViewModel>().Single().Folder = chosen;
    var second = new ShellViewModel(new MainWindow(), AppSettings.Load());
    await second.Pages.OfType<HostViewModel>().Single().Load();
    if (second.Pages.OfType<PlayerViewModel>().Single().Folder != chosen || second.Pages.OfType<HostViewModel>().Single().NewFolder != chosen) throw new InvalidOperationException("Der gewählte Zielordner ging beim Neustart verloren");
    Console.WriteLine("Zielordner übersteht den Neustart");

    foreach (var (role, settings) in new[] { ("neu", new AppSettings()), ("leer", new AppSettings { Role = "host", Port = 6999 }), ("host", new AppSettings { Role = "host", HostRoot = root, PlayerRoot = root, Port = 6999, PublicAddress = "10.0.0.5" }), ("player", new AppSettings { Role = "player", Port = 6999 }) })
    {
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
            for (var wait = 0; wait < 60 && page is ModsViewModel { SearchState: not null } or ReadinessViewModel { Rows.Count: 0 } or UpdateViewModel { Versions.Count: 0 } && role == "host"; wait++) await Task.Delay(250);
            await Task.Delay(400);
            if (page is UpdateViewModel update && role == "host") { update.Selected = update.Versions.FirstOrDefault(v => v != "5.0.0"); await update.PlanCommand.ExecuteAsync(null); }
            if (role == "leer" && page is HostViewModel setup) { for (var wait = 0; wait < 60 && setup.SelectedVersion is null; wait++) await Task.Delay(250); if (setup.SelectedVersion is not { Playable: true }) throw new InvalidOperationException("Keine spielbare SPT-Version vorgewählt"); }
            Shot(window, $"{role}-{page.Title}");
            if (shell.Message is not null) { Console.WriteLine($"  Meldung auf {role}-{page.Title}: {shell.Message}"); shell.Message = null; }
        }
        window.Close();
    }
    return 0;
}, CancellationToken.None);
Console.WriteLine(sink.Errors.Count == 0 ? "Keine Bindungsfehler" : string.Join("\n", sink.Errors.Distinct().Take(20)));
return sink.Errors.Count == 0 ? 0 : 1;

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
