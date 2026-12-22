using Microsoft.Win32;

namespace Hideout.Core;

/// <summary>Was der SPT-Launcher bei der Client-Prüfung sieht.</summary>
public enum ClientMarkerKind
{
    /// <summary>Kein Registry-Eintrag, kein Marker.</summary>
    Missing,
    /// <summary>Eintrag vorhanden, aber es fehlen Dateien, die der Launcher verlangt.</summary>
    Incomplete,
    /// <summary>Echter, vollständiger Client (etwa mit EscapeFromTarkov_Data).</summary>
    Official,
    /// <summary>Platzhalter-Marker von Hideout Control.</summary>
    Marker,
    /// <summary>Eintrag zeigt in den SPT-Ordner: Der Launcher würde dort SPT-Dateien löschen.</summary>
    Danger,
}

public sealed record ClientMarkerStatus(ClientMarkerKind Kind, string? InstallLocation, IReadOnlyList<string> MissingFiles, string RegistryKey);

/// <summary>
/// Umgeht die Prüfung des SPT-Lauchers auf ein lokal installiertes Original-EFT, ohne eine
/// einzige Spieldatei zu berühren. Der Launcher (sp-tarkov/launcher, ValidationUtil.cs) prüft
/// nur die Existenz: HKLM-Uninstall-Schlüssel EscapeFromTarkov mit InstallLocation plus die
/// Dateien BattlEye\BEClient_x64.dll, BattlEye\BEService_x64.dll, ConsistencyInfo,
/// Uninstall.exe, UnityCrashHandler64.exe (neuere Builds verlangen zusätzlich „build“).
/// Inhalt wird nie gelesen. Der Marker ersetzt keine Lizenz – Voraussetzung bleibt ein
/// gekaufter EFT-Account, die SPT-Kopie selbst wurde aus dem Original erstellt.
/// <para>Ursprung: Hideout-Workbench, commands/prepare.ps1. Sicherheit: GameStarter.
/// IsInstalledInLive() löscht SPT-Dateien im InstallLocation-Ordner, deshalb darf der
/// Marker-Ordner nie mit dem SPT-Ordner überlappen.</para>
/// </summary>
public static class ClientMarker
{
    /// <summary>Dateien, deren bloße Existenz der Launcher verlangt. „build“ gilt für neuere Builds.</summary>
    public static readonly string[] Files =
    [
        Path.Combine("BattlEye", "BEClient_x64.dll"), Path.Combine("BattlEye", "BEService_x64.dll"),
        "ConsistencyInfo", "Uninstall.exe", "UnityCrashHandler64.exe", "build",
    ];

    public const string ManifestName = "Hideout-Control.marker.json";
    private const string Placeholder = "Hideout Control client presence marker - Platzhalter, enthaelt keinen Spielinhalt.";
    private const long OwnFileMaxBytes = 4 << 10;

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HideoutControl", "ClientMarker");

    public static string ResolvePath(AppSettings? settings) =>
        string.IsNullOrWhiteSpace(settings?.ClientMarkerPath) ? DefaultPath() : Path.GetFullPath(settings.ClientMarkerPath.Trim());

