using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Hideout.Core;

/// <summary>Das installierte EFT ist zu alt. Ein Update über Steam oder den BSG-Launcher behebt das.</summary>
public sealed class OutdatedGameException(string message) : HideoutException(message);

/// <summary>Bringt das Original-EFT auf einen brauchbaren Stand: Update anstoßen, abwarten, weitermachen.</summary>
public static class GameUpdater
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(3), PatchPoll = TimeSpan.FromMinutes(10);

    /// <summary>Kehrt erst zurück, wenn sich das EFT auf <paramref name="build"/> bringen lässt. Der Abbruch läuft über das Token.</summary>
    public static async Task<GameInstall> Ensure(string? preferred, int build, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var patches = await ReleaseService.Patches(token);
        var checkedAt = DateTimeOffset.UtcNow;
        var started = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (game, problem) = Pick(Candidates(preferred), patches, build);
            var phase = Phase();
            if (game is not null && problem is null && phase is null) return game;

            if (phase is not null) progress.Report(new StepProgress(phase, null, "danach geht es von selbst weiter"));
            else if (game is null || problem is OutdatedGameException)
            {
                var steam = game is null ? LauncherExe() is null : IsSteam(game.Path);
                if (!started) { Start(steam, game is not null); started = true; }
                progress.Report(steam
                    ? new StepProgress("Steam bringt EFT auf den neuesten Stand", null, "danach geht es von selbst weiter")
                    : new StepProgress($"Bitte im BSG-Launcher anmelden und „{(game is null ? "Install" : "Update")}“ klicken", null, "danach geht es von selbst weiter"));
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

    private static void Start(bool steam, bool installed)
    {
        if (!steam && LauncherExe() is { } launcher) { Open(launcher, Path.GetDirectoryName(launcher)!); return; }
        if (!steam || !GameLocator.HasSteam()) throw new HideoutException("Weder BSG-Launcher noch Steam gefunden. Bitte einen davon installieren, EFT muss gekauft sein.");
        // validate holt auch ausstehende Updates, ohne das Spiel zu starten
        Open($"steam://{(installed ? "validate" : "install")}/{GameLocator.SteamAppId}", null);
    }

    private static void Open(string target, string? folder)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = folder ?? "" }); }
        catch (System.ComponentModel.Win32Exception ex) { throw new HideoutException($"{(folder is null ? "Steam" : "Der BSG-Launcher")} ließ sich nicht starten: {ex.Message}", ex); }
    }

    private static string? LauncherExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{B0FDA062-7581-4D67-B085-C4E7C358037F}_is1");
        return key?.GetValue("InstallLocation") is string folder && Path.Combine(folder, "BsgLauncher.exe") is var exe && File.Exists(exe) ? exe : null;
    }

    /// <summary>Was Steam oder der Launcher gerade am Spiel tut, null bei Ruhe. Währenddessen darf niemand die Dateien kopieren.</summary>
    private static string? Phase()
    {
        if (GameLocator.SteamFlags().Any(SteamBusy)) return "Steam aktualisiert EFT";
        if (!OperatingSystem.IsWindows()) return null;
        var running = Process.GetProcessesByName("BsgLauncher");
        foreach (var process in running) process.Dispose();
        // Nach einem Absturz bliebe der letzte Zustand sonst für immer stehen
        if (running.Length == 0) return null;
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
