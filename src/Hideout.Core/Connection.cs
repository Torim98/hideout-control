using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Hideout.Shared;

namespace Hideout.Core;

/// <summary>
/// Alles, was ein Mitspieler zum Verbinden braucht. Der Zertifikat-Fingerabdruck stellt sicher, dass Mods wirklich vom
/// Server des Hosts kommen, denn SPT nutzt ein selbstsigniertes Zertifikat.
/// </summary>
/// <param name="Network">ZeroTier-Netzwerk des Servers, null ohne ZeroTier und in alten Codes.</param>
public sealed record Invite(string Name, string Url, string Key, string Fingerprint, string? Network = null)
{
    private const string Prefix = "HC1-";

    public string Encode() => Prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static Invite Decode(string? code)
    {
        try
        {
            code = string.Concat((code ?? "").Where(c => !char.IsWhiteSpace(c)));
            if (!code.StartsWith(Prefix)) throw new FormatException();
            var body = code[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            var invite = JsonSerializer.Deserialize<Invite>(Convert.FromBase64String(body.PadRight((body.Length + 3) / 4 * 4, '='))) ?? throw new FormatException();
            if (!Uri.TryCreate(invite.Url, UriKind.Absolute, out var url) || url.Scheme != "https" || invite.Fingerprint.Length != 64 || invite.Network is not null && !ZeroTier.IsNetworkId(invite.Network)) throw new FormatException();
            return invite;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or NullReferenceException) { throw new HideoutException("Der Einladungscode ist unvollständig oder ungültig"); }
    }
}

internal sealed record KeyFile(string Admin, string Join);

public sealed class HideoutClient : IDisposable
{
    private readonly HttpClient _http;

    public HideoutClient(string url, string key, string fingerprint)
    {
        Url = url.TrimEnd('/');
        _http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null
                && Convert.ToHexString(SHA256.HashData(certificate.RawData)).Equals(fingerprint, StringComparison.OrdinalIgnoreCase),
        }) { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.Add("X-Hideout-Key", key);
    }

    public string Url { get; }
    public static HideoutClient From(Invite invite) => new(invite.Url, invite.Key, invite.Fingerprint);

    /// <summary>Verbindung als Host zur eigenen, lokal liegenden Installation. Null, solange der Server noch nie lief.</summary>
    public static HideoutClient? Local(SptInstall install, int port)
    {
        if (Keys(install) is not { } keys || Fingerprint(install) is not { } fingerprint) return null;
        return new HideoutClient($"https://127.0.0.1:{port}", keys.Admin, fingerprint);
    }

    public static Invite? CreateInvite(SptInstall install, string name, string address, int port, string? network = null) =>
        Keys(install) is { } keys && Fingerprint(install) is { } fingerprint ? new Invite(name, $"https://{address}:{port}", keys.Join, fingerprint, network) : null;

    private static KeyFile? Keys(SptInstall install) => CoreJson.Load<KeyFile>(Path.Combine(install.ModRoot, "data", "keys.json"));

