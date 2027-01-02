using System.Text.Json;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Servers.Http;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Web.Services;

namespace Hideout.ServerMod;

/// <summary>
/// /hideout/api/*    für die App, mit Schlüssel im Header X-Hideout-Key
/// /hideout/map*     Planungskarte für den Browser, ohne Schlüssel und ohne Daten aus dem Raid
/// /hideout/client/* für die Client-Mod, ausgewiesen über die Spielsitzung
/// </summary>
[Injectable(TypePriority = 0)]
public sealed class Api(Storage storage, SyncService sync, RoundService rounds, ProfileGuard guard, WorldTweaks world, StashService stash, QuestDiceService quests, TraderDiceService traders, FenceTweaks fence, RaidConditionsService conditions, OutbreakService outbreaks, MapService maps, SaveServer saveServer, AuthService accounts, HttpConfig http, IHostApplicationLifetime lifetime,
    ISptLogger<Api> logger) : IHttpListener
{
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
    private const long MaxBody = 256 * 1024;

    public bool CanHandle(HttpContext context) => context.Request.Path.StartsWithSegments("/hideout");

    public async Task HandleAsync(MongoId sessionId, HttpContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var route = $"{context.Request.Method} {context.Request.Path.Value![8..].TrimEnd('/')}";
            if (route.Contains(" /client/")) await HandleClient(route, sessionId, context, cancellationToken);
            else if (route == "GET /map" || route.StartsWith("GET /map/", StringComparison.Ordinal)) await HandleMap(route, context, cancellationToken);
            else await HandleApi(route, context, cancellationToken);
        }
        catch (JsonException ex) { await Fail(context, 400, ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Error($"[Hideout] {context.Request.Path}: {ex.Message}", ex);
            if (!context.Response.HasStarted) await Fail(context, 500, "Interner Fehler, siehe Server-Log");
        }
    }

    private async Task HandleMap(string route, HttpContext context, CancellationToken token)
    {
        switch (route.Split('/')[2..])
        {
            case []:
                // Die Seite lädt alles Weitere relativ, mit Schrägstrich am Ende fände sie nichts
                if (context.Request.Path.Value!.EndsWith('/')) { context.Response.Redirect("/hideout/map"); break; }
                (context.Response.ContentType, context.Response.Headers.CacheControl) = ("text/html; charset=utf-8", "no-cache");
                await context.Response.Body.WriteAsync(MapService.Page(), token);
                break;
            case ["list"]: if (maps.List() is { } list) await Send(context, list); else await Fail(context, 404, MapService.Missing); break;
            case [var id]: if (maps.Info(id) is { } info) await Send(context, info); else await Fail(context, 404, "Diese Karte gibt es nicht"); break;
            case [var id, var version, var file] when file.EndsWith(".jpg", StringComparison.Ordinal) && maps.Tile(id, version, file[..^4]) is { } tile:
                // Satellite nennt alle Bilder .jpg, die meisten sind WebP. Neue Bilder bekommen eine neue Versionsnummer in der Adresse
                (context.Response.ContentType, context.Response.ContentLength, context.Response.Headers.CacheControl) = (tile is [0xFF, 0xD8, ..] ? "image/jpeg" : "image/webp", tile.Length, "public, max-age=31536000, immutable");
                await context.Response.Body.WriteAsync(tile, token);
                break;
            default: await Fail(context, 404, "Unbekannte Adresse"); break;
        }
    }

    private async Task HandleApi(string route, HttpContext context, CancellationToken token)
    {
        var key = context.Request.Headers["X-Hideout-Key"].ToString();
        // An seinem eigenen Profil darf sich jeder Mitspieler anmelden, das Kennwort prüft der Server selbst
        if (!storage.Allows(key, adminRequired: context.Request.Method != "GET" && route is not ("POST /api/profiles/login" or "POST /api/profiles/password")))
        {
            await Fail(context, 401, "Schlüssel fehlt oder ist falsch");
            return;
        }

        switch (route)
        {
            case "GET /api/status":
                await Send(context, new ServerStatus(ProgramStatics.SPT_VERSION().ToString(), ModMetadata.VersionText,
                    rounds.Players().Count(player => player.Online), sync.Build().Files.Count, rounds.State, storage.IsAdmin(key))
                    { SptBuild = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ProgramStatics).Assembly)?.InformationalVersion });
                break;
            case "GET /api/manifest": await Send(context, sync.Build()); break;
            case "GET /api/file":
                if (sync.Resolve(context.Request.Query["path"]) is not { } file) { await Fail(context, 404, "Datei nicht im Sync-Ordner"); break; }
                context.Response.ContentType = "application/octet-stream";
                context.Response.ContentLength = new FileInfo(file).Length;
                await context.Response.SendFileAsync(file, token);
                break;
            case "GET /api/players": await Send(context, rounds.Players()); break;
            case "GET /api/profiles": await Send(context, guard.List()); break;
            case "POST /api/profiles/login": await Send(context, guard.Login(await Read<ProfileLogin>(context, token), ProfileGuard.DeviceOf(context))); break;
            case "POST /api/profiles/password": await Send(context, guard.Change(await Read<ProfilePassword>(context, token), ProfileGuard.DeviceOf(context))); break;
            case "POST /api/profiles/reset": guard.Reset(await Read<string>(context, token)); await Send(context, true); break;
            case "GET /api/round": await Send(context, rounds.State); break;
            case "GET /api/world": await Send(context, new WorldReport(Started, world.StashRows())); break;
            case "GET /api/raids": await Send(context, rounds.Raids()); break;
            case "POST /api/round":
                var configured = rounds.Configure(await Read<RoundSettings>(context, token));
                stash.ApplyAll();
                quests.Apply();
                traders.Apply();
                fence.Apply();
                outbreaks.Prepare();
                await Send(context, configured);
                break;
            case "POST /api/draw": await Send(context, rounds.DrawTeams(await Read<List<string>>(context, token))); break;
            case "POST /api/map": await Send(context, rounds.DrawMap()); break;
            case "POST /api/password":
                var wanted = (await Read<PasswordChange>(context, token)).Password;
                var user = http.WebAuthenticationConfig.DefaultUser.Username;
                var result = string.IsNullOrWhiteSpace(wanted) || wanted.Length < PasswordChange.Shortest ? PasswordResult.Invalid
                    : await accounts.TryUpdateUserPassword(user, wanted) ? PasswordResult.Changed : PasswordResult.Starting;
                if (result == PasswordResult.Changed) logger.Success($"[Hideout] Kennwort des Benutzers {user} für die Weboberfläche geändert");
                await Send(context, result);
                break;
            case "POST /api/shutdown":
                // SPT speichert nur in Abständen, beim Beenden ginge sonst das Letzte verloren
                await saveServer.SaveAsync(CancellationToken.None);
                await Send(context, true);
                await context.Response.CompleteAsync();
                lifetime.StopApplication();
                break;
            default: await Fail(context, 404, "Unbekannte Adresse"); break;
        }
    }

    private async Task HandleClient(string route, MongoId sessionId, HttpContext context, CancellationToken token)
    {
        if (sessionId.IsEmpty || !saveServer.ProfileExists(sessionId)) { await Fail(context, 401, "Keine gültige Sitzung"); return; }
        var player = sessionId.ToString();
        switch (route)
        {
            case "GET /client/plan":
                var raid = context.Request.Query["raid"].ToString();
                var map = context.Request.Query["map"].ToString();
                if (raid.Length is 0 or > 64 || map.Length is 0 or > 64) { await Fail(context, 400, "raid und map fehlen"); break; }
                await Send(context, rounds.PlanFor(raid, map, player, context.Request.Query["scav"] == "1"));
                break;
            case "GET /client/event": await Send(context, conditions.EventsFor(sessionId)); break;
            case "POST /client/telemetry":
                rounds.AddTelemetry(player, await Read<TeamTelemetry>(context, token));
                await Send(context, true);
                break;
            default: await Fail(context, 404, "Unbekannte Adresse"); break;
        }
    }

    private static async Task<T> Read<T>(HttpContext context, CancellationToken token)
    {
        if (context.Request.ContentLength > MaxBody) throw new JsonException("Anfrage zu groß");
        // Der Spielclient komprimiert mit zlib, die App schickt Klartext
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, token);
        buffer.Position = 0;
        var compressed = buffer.Length > 2 && buffer.GetBuffer()[0] == 0x78;
        await using Stream source = compressed ? new System.IO.Compression.ZLibStream(buffer, System.IO.Compression.CompressionMode.Decompress) : buffer;
        return await JsonSerializer.DeserializeAsync<T>(source, Json.Options, token) ?? throw new JsonException("Leere Anfrage");
    }

    private static Task Send<T>(HttpContext context, T value)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonSerializer.Serialize(value, Json.Options));
    }

    private static Task Fail(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return Send(context, new { error = message });
    }
}
