using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Hideout.Core;

public enum LogLevel { Info, Success, Warning, Error }
public sealed record LogLine(DateTime Time, LogLevel Level, string Text);
public sealed record LogFinding(LogLevel Level, string Title, string Advice);

public static partial class LogAnalyzer
{
    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")] private static partial Regex Ansi();
    [GeneratedRegex(@"\b(exception|critical|fatal|failed|error|fehler\w*|fehlgeschlagen)\b", RegexOptions.IgnoreCase)] private static partial Regex Errors();
    [GeneratedRegex(@"\b(warn(ing|ung)?|deprecated|veraltet)\b", RegexOptions.IgnoreCase)] private static partial Regex Warnings();

    public static LogLine Parse(string raw)
    {
        var text = Ansi().Replace(raw, "").TrimEnd();
        var level = Errors().IsMatch(text) || text.StartsWith("   at ") ? LogLevel.Error : Warnings().IsMatch(text) ? LogLevel.Warning
            : IsStarted(text) || text.StartsWith("[Hideout]") ? LogLevel.Success : LogLevel.Info;
        return new LogLine(DateTime.Now, level, text);
    }

    public static bool IsStarted(string text) => text.Contains("happy playing", StringComparison.OrdinalIgnoreCase) || text.Contains("viel Spaß beim Spielen", StringComparison.OrdinalIgnoreCase);

    private static readonly (string Pattern, string Title, string Advice)[] Known =
    [
        (@"AddressAlreadyInUse|address already in use|Port \S+ (is already in use|wird bereits verwendet)", "Der Port ist belegt", "Es läuft vermutlich schon ein SPT-Server. Bitte zuerst beenden."),
        (@"You must install( or update)? \.NET", ".NET fehlt oder ist zu alt", "Unter „System“ die Laufzeiten installieren."),
        (@"was built for a different version of SPT|is not compatible with the current version of SPT|ist nicht mit der aktuellen|pre-4\.0\.0 server mod|Server-Mod für Versionen vor 4", "Eine Mod passt nicht zur SPT-Version", "Die genannte Mod aktualisieren oder deaktivieren. SPT lädt sonst gar keine Mods."),
        (@"requires: .+ (to be installed|version:)|erfordert die ", "Einer Mod fehlt eine andere Mod", "Die genannte Mod unter „Mods“ installieren oder aktualisieren."),
        (@"is incompatible with: |ist nicht kompatibel mit ", "Zwei Mods vertragen sich nicht", "Eine der beiden genannten Mods deaktivieren."),
        (@"NO MODS WILL BE LOADED|Es werden keine Mods geladen", "Es wurde keine Mod geladen", "SPT bricht bei Mod-Fehlern komplett ab. Der Grund steht darüber im Log."),
        (@"more than one version of|mehr als eine Version des", "Eine Mod ist doppelt installiert", "Den von Hand kopierten Ordner in user/mods löschen."),
        (@"Could not load file or assembly", "Einer Mod fehlt eine Datei", "Mod neu installieren."),
        (@"JsonException|JsonReaderException", "Eine Einstellungsdatei ist beschädigt", "Die genannte Datei prüfen oder ein Backup zurückspielen."),
        (@"requested address is not valid|Cannot assign requested address|angeforderte Adresse ist in diesem Kontext ungültig", "Die Server-IP gibt es auf diesem Rechner nicht", "Als Server-IP am besten 0.0.0.0 verwenden."),
    ];

    public static List<LogFinding> Analyze(IEnumerable<LogLine> lines)
    {
        var all = lines.ToList();
        var findings = Known.Where(known => all.Any(line => line.Level != LogLevel.Success && Regex.IsMatch(line.Text, known.Pattern, RegexOptions.IgnoreCase)))
            .Select(known => new LogFinding(LogLevel.Error, known.Title, known.Advice)).ToList();
        var errors = all.Where(line => line.Level == LogLevel.Error && !line.Text.StartsWith("   ")).Select(line => line.Text).Distinct().ToList();
        if (findings.Count == 0 && errors.Count > 0) findings.Add(new LogFinding(LogLevel.Warning, $"{errors.Count} verschiedene Fehlermeldungen", errors[0]));
        return findings;
    }
}

/// <summary>Startet und beendet den Server und sammelt seine Ausgabe.</summary>
public sealed class ServerController(SptInstall install, int port)
{
    private const int MaxLines = 4000;
    private readonly Lock _gate = new();
    private readonly List<LogLine> _lines = [];
    private Process? _process;

