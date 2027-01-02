using System.Collections;
using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Services.InRaid;

namespace Hideout.ServerMod;

/// <summary>
/// Verbindung zu ABPS, ohne es vorauszusetzen. ABPS vergibt Startplätze und Zeiten, der Raid-Würfel die Mengen.
/// Im Spiel setzt ABPS die Obergrenze für Bots selbst, deshalb muss der gewürfelte Wert in seine Raid-Einstellungen.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class AbpsBridge(ISptLogger<AbpsBridge> logger)
{
    /// <summary>Kennung, an der ABPS seine Starttrupps erkennt.</summary>
    public const string OpeningPrefix = "abps-opening-pmc-";
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Dictionary<string, string> Limits = new()
    {
        ["bigmap"] = "Customs", ["factory4_day"] = "Factory", ["factory4_night"] = "Factory", ["interchange"] = "Interchange", ["laboratory"] = "Labs", ["lighthouse"] = "Lighthouse",
        ["rezervbase"] = "Reserve", ["sandbox"] = "GroundZero", ["sandbox_high"] = "GroundZero", ["shoreline"] = "Shoreline", ["tarkovstreets"] = "Streets", ["woods"] = "Woods",
    };

    private readonly Assembly? _mod = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetType("BotPlacementSystemServer.Globals.ModConfig") is not null);
    private bool _warned;

    public bool Active => _mod is not null;

    private static PropertyInfo? Limit(object settings, string map) => Limits.TryGetValue(map, out var name) ? settings.GetType().GetProperty(name + "MapLimit") : null;

    /// <summary>Obergrenze, die in ABPS für diese Karte eingestellt ist.</summary>
    public int? BotLimit(string map)
    {
        try
        {
            var config = _mod?.GetType("BotPlacementSystemServer.Globals.ModConfig")?.GetProperty("OriginalConfig", Static)?.GetValue(null);
            return config?.GetType().GetProperty("ClientSettings")?.GetValue(config) is { } settings ? Limit(settings, map)?.GetValue(settings) as int? : null;
        }
        catch (Exception ex) { Warn(ex.Message); return null; }
    }

    /// <summary>Gibt dem Raid dieses Spielers eine eigene Obergrenze. Die Einstellungen von ABPS selbst bleiben unberührt.</summary>
    public void SetBotLimit(MongoId session, string map, int limit)
    {
        try
        {
            var raids = _mod?.GetType("BotPlacementSystemServer.Patches.RaidBossLimitsPatch")?.GetField("Sessions", Static)?.GetValue(null) as IDictionary;
            var limits = raids?[session] is { } raid ? raid.GetType().GetProperty("Limits")?.GetValue(raid) : null;
            var slot = limits?.GetType().GetProperty("ClientSettings");
            if (slot?.GetValue(limits) is not { } shared || Limit(shared, map) is not { } property) { Warn("unbekannter Aufbau"); return; }
            // Alle Raids teilen sich dieses Objekt mit der Konfiguration
            var own = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(shared, null)!;
            property.SetValue(own, limit);
            slot.SetValue(limits, own);
        }
        catch (Exception ex) { Warn(ex.Message); }
    }

    private void Warn(string reason)
    {
        if (_warned) return;
        _warned = true;
        logger.Warning($"[Hideout] Diese ABPS-Version nimmt keine Bot-Obergrenze an, es gilt die aus ABPS: {reason}");
    }
}

/// <summary>Muss nach ABPS eingeschaltet werden, denn erst dessen Nachbearbeitung legt die Raid-Einstellungen an.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class AbpsLimitPatch : AbstractPatch
{
    private static AbpsBridge _abps = null!;
    private static RoundService _rounds = null!;

    public AbpsLimitPatch(AbpsBridge abps, RoundService rounds) => (_abps, _rounds) = (abps, rounds);

    protected override MethodBase GetTargetMethod() => typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.StartLocalRaidAsync))!;

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref Task<StartLocalRaidResponseData> __result) => __result = Pass(sessionId, __result);

    private static async Task<StartLocalRaidResponseData> Pass(MongoId session, Task<StartLocalRaidResponseData> request)
    {
        var response = await request;
        if (response.LocationLoot is { Id: { } id } location && RaidDice.Maps.Contains(id.ToLowerInvariant()) && DiceSettings.Clean(_rounds.State.Settings.Dice).Enabled)
            _abps.SetBotLimit(session, id.ToLowerInvariant(), location.BotMax);
        return response;
    }
}
