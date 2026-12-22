using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Hideout.Core;

/// <param name="Id">Netzwerk-ID. Unter Linux ohne Adminrechte nicht lesbar, dann null.</param>
/// <param name="Address">Null, solange das Gerät im Netzwerk noch nicht freigegeben ist.</param>
public sealed record ZeroTierNetwork(string? Id, string? Address, int Prefix)
{
    public bool Contains(string host) => Address is not null && IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && Prefix is > 0 and <= 32
        && new IPNetwork(Mask(IPAddress.Parse(Address), Prefix), Prefix).Contains(ip);
    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var bit = prefix; bit < 32; bit++) bytes[bit / 8] &= (byte)~(1 << (7 - bit % 8));
        return new IPAddress(bytes);
    }
}

/// <summary>Das VPN, über das alle spielen. Status geht ohne Adminrechte, Installieren und Beitreten nur mit.</summary>
public static class ZeroTier
{
    private const string Download = "https://download.zerotier.com/dist/ZeroTier%20One.msi";
    private static string DataFolder => OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZeroTier", "One") : "/var/lib/zerotier-one";

    public static bool IsNetworkId(string? id) => id is not null && Regex.IsMatch(id, "^[0-9a-f]{16}$");
    public static string ManageUrl(string id) => $"https://my.zerotier.com/network/{id}";
    public static bool Installed => Program() is not null;

    /// <summary>Läuft der Dienst? Das Symbol im Infobereich ist ein eigenes Programm und zählt nicht.</summary>
    public static bool Running
    {
        get
        {
            var all = System.Diagnostics.Process.GetProcesses();
            var running = all.Any(process => process.ProcessName.StartsWith("zerotier-one", StringComparison.OrdinalIgnoreCase));
            foreach (var process in all) process.Dispose();
            return running;
        }
    }

    /// <summary>Startet oder beendet den Dienst. Der Autostart bleibt, nach einem Neustart des PCs läuft ZeroTier also wieder.</summary>
    public static async Task Switch(bool on, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        if (!Installed) throw new HideoutException("ZeroTier ist nicht installiert");
        if (Running == on) return;
        progress.Report(new StepProgress(on ? "ZeroTier starten" : "ZeroTier beenden"));
        await Elevated.Run([OperatingSystem.IsWindows() ? ["net.exe", on ? "start" : "stop", "ZeroTierOneService"] : ["systemctl", on ? "start" : "stop", "zerotier-one"]]);
        // Die Netzwerkkarte erscheint und verschwindet erst kurz nach dem Dienst. Ohne Freigabe bleibt die Adresse aus, deshalb die Obergrenze.
        for (var wait = 0; wait < 15 && (Running != on || Networks().Any(network => network.Address is not null) != on); wait++) await Task.Delay(1000, token);
        if (Running != on) throw new HideoutException(on ? "ZeroTier ist nicht gestartet" : "ZeroTier läuft noch");
    }

    private static string? Program() => !OperatingSystem.IsWindows() ? SystemSetup.Which("zerotier-cli")
        : Directory.Exists(DataFolder) ? Directory.GetFiles(DataFolder, "zerotier-one_*.exe").FirstOrDefault() : null;

    /// <summary>Zehnstellige Geräte-ID, die der Besitzer des Netzwerks freigibt.</summary>
    public static string? DeviceId()
    {
        try { return File.ReadAllText(Path.Combine(DataFolder, "identity.public")).Split(':')[0] is { Length: 10 } id ? id : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static List<ZeroTierNetwork> Networks() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(card => card.OperationalStatus == OperationalStatus.Up && (card.Description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) || card.Name.StartsWith("ZeroTier", StringComparison.OrdinalIgnoreCase) || card.Name.StartsWith("zt", StringComparison.Ordinal)))
        .Select(card =>
        {
            var own = card.GetIPProperties().UnicastAddresses.FirstOrDefault(entry => entry.Address.AddressFamily == AddressFamily.InterNetwork && !entry.Address.ToString().StartsWith("169.254."));
            return new ZeroTierNetwork(Regex.Match(card.Name, @"\[([0-9a-f]{16})\]") is { Success: true } match ? match.Groups[1].Value : null, own?.Address.ToString(), own?.PrefixLength ?? 0);
        }).ToList() is var cards ? Distinct(cards) : [];

    // Windows führt die Filtertreiber jeder Karte als eigene, adresslose Karten
    internal static List<ZeroTierNetwork> Distinct(IEnumerable<ZeroTierNetwork> cards) =>
        cards.GroupBy(card => card.Id ?? card.Address ?? "").Select(group => group.OrderByDescending(card => card.Address is not null).First()).ToList();

    /// <summary>Das Netzwerk aus der Einladung. Ohne lesbare ID zählt, ob der Server im selben Subnetz liegt.</summary>
    public static ZeroTierNetwork? Find(string id, string? host, IEnumerable<ZeroTierNetwork>? networks = null) =>
        (networks ?? Networks()).FirstOrDefault(network => network.Id == id || network.Id is null && host is not null && network.Contains(host));

    public static async Task<ZeroTierNetwork> Ensure(string id, string? host, IProgress<StepProgress> progress, CancellationToken token = default)
    {
        if (!IsNetworkId(id)) throw new HideoutException("Eine ZeroTier-Netzwerk-ID hat 16 Zeichen, nur 0–9 und a–f");
        if (!Installed) await Install(progress, token);
        if (!Running) await Switch(true, progress, token);
        if (Find(id, host) is null)
        {
            progress.Report(new StepProgress("ZeroTier-Netzwerk beitreten"));
            var program = Program() ?? throw new HideoutException("ZeroTier wurde installiert, ist aber nicht auffindbar");
            await Elevated.Run([OperatingSystem.IsWindows() ? [program, "-q", "join", id] : [program, "join", id]]);
        }
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (Find(id, host) is { Address: not null } network) return network;
            progress.Report(new StepProgress("Warte auf Freigabe im ZeroTier-Netzwerk", null, DeviceId() is { } device ? $"Geräte-ID für den Host: {device}" : "der Host muss dein Gerät freigeben"));
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    /// <summary>Lädt ZeroTier vom Hersteller, prüft die Signatur und installiert es still.</summary>
    public static async Task Install(IProgress<StepProgress> progress, CancellationToken token = default)
    {
        if (Installed) return;
        if (!OperatingSystem.IsWindows())
        {
            progress.Report(new StepProgress("ZeroTier installieren"));
            await SystemSetup.LinuxPackage("zerotier-one");
            await Elevated.Run([["systemctl", "enable", "--now", "zerotier-one"]]);
            return;
        }
        var setup = Path.Combine(AppPaths.Cache, "ZeroTier-One.msi");
        File.Delete(setup);
        await Net.Download([Download], setup, null, progress, "ZeroTier laden", token);
        try
        {
            if (!await SystemSetup.SignedBy(setup, "\"ZEROTIER, INC.\"")) throw new HideoutException("Die Signatur von ZeroTier ist ungültig, es wurde nicht ausgeführt");
            progress.Report(new StepProgress("ZeroTier installieren"));
            await Elevated.Run([["msiexec.exe", "/i", setup, "/qn", "/norestart"]]);
        }
        finally { File.Delete(setup); }
        // Der Dienst legt sein Programm und die Geräte-ID erst beim ersten Start an
        for (var wait = 0; wait < 30 && (Program() is null || DeviceId() is null); wait++) await Task.Delay(1000, token);
        if (!Installed) throw new HideoutException("ZeroTier wurde installiert, ist aber nicht auffindbar. Bitte den PC neu starten.");
    }
}