    public event Action<LogLine>? LineReceived;
    public event Action? StateChanged;

    public bool IsRunning => _process is { HasExited: false };
    public bool IsReady { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public List<LogLine> Lines { get { lock (_gate) return [.. _lines]; } }

    /// <summary>Fragt das System statt zu verbinden: Windows wartet bei geschlossenem Port sonst über eine Sekunde.</summary>
    public static bool PortInUse(int port) =>
        System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port);

    public async Task Start()
    {
        if (IsRunning) return;
        if (!install.HasServer) throw new HideoutException("Der Server ist noch nicht installiert");
        if (PortInUse(port)) throw new HideoutException($"Port {port} ist belegt. Läuft schon ein anderer SPT-Server?");
        lock (_gate) _lines.Clear();
        IsReady = false;
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(install.ServerExe)
            {
                WorkingDirectory = install.Runtime, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
            },
            EnableRaisingEvents = true,
        };
        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => Add(e.Data);
        process.Exited += (_, _) => { IsReady = false; StateChanged?.Invoke(); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;
        StartedAt = DateTime.Now;
        StateChanged?.Invoke();
        _ = Watch(process);
    }

    /// <summary>
    /// Fragt nach, statt auf den Startsatz im Log zu warten: SPT würfelt ihn an manchen Tagen aus, an Silvester etwa steht dort etwas über Feuerwerk.
    /// </summary>
    private async Task Watch(Process process)
    {
        while (_process == process && !process.HasExited)
        {
            if (PortInUse(port) && await Reachable())
            {
                if (_process != process || process.HasExited) return;
                IsReady = true;
                StateChanged?.Invoke();
                return;
            }
            await Task.Delay(200);
        }
    }

    public async Task WaitReady(TimeSpan timeout, CancellationToken token = default)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < timeout; await Task.Delay(200, token))
        {
            if (IsReady) return;
            if (!IsRunning) throw new HideoutException(LogAnalyzer.Analyze(Lines).FirstOrDefault() is { } finding ? $"{finding.Title}. {finding.Advice}" : "Der Server hat sich beim Start beendet, siehe Log");
        }
        throw new HideoutException("Der Server wird nicht fertig, siehe Log");
    }

    /// <summary>Der Port ist offen, bevor SPT beim ersten Start sein Zertifikat gespeichert hat.</summary>
    private async Task<bool> Reachable()
    {
        if (!Directory.Exists(install.ModRoot)) return true;
        try
        {
            using var client = HideoutClient.Local(install, port);
            if (client is null) return false;
            await client.Status();
            return true;
        }
        catch (Exception ex) when (ex is HideoutException or IOException or System.Security.Cryptography.CryptographicException) { return false; }
    }

    /// <summary>Bittet den Server über die API, sich zu beenden, damit er die Profile noch speichert.</summary>
    public async Task Stop()
    {
        if (_process is not { HasExited: false } process) return;
        try
        {
            using var client = HideoutClient.Local(install, port);
            if (client is not null) await client.Shutdown();
        }
        catch (HideoutException) { }
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(patience.Token); }
        catch (OperationCanceledException)
        {
            Add("[Hideout] Warnung: Server reagiert nicht und wurde hart beendet");
            process.Kill(true);
        }
        StateChanged?.Invoke();
    }

    private void Add(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var line = LogAnalyzer.Parse(raw);
        lock (_gate)
        {
            _lines.Add(line);
            if (_lines.Count > MaxLines) _lines.RemoveRange(0, MaxLines / 4);
        }
        LineReceived?.Invoke(line);
    }
}

public sealed record FikaOptions
{
    public string ServerIp { get; init; } = "0.0.0.0";
    public int Port { get; init; } = 6969;
    public bool FriendlyFire { get; init; } = true;
    public bool NamePlates { get; init; } = true;
    public bool Transits { get; init; }
    public bool SharedQuests { get; init; }
    public bool ItemSending { get; init; } = true;
    public bool FreeCam { get; init; }
    public bool AnyoneCanStart { get; init; } = true;
    public bool Revive { get; init; }
}

