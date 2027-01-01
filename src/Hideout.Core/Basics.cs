using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hideout.Core;

/// <summary>Fehler mit einer Meldung, die der Nutzer direkt lesen soll.</summary>
public class HideoutException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Der Anbieter bremst. Weitere Versuche vor Ablauf der Pause wären unhöflich und zwecklos.</summary>
public sealed class RateLimitException(string host, TimeSpan wait) : HideoutException($"{host} begrenzt gerade die Abfragen, ab {DateTime.Now + wait:HH:mm} Uhr geht es weiter")
{
    public TimeSpan Wait { get; } = wait;
}

public readonly record struct StepProgress(string Step, double? Percent = null, string? Detail = null);

public static class CoreJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };

    public static T? Load<T>(string path) where T : class => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, true);
    }
}

public static class AppPaths
{
    public static string Root { get; } = Environment.GetEnvironmentVariable("HIDEOUT_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HideoutControl");
    public static string Cache => Directory.CreateDirectory(Path.Combine(Root, "cache")).FullName;
    public static string Settings => Path.Combine(Root, "settings.json");
}

/// <summary>Einstellungen dieses Rechners.</summary>
public sealed record AppSettings
{
    public string? Role { get; init; }
    public string? HostRoot { get; init; }
    public string? PlayerRoot { get; init; }
    public string? GamePath { get; init; }
    /// <summary>Gewählter Zielordner einer noch nicht fertigen Installation. Danach gelten HostRoot und PlayerRoot.</summary>
    public string? TargetFolder { get; init; }
    /// <summary>Gewählte SPT-Version einer noch nicht fertigen Installation, null heißt empfohlene.</summary>
    public string? ChosenSpt { get; init; }
    /// <summary>Optionale Client-Präsenz-Marker: Der SPT-Launcher sieht ein lokales EFT, ohne dass eine Originalinstallation nötig ist.</summary>
    public bool UseClientMarker { get; init; }
    /// <summary>Marker-Ordner, Standard: %ProgramData%\HideoutControl\ClientMarker.</summary>
    public string? ClientMarkerPath { get; init; }
    public string? BackupRoot { get; init; }
    /// <summary>Ziel der Vollsicherung, null heißt beim ersten Mal fragen.</summary>
    public string? FullBackupRoot { get; init; }
    /// <summary>Ordner des Mod-Archivs, auch auf mehreren Platten. Neues landet im ersten.</summary>
    public List<string> ArchiveRoots { get; init; } = [];
    public string? Invite { get; init; }
    /// <summary>Adresse, unter der Mitspieler den Server erreichen, etwa die ZeroTier-IP.</summary>
    public string? PublicAddress { get; init; }
    public int Port { get; init; } = 6969;
    public string TargetSpt { get; init; } = "5.0.0";
    public int KeepBackups { get; init; } = 20;
    /// <summary>Anmeldungen dieses PCs an geschützten Profilen, nach Profilkennung.</summary>
    public Dictionary<string, string> ProfileTokens { get; init; } = [];

    /// <summary>Alle Ordner des Archivs. Der Ordner der Vollsicherungen gehört immer dazu.</summary>
    public List<string> ArchiveFolders() => [.. ArchiveRoots.Concat(FullBackupRoot is { } full ? [full] : []).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static AppSettings Load()
    {
        try { return CoreJson.Load<AppSettings>(AppPaths.Settings) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    }

    public void Save() => CoreJson.Save(AppPaths.Settings, this);
}

public static class Net
{
    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("hideout-control/0.1");
        return client;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> Limits = new();

    /// <summary>Solange ein Anbieter um Pause bittet, geht keine Anfrage mehr an ihn raus.</summary>
    internal static void ThrowIfLimited(string url)
    {
        var host = new Uri(url).Host;
        if (Limits.TryGetValue(host, out var until) && until - DateTime.UtcNow is var wait && wait > TimeSpan.Zero) throw new RateLimitException(host, wait);
    }

    private static TimeSpan Limited(HttpResponseMessage response, TimeSpan fallback)
    {
        var wait = response.Headers.RetryAfter is { } retry ? retry.Delta ?? (retry.Date - DateTimeOffset.UtcNow) ?? fallback : fallback;
        if (response.RequestMessage?.RequestUri?.Host is { } host && wait > TimeSpan.FromSeconds(30)) Limits[host] = DateTime.UtcNow + wait;
        return wait;
    }

    public static async Task<T> GetJson<T>(string url, CancellationToken token = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            ThrowIfLimited(url);
            using var response = await Client.GetAsync(url, timeout.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var wait = Limited(response, TimeSpan.FromSeconds(5 * (attempt + 1)));
                // Kurze Pausen fallen nicht auf, bei langen soll niemand vor einer stehenden Anzeige sitzen
                if (attempt >= 4 || wait > TimeSpan.FromSeconds(30)) throw new RateLimitException(new Uri(url).Host, wait);
                await Task.Delay(wait, token);
                continue;
            }
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return await JsonSerializer.DeserializeAsync<T>(stream, CoreJson.Options, timeout.Token) ?? throw new HideoutException($"Leere Antwort von {new Uri(url).Host}");
        }
    }

    /// <summary>Lädt in eine Zwischendatei, setzt Abbrüche fort und gibt die Datei erst nach bestandener Prüfung frei.</summary>
    public static async Task Download(IReadOnlyList<string> mirrors, string target, Func<string, bool>? verify, IProgress<StepProgress>? progress,
        string label, CancellationToken token = default)
    {
        if (File.Exists(target) && (verify is null || verify(target))) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var part = target + ".part";
        // Liegt die Datei geprüft im eigenen Archiv, braucht es keinen Server
        if (verify is not null && ModArchive.Current?.FindPackage(Path.GetFileName(target)) is { } local && !Path.GetFullPath(local).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(new StepProgress(label, null, "aus dem Archiv"));
            if (await Task.Run(() => verify(local), token)) { await Task.Run(() => File.Copy(local, part, true), token); File.Move(part, target, true); return; }
        }
        Exception? last = null;
        foreach (var url in mirrors.SelectMany(mirror => new[] { mirror, mirror }))
        {
            try
            {
                await DownloadOnce(url, part, progress, label, token);
                if (verify is null || verify(part)) { File.Move(part, target, true); return; }
                last = new HideoutException($"{label}: Die geladene Datei ist beschädigt");
                File.Delete(part);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !token.IsCancellationRequested)) { last = ex; }
        }
        throw new HideoutException($"{label} konnte nicht geladen werden: {last?.Message}", last);
    }

