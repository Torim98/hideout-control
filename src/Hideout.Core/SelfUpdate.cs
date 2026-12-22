using System.Text.Json.Serialization;

namespace Hideout.Core;

internal sealed record GitHubAsset(string Name, [property: JsonPropertyName("browser_download_url")] string Url, string? Digest);
internal sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string Tag, List<GitHubAsset> Assets);

/// <summary>Holt neue Versionen aus den GitHub-Releases und tauscht die eigene Programmdatei aus.</summary>
public static class SelfUpdate
{
    private const string Latest = "https://api.github.com/repos/Torim98/hideout-control/releases/latest";
    private static string AssetName => OperatingSystem.IsWindows() ? "HideoutControl.exe" : "HideoutControl-linux-x64";

    public static async Task<string?> Newer(CancellationToken token = default)
    {
        var release = await Net.GetJson<GitHubRelease>(Latest, token);
        var current = typeof(SelfUpdate).Assembly.GetName().Version!;
        return Version.TryParse(release.Tag.TrimStart('v'), out var latest) && latest > new Version(current.Major, current.Minor, current.Build) ? release.Tag : null;
    }

    public static async Task Apply(IProgress<StepProgress> progress, CancellationToken token = default)
    {
        var program = Environment.ProcessPath ?? throw new HideoutException("Programmdatei nicht gefunden");
        if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new HideoutException("Im Entwicklungsmodus nicht möglich");
        var release = await Net.GetJson<GitHubRelease>(Latest, token);
        var asset = release.Assets.Find(asset => asset.Name == AssetName) ?? throw new HideoutException("Für dein System gibt es in diesem Release keine Datei");
        if (asset.Digest?.StartsWith("sha256:") != true) throw new HideoutException("Das Release hat keine Prüfsumme und wird nicht installiert");
        var download = Path.Combine(AppPaths.Cache, $"{release.Tag}-{asset.Name}");
        await Net.Download([asset.Url], download, path => Hashes.IsSha256(path, asset.Digest[7..]), progress, $"Version {release.Tag} laden", token);
        // Ein laufendes Programm lässt sich unter Windows umbenennen, aber nicht überschreiben
        var old = program + ".alt";
        File.Move(program, old, true);
        try { File.Copy(download, program); }
        catch { File.Move(old, program, true); throw; }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    public static void CleanUp()
    {
        try { if (Environment.ProcessPath is { } program) File.Delete(program + ".alt"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