    private static string? Fingerprint(SptInstall install)
    {
        var path = Path.Combine(install.User, "certs", "server.crt");
        if (!File.Exists(path)) return null;
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(path));
        return Convert.ToHexString(SHA256.HashData(certificate.RawData));
    }

    public Task<ServerStatus> Status(CancellationToken token = default) => Get<ServerStatus>("status", token);
    public Task<WorldReport> World(CancellationToken token = default) => Get<WorldReport>("world", token);
    public Task<SyncManifest> Manifest(CancellationToken token = default) => Get<SyncManifest>("manifest", token);
    public Task<List<PlayerInfo>> Players(CancellationToken token = default) => Get<List<PlayerInfo>>("players", token);
    public Task<List<RaidRecord>> Raids(CancellationToken token = default) => Get<List<RaidRecord>>("raids", token);
    public Task<RoundState> Configure(RoundSettings settings) => Post<RoundState>("round", settings);
    public Task<RoundState> DrawTeams(List<string> players) => Post<RoundState>("draw", players);
    public Task<RoundState> DrawMap() => Post<RoundState>("map", null);
    public Task<PasswordResult> ChangePassword(string password) => Post<PasswordResult>("password", new PasswordChange(password));
    public Task<List<ProfileEntry>> Profiles() => Get<List<ProfileEntry>>("profiles", default);
    public Task<ProfileAnswer> Login(ProfileLogin login) => Post<ProfileAnswer>("profiles/login", login);
    public Task<ProfileAnswer> ChangeProfile(ProfilePassword change) => Post<ProfileAnswer>("profiles/password", change);
    public Task ResetProfile(string id) => Post<bool>("profiles/reset", id);
    public Task Shutdown() => Post<bool>("shutdown", null);

    /// <param name="received">Meldet, wie viele Bytes da sind. Einzelne Mod-Dateien sind 1 GB groß, ohne Zwischenstand sähe das nach Stillstand aus.</param>
    public async Task DownloadFile(SyncFile file, string target, CancellationToken token, Action<long>? received = null)
    {
        using var response = await Send(HttpMethod.Get, "file?path=" + Uri.EscapeDataString(file.Path), null, token, HttpCompletionOption.ResponseHeadersRead);
        await using var output = File.Create(target);
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await Copy(source, output, TimeSpan.FromSeconds(60), token, received);
    }

    /// <summary>Kopiert und gibt auf, wenn so lange gar nichts mehr kommt. Wie lange das Ganze dauert, spielt keine Rolle.</summary>
    internal static async Task Copy(Stream source, Stream output, TimeSpan patience, CancellationToken token, Action<long>? received = null)
    {
        var buffer = new byte[1 << 18];
        var (done, told) = (0L, 0L);
        while (true)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            stall.CancelAfter(patience);
            int count;
            try { count = await source.ReadAsync(buffer, stall.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException && !token.IsCancellationRequested) { throw new HideoutException("Die Verbindung zum Server ist beim Laden abgerissen. Bitte noch einmal versuchen.", ex); }
            if (count == 0) return;
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            done += count;
            if (done - told < 4 << 20) continue;
            told = done;
            received?.Invoke(done);
        }
    }

    private async Task<T> Get<T>(string path, CancellationToken token) => await Parse<T>(await Send(HttpMethod.Get, path, null, token), token);
    private async Task<T> Post<T>(string path, object? body) => await Parse<T>(await Send(HttpMethod.Post, path, body, default), default);

    private static async Task<T> Parse<T>(HttpResponseMessage response, CancellationToken token)
    {
        using (response) return await response.Content.ReadFromJsonAsync<T>(CoreJson.Options, token) ?? throw new HideoutException("Leere Antwort vom Server");
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, CancellationToken token, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(method, $"{Url}/hideout/api/{path}");
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body, CoreJson.Options), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, option, token); }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException)
        { throw new HideoutException("Der Server weist sich mit einem anderen Zertifikat aus als in der Einladung. Bitte beim Host einen neuen Code holen.", ex); }
        catch (HttpRequestException ex) { throw new HideoutException("Server nicht erreichbar. Läuft er, und ist das VPN verbunden?", ex); }
        if (response.IsSuccessStatusCode) return response;
        using (response)
            throw new HideoutException(response.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "Der Schlüssel passt nicht zum Server. Bitte beim Host einen neuen Code holen.",
                System.Net.HttpStatusCode.NotFound => "Auf dem Server fehlt die Hideout-Control-Mod oder sie ist zu alt",
                _ => $"Der Server meldet Fehler {(int)response.StatusCode}",
            });
    }

    public void Dispose() => _http.Dispose();
}

public sealed record SyncPlan(SyncManifest Manifest, List<SyncFile> Download, List<string> Delete, List<string> KeptConfigs, List<string> Foreign)
{
    public bool UpToDate => Download.Count == 0 && Delete.Count == 0;
    public long Bytes => Download.Sum(file => file.Size);
}

/// <summary>Gleicht die Client-Mods eines Spielers mit dem Server ab.</summary>
public sealed class SyncClient(SptInstall install, HideoutClient server)
{
    private static readonly string[] Allowed = ["BepInEx/plugins/", "BepInEx/patchers/", "BepInEx/config/"];
    private string StatePath => Path.Combine(install.State, "sync.json");