    /// <summary>Wahr, wenn der eine Ordner der andere ist oder in ihm liegt (entweder Richtung).</summary>
    public static bool Overlaps(string a, string b)
    {
        // Verzeichnis-Trennzeichen vereinheitlichen, damit die Prüfung auch auf Linux (Tests) gilt
        string Norm(string path) => path.Replace('\\', '/').TrimEnd('/');
        var left = Norm(a); var right = Norm(b);
        return left.Equals(right, StringComparison.OrdinalIgnoreCase)
            || left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase)
            || right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Klassifiziert den Registry-Eintrag, ohne etwas zu ändern. <paramref name="registeredPath"/>
    /// kann übergeben werden (Tests); sonst wird er unter Windows aus der Registry gelesen.
    /// <paramref name="installRoot"/> null überspringt nur die Gefahrenprüfung gegen den SPT-Ordner.
    /// </summary>
    public static ClientMarkerStatus Inspect(string? installRoot, string? registeredPath = null)
    {
        var key = GameLocator.BsgKey;
        var location = registeredPath is null ? GameLocator.RegisteredPath() : string.IsNullOrWhiteSpace(registeredPath) ? null : registeredPath.Trim();
        if (location is null) return new ClientMarkerStatus(ClientMarkerKind.Missing, null, [], key);
        if (installRoot is not null && Overlaps(location, installRoot))
            return new ClientMarkerStatus(ClientMarkerKind.Danger, location, [], key);
        if (!Directory.Exists(location))
            return new ClientMarkerStatus(ClientMarkerKind.Incomplete, location, Files, key);
        var missing = Files.Where(file => !File.Exists(Path.Combine(location, file))).ToList();
        if (missing.Count > 0) return new ClientMarkerStatus(ClientMarkerKind.Incomplete, location, missing, key);
        var isMarker = File.Exists(Path.Combine(location, ManifestName)) && !Directory.Exists(Path.Combine(location, "EscapeFromTarkov_Data"));
        return new ClientMarkerStatus(isMarker ? ClientMarkerKind.Marker : ClientMarkerKind.Official, location, [], key);
    }

    /// <summary>
    /// Legt fehlende Platzhalter an, überschreibt vorhandene Dateien nie und schreibt unser
    /// Manifest. Rein lokale Dateioperation, kein Registry-Zugriff – deshalb testbar.
    /// </summary>
    public static void EnsureFiles(string directory)
    {
        foreach (var relative in Files)
        {
            var path = Path.Combine(directory, relative);
            if (File.Exists(path)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Placeholder + Environment.NewLine);
        }
        CoreJson.Save(Path.Combine(directory, ManifestName), new Dictionary<string, object>
        {
            ["tool"] = "Hideout Control",
            ["purpose"] = "Presence marker for the SPT launcher client check (ValidationUtil); files contain no game content.",
            ["created"] = DateTimeOffset.UtcNow.ToString("o"),
            ["note"] = "Assumes a legitimate EFT ownership (BSG account). An official client would leave real files with these names here.",
            ["files"] = Files,
        });
    }

