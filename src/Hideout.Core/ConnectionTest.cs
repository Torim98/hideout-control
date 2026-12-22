using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Hideout.Core;

public sealed record ConnectionResult(bool Ok, string Text, bool ServerOff = false);

/// <summary>Prüft den Weg zum Server Stufe für Stufe und nennt die erste, an der es hängt.</summary>
public static class ConnectionTest
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    /// <summary>Beim Host: läuft der Server, antwortet er am eigenen PC, antwortet er über das Netzwerk?</summary>
    public static async Task<ConnectionResult> Host(SptInstall install, int port, string? address, CancellationToken token = default)
    {
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(listener => listener.Port == port).ToList();
        if (listeners.Count == 0) return new ConnectionResult(false, "Der Server ist aus. Starte ihn und teste dann noch einmal.", true);
        using (var local = HideoutClient.Local(install, port))
        {
            if (local is null) return new ConnectionResult(false, "Der Server startet noch zum ersten Mal, Zertifikat und Schlüssel fehlen. Bitte gleich noch einmal testen.");
            var own = await Ask(local, token);
            if (!own.Ok) return new ConnectionResult(false, $"Der Server läuft, antwortet aber schon auf diesem PC nicht: {own.Text}");
        }
        if (address is null) return new ConnectionResult(false, "Der Server läuft, aber ZeroTier hat keine Adresse. Ist dein Gerät im Netzwerk freigegeben?");
        if (listeners.All(listener => IPAddress.IsLoopback(listener.Address))) return new ConnectionResult(false, "Der Server nimmt nur Verbindungen von diesem PC an. Bitte beenden und über Hideout Control neu starten.");
        using var remote = HideoutClient.From(HideoutClient.CreateInvite(install, "Test", address, port)!);
        var result = await Remote(remote, token);
        return result.Ok ? result with { Text = result.Text + ". Ob die Firewall Mitspieler durchlässt, zeigt erst der Test bei ihnen." } : result with { Text = $"Auf diesem PC antwortet der Server, über {address} nicht: {result.Text}" };
    }

    /// <summary>Beim Mitspieler, über Adresse und Schlüssel aus der Einladung.</summary>
    public static async Task<ConnectionResult> Player(Invite invite, CancellationToken token = default)
    {
        using var client = HideoutClient.From(invite);
        return await Remote(client, token);
    }

    private static async Task<ConnectionResult> Remote(HideoutClient client, CancellationToken token)
    {
        var url = new Uri(client.Url);
        // Erst nur verbinden: So lässt sich „kommt nicht an“ von „antwortet nicht“ unterscheiden
        using (var socket = new TcpClient())
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(Limit);
            try { await socket.ConnectAsync(url.Host, url.Port, timeout.Token); }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return new ConnectionResult(false, $"{url.Host} ist erreichbar, aber dort läuft gerade kein Server"); }
            catch (SocketException ex) { return new ConnectionResult(false, $"{url.Host} ist nicht erreichbar ({ex.Message}). Ist ZeroTier auf beiden Seiten verbunden?"); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new ConnectionResult(false, $"{url.Host} reagiert nicht. ZeroTier ist nicht verbunden, gerade erst gestartet, oder eine Firewall blockt TCP {url.Port}."); }
        }
        return await Ask(client, token);
    }

    private static async Task<ConnectionResult> Ask(HideoutClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Limit);
        var clock = Stopwatch.StartNew();
        try
        {
            var status = await client.Status(timeout.Token);
            return new ConnectionResult(true, $"Server erreichbar über {new Uri(client.Url).Host} in {clock.ElapsedMilliseconds} ms · SPT {status.SptVersion} · {status.PlayersOnline} online");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new ConnectionResult(false, "Er nimmt die Verbindung an, antwortet aber nicht. Startet er vielleicht noch?"); }
        catch (HideoutException ex) { return new ConnectionResult(false, ex.Message); }
    }
}