    public async Task<SyncPlan> Plan(CancellationToken token = default)
    {
        var manifest = await server.Manifest(token);
        var known = CoreJson.Load<Dictionary<string, string>>(StatePath) ?? [];
        var download = new List<SyncFile>();
        var kept = new List<string>();
        foreach (var file in manifest.Files)
        {
            if (!Allowed.Any(prefix => file.Path.StartsWith(prefix, StringComparison.Ordinal))) throw new HideoutException($"Der Server will außerhalb des Mod-Ordners schreiben: {file.Path}");
            var local = SafePath.Combine(install.Root, file.Path);
            if (!File.Exists(local)) { download.Add(file); continue; }
            var hash = await Task.Run(() => Hashes.Sha256(local), token);
            if (hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            // Eigene Tastenbelegung, FOV & Co. gehören dem Spieler
            if (file.Path.StartsWith("BepInEx/config/") && known.GetValueOrDefault(file.Path) != hash) kept.Add(file.Path);
            else download.Add(file);
        }
        var wanted = manifest.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var delete = known.Keys.Where(path => !wanted.Contains(path) && File.Exists(SafePath.Combine(install.Root, path))).ToList();
        return new SyncPlan(manifest, download, delete, kept, Foreign(wanted.Concat(known.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>Selbst installierte Plugins. Sie werden nur gemeldet, Fika kann damit trotzdem den Beitritt verweigern.</summary>
    private List<string> Foreign(HashSet<string> known)
    {
        var plugins = Path.Combine(install.Root, "BepInEx", "plugins");
        if (!Directory.Exists(plugins)) return [];
        return Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(install.Root, path).Replace('\\', '/'))
            .Where(path => !path.StartsWith("BepInEx/plugins/sptushonka/", StringComparison.OrdinalIgnoreCase) && !known.Contains(path)).ToList();
    }

    public async Task Apply(SyncPlan plan, IProgress<StepProgress>? progress = null, CancellationToken token = default)
    {
        var staging = Directory.CreateDirectory(Path.Combine(install.State, "sync-staging")).FullName;
        try
        {
            long done = 0;
            for (var index = 0; index < plan.Download.Count; index++)
            {
                var file = plan.Download[index];
                var temp = Path.Combine(staging, index.ToString());
                var before = done;
                await server.DownloadFile(file, temp, token, bytes => progress?.Report(new StepProgress("Mods laden", (before + bytes) * 100.0 / Math.Max(1, plan.Bytes), $"{Path.GetFileName(file.Path)}, {Text.Size(before + bytes)} von {Text.Size(plan.Bytes)}")));
                if (!Hashes.IsSha256(temp, file.Sha256)) throw new HideoutException($"{file.Path} kam beschädigt an, bitte noch einmal versuchen");
                done += file.Size;
                progress?.Report(new StepProgress("Mods laden", done * 100.0 / Math.Max(1, plan.Bytes), Path.GetFileName(file.Path)));
            }
            // Erst wenn alles da und geprüft ist, wird das Spiel angefasst
            for (var index = 0; index < plan.Download.Count; index++)
            {
                var target = SafePath.Combine(install.Root, plan.Download[index].Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(Path.Combine(staging, index.ToString()), target, true);
            }
            foreach (var path in plan.Delete)
            {
                var target = SafePath.Combine(install.Root, path);
                File.Delete(target);
                SafePath.DeleteEmptyParents(target, Path.Combine(install.Root, "BepInEx"));
            }
            CoreJson.Save(StatePath, plan.Manifest.Files.ToDictionary(file => file.Path, file => file.Sha256));
            progress?.Report(new StepProgress("Mods sind aktuell", 100));
        }
        catch (IOException ex) when (ex is not FileNotFoundException) { throw new HideoutException("Eine Mod-Datei ist gesperrt. Bitte das Spiel schließen und noch einmal versuchen.", ex); }
        finally { Directory.Delete(staging, true); }
    }
}
