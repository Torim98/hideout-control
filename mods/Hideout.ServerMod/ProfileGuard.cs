using System.Net;
using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Launcher;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Servers.Http;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Kennwortschutz für Profile. SPT selbst kennt keinen: Wer ein Profil im Launcher anklickt, spielt damit. Hier meldet sich ein PC über
/// Hideout Control an, danach nimmt der Server Anfragen für dieses Profil nur noch von dessen Adresse an.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ProfileGuard(Storage storage, SaveServer saveServer, ISptLogger<ProfileGuard> logger)
{
    private const int MostTries = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(1), SaveEvery = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset Last)> _tries = [];
    private Dictionary<string, ProfileLock>? _locks;
    private string LocksPath => Path.Combine(storage.Data, "profile-locks.json");
    private Dictionary<string, ProfileLock> Locks => _locks ??= new(storage.Read<Dictionary<string, ProfileLock>>(LocksPath) ?? [], StringComparer.OrdinalIgnoreCase);

    public List<ProfileEntry> List()
    {
        lock (_gate) return saveServer.GetProfiles().Where(entry => entry.Value.ProfileInfo?.Username is { } login && !login.StartsWith("headless_", StringComparison.OrdinalIgnoreCase))
            .Select(entry => new ProfileEntry(entry.Key.ToString(), entry.Value.ProfileInfo!.Username!, entry.Value.CharacterData?.PmcData?.Info?.Nickname is { Length: > 0 } name ? name : null, Locks.ContainsKey(entry.Key.ToString())))
            .OrderBy(entry => entry.Name ?? entry.Login, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public ProfileAnswer Change(ProfilePassword change, string device)
    {
        lock (_gate)
        {
            if (List().Find(entry => entry.Id == change.Id) is not { } profile) return new(ProfileResult.Unknown);
            if (Locks.TryGetValue(profile.Id, out var old) && Check(old, profile.Id, change.Password, device) is var result && result != ProfileResult.Done) return new(result);
            if (string.IsNullOrEmpty(change.Wanted))
            {
                Remove(profile.Id);
                return new(ProfileResult.Done);
            }
            if (change.Wanted.Length < ProfileLock.Shortest) return new(ProfileResult.TooShort);
            // Neues Schloss, damit sind alle anderen PCs abgemeldet
            var created = ProfileLock.Create(change.Wanted);
            var token = Trust(created, device, true);
            Locks[profile.Id] = created;
            Save();
            logger.Info($"[Hideout] Profil {profile.Name ?? profile.Login} ist jetzt mit einem Kennwort geschützt");
            return new(ProfileResult.Done, token);
        }
    }

    public ProfileAnswer Login(ProfileLogin login, string device)
    {
        lock (_gate)
        {
            if (!Locks.TryGetValue(login.Id ?? "", out var known)) return new(ProfileResult.Unknown);
            if (login.Token is not null)
            {
                if (!known.Knows(login.Token)) return new(ProfileResult.SignedOut);
                Trust(known, device, false);
                Save();
                return new(ProfileResult.Done, login.Token);
            }
            if (Check(known, login.Id!, login.Password, device) is var result && result != ProfileResult.Done) return new(result);
            var token = Trust(known, device, true);
            Save();
            return new(ProfileResult.Done, token);
        }
    }

    /// <summary>Für den Host, wenn jemand sein Kennwort vergessen hat.</summary>
    public void Reset(string id) { lock (_gate) if (Locks.ContainsKey(id)) Remove(id); }

    /// <summary>true, wenn das Profil geschützt ist und dieser PC nicht dafür angemeldet ist.</summary>
    public bool Blocks(string? id, HttpContext? context)
    {
        if (string.IsNullOrEmpty(id)) return false;
        lock (_gate)
        {
            if (!Locks.TryGetValue(id, out var known)) return false;
            if (context is null) return true;
            var (device, now) = (DeviceOf(context), DateTimeOffset.UtcNow);
            if (!known.Trusts(device, now)) return true;
            if (now - known.Devices[device] > SaveEvery) { known.Devices[device] = now; Save(); }
            return false;
        }
    }

    public bool Blocks(HttpContext context) => Blocks(SessionOf(context), context);

    public bool BlocksLogin(string? username, HttpContext? context)
    {
        var id = saveServer.GetProfiles().Where(entry => entry.Value.ProfileInfo?.Username == username).Select(entry => entry.Key.ToString()).FirstOrDefault();
        return Blocks(id, context);
    }

    /// <summary>Der eigene PC des Hosts zählt immer gleich, egal über welche seiner Adressen er kommt.</summary>
    public static string DeviceOf(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } remote) return "unbekannt";
        if (IPAddress.IsLoopback(remote) || remote.Equals(context.Connection.LocalIpAddress)) return "lokal";
        return (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString();
    }

    /// <summary>Liest die Kennung genauso wie SPT. Die Benachrichtigungen tragen sie zusätzlich in der Adresse.</summary>
    private static string? SessionOf(HttpContext context)
    {
        var id = context.Request.Path.StartsWithSegments("/notifierServer/getwebsocket", out var rest) ? rest.Value?.Trim('/') : context.Request.Cookies["PHPSESSID"];
        if (string.IsNullOrEmpty(id)) return null;
        try { return new MongoId(id).ToString(); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return null; }
    }

    private ProfileResult Check(ProfileLock known, string id, string? password, string device)
    {
        var (key, now) = ($"{id.ToLowerInvariant()}|{device}", DateTimeOffset.UtcNow);
        var tries = _tries.GetValueOrDefault(key);
        if (now - tries.Last > Pause) tries = default;
        if (tries.Count >= MostTries) return ProfileResult.TooManyTries;
        if (known.Matches(password)) { _tries.Remove(key); return ProfileResult.Done; }
        _tries[key] = (tries.Count + 1, now);
        return ProfileResult.WrongPassword;
    }

    private static string? Trust(ProfileLock known, string device, bool withToken)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var old in known.Devices.Where(entry => now - entry.Value > ProfileLock.Trust).Select(entry => entry.Key).ToList()) known.Devices.Remove(old);
        known.Devices[device] = now;
        return withToken ? known.AddToken() : null;
    }

    private void Remove(string id)
    {
        Locks.Remove(id);
        Save();
        logger.Info($"[Hideout] Kennwortschutz für Profil {id} aufgehoben");
    }

    private void Save() => storage.Write(LocksPath, Locks);
}

