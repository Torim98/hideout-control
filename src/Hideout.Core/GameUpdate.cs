using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Hideout.Core;

/// <summary>Das installierte EFT ist zu alt. Ein Update über Steam oder den BSG-Launcher behebt das.</summary>
public sealed class OutdatedGameException(string message) : HideoutException(message);

/// <summary>Bringt das Original-EFT auf einen brauchbaren Stand: Update anstoßen, abwarten, weitermachen.</summary>
public static class GameUpdater
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(3), PatchPoll = TimeSpan.FromMinutes(10), Quiet = TimeSpan.FromMinutes(1);
    private const string LauncherDownload = "https://launcher.escapefromtarkov.com/launcher/download";

    /// <summary>Kehrt erst zurück, wenn sich das EFT auf <paramref name="build"/> bringen lässt. Der Abbruch läuft über das Token.</summary>
    public static async Task<GameInstall> Ensure(string? preferred, int build, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var patches = await ReleaseService.Patches(token);
        var checkedAt = DateTimeOffset.UtcNow;
        var started = false;
        var quiet = new QuietTimer(Quiet);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (game, problem) = Pick(Candidates(preferred), patches, build);
            var phase = Phase();
            if (game is not null && problem is null && phase is null)
            {
                // Das Log-Format des Launchers kann sich ändern. Zusätzlich müssen die Dateien deshalb zur Ruhe gekommen sein.
                if (!LauncherRunning() || quiet.Settled(await Task.Run(() => Snapshot(game.Path), token), DateTimeOffset.UtcNow))
                {
                    await Register(game);
                    return game;
                }
                progress.Report(new StepProgress("Prüfe, ob der BSG-Launcher fertig ist", null, "dauert etwa eine Minute"));
                await Task.Delay(Poll, token);
                continue;
            }
            quiet.Reset();

            if (phase is not null) progress.Report(new StepProgress(phase, null, "danach geht es von selbst weiter"));
            else if (game is null || problem is OutdatedGameException)
            {
                var steam = game is null ? !OperatingSystem.IsWindows() || GameLocator.KnownToSteam() : IsSteam(game.Path);
                if (!started) { await Start(steam, game is not null, progress, token); started = true; }
                progress.Report(steam
                    ? new StepProgress("Steam bringt EFT auf den neuesten Stand", null, "danach geht es von selbst weiter")
                    : new StepProgress($"Bitte im BSG-Launcher anmelden und „{(game is null ? "Install" : "Update")}“ klicken", null, game is null ? "bei Steam gekauft? Dann dort installieren" : "danach geht es von selbst weiter"));
            }
            else progress.Report(new StepProgress("Warte auf den SPT-Patch für dein EFT", null, "dauert nach einem EFT-Update bis zu 24 Stunden"));

            await Task.Delay(Poll, token);
            if (DateTimeOffset.UtcNow - checkedAt < PatchPoll) continue;
            checkedAt = DateTimeOffset.UtcNow;
            try { patches = await ReleaseService.Patches(token); } catch (HideoutException) { /* kurz offline, der alte Stand reicht */ }
        }
    }

    /// <summary>Der von Hand gewählte Ordner zuerst. Aktualisiert der Launcher einen anderen, gilt der.</summary>
    private static List<GameInstall> Candidates(string? preferred) => new[] { GameLocator.Find(preferred), GameLocator.Find() }.OfType<GameInstall>().DistinctBy(game => game.Path).ToList();

    internal static (GameInstall? Game, HideoutException? Problem) Pick(IReadOnlyList<GameInstall> games, IReadOnlyList<SptPatch> patches, int build)
    {
        (GameInstall?, HideoutException?) first = (null, null);
        foreach (var game in games)
        {
            try { ReleaseService.Route(patches, game.Build, build); return (game, null); }
            catch (HideoutException ex) { if (first.Item1 is null) first = (game, ex); }
        }
        return first;
    }

    public static bool IsSteam(string path) => path.Replace('\\', '/').Contains("/steamapps/", StringComparison.OrdinalIgnoreCase);

    private static async Task Start(bool steam, bool installed, IProgress<StepProgress> progress, CancellationToken token)
    {
        if (!steam)
        {
            if (LauncherExe() is null) await InstallLauncher(progress, token);
            var launcher = LauncherExe() ?? throw new HideoutException("Der BSG-Launcher wurde installiert, ist aber nicht auffindbar. Bitte einmal von Hand öffnen und EFT installieren.");
            Open(launcher, Path.GetDirectoryName(launcher)!);
            return;
        }
        if (!GameLocator.HasSteam())
        {
            if (OperatingSystem.IsWindows()) throw new HideoutException("Dein EFT stammt von Steam, aber Steam fehlt. Bitte Steam installieren.");
            progress.Report(new StepProgress("Steam installieren"));
            await SystemSetup.LinuxPackage("steam");
        }
        // validate holt auch ausstehende Updates, ohne das Spiel zu starten
        Open($"steam://{(installed ? "validate" : "install")}/{GameLocator.SteamAppId}", null);
    }

    /// <summary>Holt den Launcher direkt von BSG. Ausgeführt wird er nur mit gültiger Signatur von Battlestate Games.</summary>
    private static async Task InstallLauncher(IProgress<StepProgress> progress, CancellationToken token)
    {
        var setup = Path.Combine(AppPaths.Cache, "BsgLauncher-Setup.exe");
        File.Delete(setup);
        await Net.Download([LauncherDownload], setup, null, progress, "BSG-Launcher laden", token);
        try
        {
            if (!await SystemSetup.SignedBy(setup, "BATTLESTATE GAMES LIMITED")) throw new HideoutException("Die Signatur des BSG-Launchers ist ungültig, er wurde nicht ausgeführt");
            progress.Report(new StepProgress("BSG-Launcher installieren"));
            await Elevated.Run([[setup, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-"]]);
        }
        finally { File.Delete(setup); }
    }

    /// <summary>SPT sucht das Original über die Registry. Zeigt der Eintrag ins Leere, wird er repariert.</summary>
    private static async Task Register(GameInstall game)
    {
        if (!OperatingSystem.IsWindows() || IsSteam(game.Path)) return;
        // Aktiver Client-Marker ist eine bewusste Wahl: Er wird nicht durch den echten Eintrag ersetzt.
        if (ClientMarker.Inspect(game.Path).Kind == ClientMarkerKind.Marker) return;
        if (GameLocator.RegisteredPath() is { } path && GameLocator.Inspect(path, "") is not null) return;
        await GameLocator.RepairRegistry(game);
    }

    private static bool LauncherRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var running = Process.GetProcessesByName("BsgLauncher");
        foreach (var process in running) process.Dispose();
        return running.Length > 0;
    }

    /// <summary>Fingerabdruck von Spiel und Download-Ordner des Launchers, ändert sich mit jeder geschriebenen Datei.</summary>
    private static (int, long, DateTime) Snapshot(string game)
    {
        var (count, size, newest) = (0, 0L, DateTime.MinValue);
        var folders = new[] { game, LauncherExe() is { } exe ? Path.Combine(Path.GetDirectoryName(exe)!, "Temp") : "" };
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in folders.Where(Directory.Exists).SelectMany(folder => new DirectoryInfo(folder).EnumerateFiles("*", options)))
        {
            try { (count, size) = (count + 1, size + file.Length); if (file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc; }
            catch (IOException) { /* gerade gelöscht, der nächste Durchlauf sieht es */ }
        }
        return (count, size, newest);
    }

    private static void Open(string target, string? folder)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = folder ?? "" }); }
        catch (System.ComponentModel.Win32Exception ex) { throw new HideoutException($"{(folder is null ? "Steam" : "Der BSG-Launcher")} ließ sich nicht starten: {ex.Message}", ex); }
    }

    private static string? LauncherExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        // Über den Namen statt der Kennung, die kann sich mit einer neuen Launcher-Version ändern
        foreach (var (hive, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\"), (Registry.LocalMachine, @"SOFTWARE\"), (Registry.CurrentUser, @"SOFTWARE\") })
        {
            using var list = hive.OpenSubKey(path + @"Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var key = list!.OpenSubKey(name);
                if (key?.GetValue("DisplayName") is string title && title.StartsWith("Battlestate Games Launcher", StringComparison.OrdinalIgnoreCase)
                    && key.GetValue("InstallLocation") is string folder && Path.Combine(folder, "BsgLauncher.exe") is var exe && File.Exists(exe)) return exe;
            }
        }
        return null;
    }

    /// <summary>Was Steam oder der Launcher gerade am Spiel tut, null bei Ruhe. Währenddessen darf niemand die Dateien kopieren.</summary>
    private static string? Phase()
    {
        if (GameLocator.SteamFlags().Any(SteamBusy)) return "Steam aktualisiert EFT";
        // Nach einem Absturz bliebe der letzte Zustand sonst für immer stehen
        if (!LauncherRunning()) return null;
        try
        {
            var logs = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Battlestate Games", "BsgLauncher", "Logs"));
            // Um Mitternacht beginnt eine neue Datei, der Zustand steht dann noch in der vorigen
            return logs.Exists ? LauncherPhase(logs.GetFiles("BSG_Launcher_*.log").OrderBy(file => file.LastWriteTimeUtc).TakeLast(2).SelectMany(Lines)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static IEnumerable<string> Lines(FileInfo log)
    {
        using var reader = new StreamReader(new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>Letzter Zustand aus dem Launcher-Log, etwa „Update state changed. eft.live: Idle -> DownloadingUpdate“. Ein Neustart setzt ihn zurück.</summary>
    internal static string? LauncherPhase(IEnumerable<string> lines)
    {
        string? state = null;
        foreach (var line in lines)
        {
            if (line.Contains("Launcher installation location:")) state = null;
            else if (line.Contains("Update state changed. eft.") && Regex.Match(line, @"-> (\w+)") is { Success: true } match) state = match.Groups[1].Value;
        }
        return state switch
        {
            null or "Idle" => null,
            "CheckingForUpdate" => "BSG-Launcher sucht nach Updates",
            "DownloadingUpdate" => "BSG-Launcher lädt das EFT-Update",
            "ConsistencyChecking" => "BSG-Launcher prüft die Spieldateien",
            "InstallingUpdate" => "BSG-Launcher installiert das EFT-Update",
            _ => "BSG-Launcher arbeitet an EFT",
        };
    }

    // Läuft, gestartet, reserviert, lädt, bereitstellen, übernehmen. „Update nötig“ allein zählt nicht.
    internal static bool SteamBusy(int flags) => (flags & (0x100 | 0x400 | 0x80000 | 0x100000 | 0x200000 | 0x400000)) != 0;
}

/// <summary>Meldet Ruhe, sobald sich ein Wert lange genug nicht geändert hat.</summary>
internal sealed class QuietTimer(TimeSpan needed)
{
    private (object Value, DateTimeOffset Since)? _last;
    public void Reset() => _last = null;
    public bool Settled(object value, DateTimeOffset now)
    {
        if (_last is not { } last || !last.Value.Equals(value)) { _last = (value, now); return false; }
        return now - last.Since >= needed;
    }
}