/// <summary>Bearbeitet nur die bekannten Felder von fika.jsonc, alles andere bleibt, wie es ist.</summary>
public static class FikaConfigFile
{
    private static readonly (string Path, Func<FikaOptions, JsonNode> Value)[] Fields =
    [
        ("server.SPT.http.ip", o => o.ServerIp), ("server.SPT.http.port", o => o.Port), ("server.SPT.http.backendPort", o => o.Port),
        ("client.friendlyFire", o => o.FriendlyFire), ("client.allowNamePlates", o => o.NamePlates), ("client.enableTransits", o => o.Transits),
        ("client.sharedQuestProgression", o => o.SharedQuests), ("server.allowItemSending", o => o.ItemSending),
        ("client.allowFreeCam", o => o.FreeCam), ("client.allowSpectateFreeCam", o => o.FreeCam), ("client.anyoneCanStartRaid", o => o.AnyoneCanStart), ("client.reviveConfig.enabled", o => o.Revive),
    ];

    public static FikaOptions Load(string path)
    {
        if (!File.Exists(path)) return new FikaOptions();
        var root = Parse(path);
        var defaults = new FikaOptions();
        bool Flag(string key, bool fallback) => Find(root, key) is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;
        return new FikaOptions
        {
            ServerIp = Find(root, "server.SPT.http.ip")?.GetValue<string>() ?? defaults.ServerIp, Port = Find(root, "server.SPT.http.port")?.GetValue<int>() ?? defaults.Port,
            FriendlyFire = Flag("client.friendlyFire", defaults.FriendlyFire), NamePlates = Flag("client.allowNamePlates", defaults.NamePlates),
            Transits = Flag("client.enableTransits", defaults.Transits), SharedQuests = Flag("client.sharedQuestProgression", defaults.SharedQuests),
            ItemSending = Flag("server.allowItemSending", defaults.ItemSending), FreeCam = Flag("client.allowFreeCam", defaults.FreeCam),
            AnyoneCanStart = Flag("client.anyoneCanStartRaid", defaults.AnyoneCanStart), Revive = Flag("client.reviveConfig.enabled", defaults.Revive),
        };
    }

    public static void Save(string path, FikaOptions options)
    {
        var root = File.Exists(path) ? Parse(path) : new JsonObject();
        foreach (var (key, value) in Fields)
        {
            var parts = key.Split('.');
            var node = root;
            foreach (var part in parts[..^1]) node = node[part] as JsonObject ?? (JsonObject)(node[part] = new JsonObject());
            node[parts[^1]] = value(options);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".bak", true);
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    private static JsonObject Parse(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject(); }
        catch (JsonException ex) { throw new HideoutException($"{Path.GetFileName(path)} ist beschädigt: {ex.Message}", ex); }
    }

    private static JsonNode? Find(JsonNode root, string key) => key.Split('.').Aggregate((JsonNode?)root, (node, part) => (node as JsonObject)?[part]);
}

/// <summary>Richtet den SPT-Launcher so ein, dass er direkt den Server des Hosts kennt.</summary>
public static class LauncherConfig
{
    public static void SetServer(SptInstall install, string name, string address, bool linux)
    {
        var path = Path.Combine(install.User, "Launcher", "LauncherSettings.json");
        JsonObject root;
        try { root = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))!.AsObject() : []; }
        catch (JsonException) { root = []; }
        var servers = root["Servers"] as JsonArray ?? [];
        foreach (var old in servers.Where(server => server?["IpAddress"]?.GetValue<string>() == address || server?["ServerId"]?.GetValue<string>() == "hideout-control").ToList()) servers.Remove(old);
        servers.Insert(0, new JsonObject { ["Name"] = name, ["IpAddress"] = address, ["ServerId"] = "hideout-control" });
        root["Servers"] = servers.Parent is null ? servers : servers.DeepClone();
        root["GamePath"] = install.Root;
        root["FirstRun"] ??= false;
        if (linux)
        {
            var settings = root["LinuxSettings"] as JsonObject ?? [];
            if (string.IsNullOrEmpty(settings["PrefixPath"]?.GetValue<string>())) settings["PrefixPath"] = Path.Combine(install.Root, "prefix");
            if (string.IsNullOrEmpty(settings["UmuPath"]?.GetValue<string>()) && SystemSetup.Which("umu-run") is { } umu) settings["UmuPath"] = umu;
            if (string.IsNullOrEmpty(settings["ProtonVersion"]?.GetValue<string>()) && SystemSetup.NewestProton() is { } proton) settings["ProtonVersion"] = proton;
            if (settings.Parent is null) root["LinuxSettings"] = settings;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