    /// <summary>
    /// Anlegen oder ergänzen: echter Client wird nicht angefasst, ein Marker nur aufgefüllt.
    /// Ohne Eintrag entsteht ein Marker-Ordner und der Registry-Zeiger darauf (Admin nötig).
    /// Wirft bei Gefahr (Eintrag im SPT-Ordner) oder wenn der Marker-Ordner überlappt.
    /// </summary>
    public static async Task<ClientMarkerStatus> Apply(string installRoot, AppSettings? settings = null, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) throw new HideoutException("Der Client-Marker ist nur unter Windows nötig, die Prüfung läuft über die Registry.");
        token.ThrowIfCancellationRequested();
        var markerPath = ResolvePath(settings);
        if (Overlaps(markerPath, installRoot))
            throw new HideoutException($"Der Marker-Ordner {markerPath} darf nicht mit dem SPT-Ordner {installRoot} überlappen: Der Launcher löscht SPT-Dateien im InstallLocation-Ordner.");
        var status = Inspect(installRoot);
        switch (status.Kind)
        {
            case ClientMarkerKind.Official:
                progress?.Report(new StepProgress("Client-Marker", null, $"Offizieller Client registriert: {status.InstallLocation}"));
                return status;
            case ClientMarkerKind.Danger:
                throw new HideoutException($"Der Registry-Eintrag zeigt in den SPT-Ordner ({status.InstallLocation}). Der Launcher würde SPT-Dateien dort löschen. Bitte zuerst unter „Spielen“ den Marker entfernen.");
            case ClientMarkerKind.Incomplete:
                progress?.Report(new StepProgress("Client-Marker", null, $"Fehlende Dateien ergänzen: {string.Join(", ", status.MissingFiles)}"));
                EnsureFiles(status.InstallLocation!);
                return Inspect(installRoot);
            case ClientMarkerKind.Marker:
                if (status.MissingFiles.Count > 0)
                {
                    progress?.Report(new StepProgress("Client-Marker", null, "Marker auffüllen"));
                    EnsureFiles(status.InstallLocation!);
                    return Inspect(installRoot);
                }
                progress?.Report(new StepProgress("Client-Marker", null, $"Marker aktiv: {status.InstallLocation}"));
                return status;
            default: // Missing
                progress?.Report(new StepProgress("Client-Marker", null, $"Marker anlegen: {markerPath}"));
                EnsureFiles(markerPath);
                await SetRegistryValue(markerPath, token);
                return Inspect(installRoot);
        }
    }

    /// <summary>Entfernt nur das eigene: Marker-Ordner samt Eintrag, bei echtem Client nur unsere Platzhalter.</summary>
    public static async Task Remove(string installRoot, AppSettings? settings = null, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) throw new HideoutException("Der Client-Marker ist nur unter Windows nötig, die Prüfung läuft über die Registry.");
        token.ThrowIfCancellationRequested();
        var status = Inspect(installRoot);
        progress?.Report(new StepProgress("Client-Marker entfernen", null, status.Kind.ToString()));
        switch (status.Kind)
        {
            case ClientMarkerKind.Missing:
                return;
            case ClientMarkerKind.Official:
                StripOwnPlaceholders(status.InstallLocation!);
                return; // Registry-Eintrag bleibt: er gehört dem echten Client
            case ClientMarkerKind.Danger:
                await DeleteRegistryValue(token);
                return; // Ordner selbst bleibt unangetastet
        }
        // Marker oder unvollständiger Marker mit unserem Manifest: Eintrag und Ordner entfernen.
        var own = status.Kind == ClientMarkerKind.Marker || File.Exists(Path.Combine(status.InstallLocation!, ManifestName));
        await DeleteRegistryValue(token);
        if (!own) return;
        if (status.InstallLocation is { } folder && Directory.Exists(folder))
        {
            // Nur löschen, was wir angelegt haben: Manifest + kleine Platzhalter, Rest (falls vorhanden) bleibt.
            if (File.Exists(Path.Combine(folder, ManifestName)) && !Directory.Exists(Path.Combine(folder, "EscapeFromTarkov_Data")))
            {
                foreach (var relative in Files.Concat([ManifestName]))
                {
                    var path = Path.Combine(folder, relative);
                    if (IsOwnPlaceholder(path)) File.Delete(path);
                }
                StripOwnPlaceholders(Path.Combine(folder, "BattlEye"));
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
        }
    }

    /// <summary>Entfernt aus einem Ordner nur unsere kleinen Platzhalterdateien und das Manifest.</summary>
    public static int StripOwnPlaceholders(string directory)
    {
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToList())
            if (IsOwnPlaceholder(path)) { File.Delete(path); removed++; }
        return removed;
    }

    /// <summary>Geprüft wie in Hideout-Workbench: klein und mit unserem Text, damit echte Dateien nie gelöscht werden.</summary>
    public static bool IsOwnPlaceholder(string path)
    {
        try
        {
            if (new FileInfo(path).Length > OwnFileMaxBytes) return false;
            var first = File.ReadLines(path).FirstOrDefault() ?? "";
            if (Path.GetFileName(path) == ManifestName)
            {
                var content = File.ReadAllText(path);
                return content.Contains("\"tool\"", StringComparison.Ordinal) && content.Contains("Hideout Control", StringComparison.Ordinal);
            }
            return first.Contains("Hideout Control client presence marker", StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
    }

    private static async Task SetRegistryValue(string value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await Elevated.Run([[ "reg.exe", "add", $@"HKLM\{GameLocator.BsgKey}", "/v", "InstallLocation", "/t", "REG_SZ", "/d", value, "/f" ]]);
    }

    private static async Task DeleteRegistryValue(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await Elevated.Run([[ "reg.exe", "delete", $@"HKLM\{GameLocator.BsgKey}", "/v", "InstallLocation", "/f" ]]);
        if (RegistryKeyEmpty()) await Elevated.Run([[ "reg.exe", "delete", $@"HKLM\{GameLocator.BsgKey}", "/f" ]]);
    }

    private static bool RegistryKeyEmpty()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.LocalMachine.OpenSubKey(GameLocator.BsgKey);
        return key is not null && key.GetValueNames().Length == 0;
    }
}