    private static async Task DownloadOnce(string url, string part, IProgress<StepProgress>? progress, string label, CancellationToken token)
    {
        ThrowIfLimited(url);
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) { File.Delete(part); throw new IOException("Teildatei passt nicht mehr"); }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new RateLimitException(response.RequestMessage?.RequestUri?.Host ?? "Der Anbieter", Limited(response, TimeSpan.FromMinutes(1)));
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent) have = 0;

        var total = response.Content.Headers.ContentLength is { } length ? length + have : (long?)null;
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var file = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var buffer = new byte[1 << 18];
        var clock = Stopwatch.StartNew();
        var last = TimeSpan.Zero;
        long done = have;
        while (true)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            stall.CancelAfter(TimeSpan.FromSeconds(45));
            var read = await source.ReadAsync(buffer, stall.Token);
            if (read == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), token);
            done += read;
            if (clock.Elapsed - last < TimeSpan.FromMilliseconds(200)) continue;
            last = clock.Elapsed;
            progress?.Report(new StepProgress(label, total > 0 ? done * 100.0 / total : null, $"{Text.Size(done)}{(total > 0 ? " von " + Text.Size(total.Value) : "")} · {Text.Size((long)((done - have) / clock.Elapsed.TotalSeconds))}/s"));
        }
        if (total is not null && done != total) throw new IOException("Verbindung vorzeitig beendet");
    }
}

public static class Hashes
{
    public static string Sha256(string path) { using var stream = Open(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    public static bool IsSha256(string path, string hex) => Sha256(path).Equals(hex, StringComparison.OrdinalIgnoreCase);
    // SPT veröffentlicht für seine Pakete nur MD5
    public static bool IsMd5(string path, string base64) { using var stream = Open(path); return Convert.ToBase64String(MD5.HashData(stream)) == base64; }
    // Große Blöcke, sonst bremst eine beschäftigte Festplatte auf ein Zehntel
    private static BufferedStream Open(string path) => new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan), 4 << 20);
}

public static class Text
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Max(0, bytes) / 1024.0:0} KB",
    };
}

/// <summary>Pfade innerhalb einer SPT-Installation.</summary>
public sealed record SptInstall(string Root)
{
    public string Runtime => Path.Combine(Root, "SPT_Runtime");
    public string User => Path.Combine(Runtime, "user");
    public string ServerMods => Path.Combine(User, "mods");
    public string Profiles => Path.Combine(User, "profiles");
    public string ServerExe => Path.Combine(Runtime, OperatingSystem.IsWindows() ? "SPT.Server.exe" : "SPT.Server.Linux");
    public string LauncherExe => Path.Combine(Runtime, OperatingSystem.IsWindows() ? "SPT.Launcher.exe" : "SPT.Launcher.Linux");
    public string GameExe => Path.Combine(Root, "EscapeFromTarkov.exe");
    public string ModRoot => Path.Combine(ServerMods, "HideoutControl");
    public string SyncRoot => Path.Combine(ModRoot, "sync");
    public string State => Path.Combine(User, "hideout-control");
    public string FikaConfig => Path.Combine(ServerMods, "fika-server", "assets", "configs", "fika.jsonc");
    public bool HasServer => File.Exists(ServerExe);
    public bool HasGame => File.Exists(GameExe);

    /// <summary>Versionen aus core.json, null bei unvollständiger Installation.</summary>
    public (string Spt, string Eft)? Version()
    {
        var core = Path.Combine(Runtime, "SPT_Data", "configs", "core.json");
        if (!File.Exists(core)) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(core), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var eft = document.RootElement.GetProperty("compatibleTarkovVersion").GetString() ?? "";
        var dll = Path.Combine(Runtime, "SPTarkov.Server.Core.dll");
        var spt = File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).ProductVersion?.Split('+', '-')[0] : null;
        return (spt ?? "?", eft);
    }
}

public static class SafePath
{
    /// <summary>Verhindert, dass ein Archiv oder Server über „..“, absolute Pfade oder Laufwerke aus dem Zielordner ausbricht.</summary>
    public static string Combine(string root, string relative)
    {
        var normalized = relative.Replace('\\', '/');
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.Contains(':') || normalized.Split('/').Any(part => part is ".." or "."))
            throw new HideoutException($"Unzulässiger Pfad: {relative}");
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : throw new HideoutException($"Unzulässiger Pfad: {relative}");
    }

    public static void DeleteEmptyParents(string file, string stopAt)
    {
        var stop = Path.GetFullPath(stopAt).TrimEnd(Path.DirectorySeparatorChar);
        for (var dir = Path.GetDirectoryName(file); dir is not null && dir.Length > stop.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir))
            Directory.Delete(dir);
    }
}