/// <summary>Steht vor allen anderen und fängt Anfragen für fremde geschützte Profile ab. Der Launcher selbst nennt keine Profilkennung.</summary>
[Injectable(TypePriority = -10)]
public sealed class ProfileGate(ProfileGuard guard, SptHttpListener spt, HttpResponseUtil responses) : IHttpListener
{
    private const string Message = "Dieses Profil ist mit einem Kennwort geschützt. Bitte in Hideout Control unter „Spielen“ anmelden und das Spiel von dort starten.";

    public bool CanHandle(HttpContext context) => !context.Request.Path.StartsWithSegments("/hideout/api") && !context.Request.Path.StartsWithSegments("/hideout/map") && guard.Blocks(context);

    public Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default) =>
        spt.SendZlibJsonAsync(context.Request, context.Response, responses.GetBody<object?>(null, BackendErrorCodes.NotAuthorized, Message), sessionId, cancellationToken);
}

/// <summary>Benachrichtigungen laufen an den übrigen Anfragen vorbei.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class SocketGatePatch : AbstractPatch
{
    private static ProfileGuard _guard = null!;
    public SocketGatePatch(ProfileGuard guard) => _guard = guard;
    protected override MethodBase GetTargetMethod() => typeof(WebSocketServer).GetMethod(nameof(WebSocketServer.CanHandle))!;
    [PatchPostfix]
    public static void Postfix(HttpContext context, ref bool __result) => __result = __result && !_guard.Blocks(context);
}

/// <summary>Anmelden, Löschen und Zurücksetzen im Launcher gehen nur über den Benutzernamen. Bei geschützten Profilen antwortet er wie bei einem unbekannten.</summary>
public abstract class LauncherGatePatch : AbstractPatch
{
    private static ProfileGuard _guard = null!;
    private static IHttpContextAccessor _context = null!;
    protected LauncherGatePatch(ProfileGuard guard, IHttpContextAccessor context) => (_guard, _context) = (guard, context);
    protected static bool Allow(string? username, ref bool result)
    {
        if (!_guard.BlocksLogin(username, _context.HttpContext)) return true;
        result = false;
        return false;
    }
}

[Injectable(InjectionType.Singleton)]
public sealed class LauncherLoginPatch(ProfileGuard guard, IHttpContextAccessor context) : LauncherGatePatch(guard, context)
{
    protected override MethodBase GetTargetMethod() => typeof(LauncherV2Controller).GetMethod(nameof(LauncherV2Controller.Login))!;
    [PatchPrefix]
    public static bool Prefix(LoginRequestData info, ref bool __result) => Allow(info.Username, ref __result);
}

[Injectable(InjectionType.Singleton)]
public sealed class LauncherRemovePatch(ProfileGuard guard, IHttpContextAccessor context) : LauncherGatePatch(guard, context)
{
    protected override MethodBase GetTargetMethod() => typeof(LauncherV2Controller).GetMethod(nameof(LauncherV2Controller.Remove))!;
    [PatchPrefix]
    public static bool Prefix(LoginRequestData info, ref bool __result) => Allow(info.Username, ref __result);
}

[Injectable(InjectionType.Singleton)]
public sealed class LauncherWipePatch(ProfileGuard guard, IHttpContextAccessor context) : LauncherGatePatch(guard, context)
{
    protected override MethodBase GetTargetMethod() => typeof(LauncherV2Controller).GetMethod(nameof(LauncherV2Controller.Wipe))!;
    [PatchPrefix]
    public static bool Prefix(RegisterData info, ref bool __result) => Allow(info.Username, ref __result);
}
