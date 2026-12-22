using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Hideout.Core;

public sealed record GameInstall(string Path, int Build, string Version, string Source);

/// <summary>Findet das gekaufte EFT. SPT kopiert daraus das Spiel, ohne echte Installation geht es nicht.</summary>
public static class GameLocator
{
    public const string BsgKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\EscapeFromTarkov";
    internal const string SteamAppId = "3932890";

    public static GameInstall? Find(string? preferred = null)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && Inspect(preferred, "Ausgewählt") is { } chosen) return chosen;
        foreach (var steam in SteamRoots())
            foreach (var library in VdfValues(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "path"))
            {
                var name = VdfValues(Path.Combine(library, "steamapps", $"appmanifest_{SteamAppId}.acf"), "installdir").FirstOrDefault();
                if (name is null) continue;
                var folder = Path.Combine(library, "steamapps", "common", name);
                if (Inspect(Path.Combine(folder, "build"), "Steam") is { } build) return build;
                if (Inspect(folder, "Steam") is { } plain) return plain;
            }
        return RegisteredPath() is { } path ? Inspect(path, "BSG-Launcher") : null;
    }

    internal static bool HasSteam() => SteamRoots().Any(Directory.Exists);

    /// <summary>EFT ist über Steam installiert oder lief dort schon. Steam allein sagt nichts darüber, wo EFT gekauft wurde.</summary>
    internal static bool KnownToSteam() => SteamFlags().Count > 0 || SteamRoots().Select(steam => Path.Combine(steam, "userdata")).Where(Directory.Exists).SelectMany(Directory.GetDirectories)
        .Select(user => Path.Combine(user, "config", "localconfig.vdf")).Any(file => File.Exists(file) && File.ReadLines(file).Any(line => line.Trim() == $"\"{SteamAppId}\""));

    internal static List<int> SteamFlags() => SteamRoots().SelectMany(steam => VdfValues(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "path"))
        .SelectMany(library => VdfValues(Path.Combine(library, "steamapps", $"appmanifest_{SteamAppId}.acf"), "StateFlags"))
        .Select(value => int.TryParse(value, out var flags) ? flags : 0).ToList();

    public static string? RegisteredPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.LocalMachine.OpenSubKey(BsgKey);
        return key?.GetValue("InstallLocation") as string;
    }

    /// <summary>Liefert nur bei einem vollständigen Spiel ein Ergebnis, Platzhalterdateien reichen nicht.</summary>
    public static GameInstall? Inspect(string path, string source)
    {
        try
        {
            path = Path.GetFullPath(path);
            var exe = new FileInfo(Path.Combine(path, "EscapeFromTarkov.exe"));
            var player = new FileInfo(Path.Combine(path, "UnityPlayer.dll"));
            var info = Path.Combine(path, "ConsistencyInfo");
            if (!exe.Exists || exe.Length < 100_000 || !player.Exists || player.Length < 1_000_000 || !Directory.Exists(Path.Combine(path, "EscapeFromTarkov_Data")) || !File.Exists(info)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(info));
            var version = document.RootElement.GetProperty("Version").GetString() ?? "";
            return int.TryParse(version.Split('.')[^1], out var build) ? new GameInstall(path, build, version, source) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Trägt eine vorhandene, vollständige Installation wieder in die Registry ein, etwa nach einer Windows-Neuinstallation.</summary>
    public static async Task RepairRegistry(GameInstall game)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (Inspect(game.Path, game.Source) is null) throw new HideoutException("Der Ordner enthält kein vollständiges EFT");
        await Elevated.Run([["reg.exe", "add", $@"HKLM\{BsgKey}", "/v", "InstallLocation", "/t", "REG_SZ", "/d", game.Path, "/f"]]);
    }

    private static IEnumerable<string> SteamRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (key?.GetValue("InstallPath") is string path) yield return path;
            yield break;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var folder in new[] { ".local/share/Steam", ".steam/steam", ".var/app/com.valvesoftware.Steam/.local/share/Steam", "snap/steam/common/.local/share/Steam" })
            yield return Path.Combine(home, folder);
    }

    internal static List<string> VdfValues(string file, string field) => !File.Exists(file) ? [] :
        File.ReadLines(file).Select(line => Regex.Match(line, $"\"{field}\"\\s+\"(.*)\"")).Where(match => match.Success).Select(match => match.Groups[1].Value.Replace(@"\\", @"\")).ToList();
}

/// <summary>Führt einzelne Befehle mit Administratorrechten aus, statt die ganze App erhöht zu starten.</summary>
public static class Elevated
{
    public static async Task Run(IReadOnlyList<string[]> commands)
    {
        foreach (var command in commands)
        {
            var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? command[0] : "pkexec") { UseShellExecute = OperatingSystem.IsWindows(), WindowStyle = ProcessWindowStyle.Hidden };
            if (OperatingSystem.IsWindows()) start.Verb = "runas";
            foreach (var argument in OperatingSystem.IsWindows() ? command[1..] : command) start.ArgumentList.Add(argument);
            try
            {
                using var process = Process.Start(start) ?? throw new HideoutException($"{command[0]} startet nicht");
                await process.WaitForExitAsync();
                if (process.ExitCode is not (0 or 3010 or 1638)) throw new HideoutException($"{command[0]} endete mit Code {process.ExitCode}");
            }
            catch (System.ComponentModel.Win32Exception ex) { throw new HideoutException("Die Administratorrechte wurden nicht erteilt", ex); }
        }
    }
}
