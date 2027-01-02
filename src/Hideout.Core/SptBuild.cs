using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hideout.Core;

/// <summary>SPT ersetzt Pakete auch ohne neue Versionsnummer. Unterscheiden lassen sie sich am Baudatum in der Server-DLL.</summary>
public static class SptBuild
{
    /// <summary>Bekannte Nachlieferungen: 5.0.1 vom 27.12.2026 wurde am Tag darauf ersetzt.</summary>
    private static readonly Dictionary<string, int> Reissued = new() { ["5.0.1"] = 20261228 };

    private sealed record Receipt(string? Hash, int? Build, bool Running);
    private static string ReceiptFile(SptInstall install) => Path.Combine(install.State, "spt-paket.json");
    private static Receipt? Load(SptInstall install) { try { return CoreJson.Load<Receipt>(ReceiptFile(install)); } catch (JsonException) { return null; } }

    /// <summary>Baudatum als Zahl, etwa 20261228.</summary>
    public static int? Of(SptInstall install) => Path.Combine(install.Runtime, "SPTarkov.Server.Core.dll") is var dll && File.Exists(dll) ? Read(FileVersionInfo.GetVersionInfo(dll).ProductVersion) : null;
    /// <param name="version">Zum Beispiel „5.0.1-RELEASE+e29211c.20261228.e29211…“.</param>
    public static int? Read(string? version) => Regex.Match(version ?? "", @"\+[0-9a-f]+\.(20\d{6})\.") is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;
    public static string Date(int build) => DateTime.TryParseExact(build.ToString(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToString("dd.MM.yyyy") : build.ToString();

    /// <summary>Gibt es für dieselbe Version eine neuere Ausgabe als die installierte?</summary>
    /// <param name="server">Baudatum des Servers, mit dem gespielt wird.</param>
    public static bool IsOutdated(SptInstall install, string? serverVersion = null, int? server = null, SptRelease? offered = null)
    {
        if (install.Version() is not { } own) return false;
        var receipt = Load(install);
        return receipt?.Running == true || IsOutdated(own.Spt, Of(install), serverVersion, server) || (receipt is { Hash: { } hash, Build: { } build } && build == Of(install) && offered?.FullVersion == own.Spt && Hash(offered) is { } now && now != hash);
    }

    internal static bool IsOutdated(string version, int? build, string? serverVersion, int? server) =>
        build is { } own && ((Reissued.TryGetValue(version, out var latest) && own < latest) || (serverVersion == version && server is { } host && own < host));

    private static string? Hash(SptRelease release) => release.Mirrors.FirstOrDefault(mirror => mirror.DownloadUrl is not null)?.Hash;

    /// <summary>Bricht das Entpacken ab, liegen alte und neue Dateien gemischt. Der Vermerk sorgt dafür, dass es beim nächsten Mal nachgeholt wird.</summary>
    internal static void Begin(SptInstall install) => CoreJson.Save(ReceiptFile(install), new Receipt(null, null, true));
    internal static void Finish(SptInstall install, SptRelease release) => CoreJson.Save(ReceiptFile(install), new Receipt(Hash(release), Of(install), false));

    /// <summary>Holt die aktuelle Ausgabe derselben Version. Liefert den Grund, falls es sie nicht mehr zu laden gibt, spielen geht dann trotzdem.</summary>
    public static async Task<string?> Refresh(SptInstall install, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        FullBackup.EnsureIdle("SPT wird gerade aktualisiert");
        var version = install.Version()?.Spt;
        SptRelease? release;
        try
        {
            release = (await ReleaseService.Releases(token)).Find(entry => entry.FullVersion == version);
            if (release is null) return $"SPT {version} wird nicht mehr angeboten";
            await SptInstaller.DownloadPackage(release, AppPaths.Cache, progress, token);
        }
        catch (HideoutException ex) { return ex.Message; }
        await SptInstaller.UpdateInPlace(install, release, progress, token);
        return null;
    }
}
