using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Services.InRaid;

namespace Hideout.ServerMod;

[Injectable(TypePriority = OnLoadOrder.PostLoad + 100)]
public sealed class Startup(RoundService rounds, Storage storage, RaidEndPatch patch, RaidDicePatch dice, RaidDiceService diceRolls, AbpsBridge abps, AbpsLimitPatch abpsLimit, RaidWeatherPatch weather, RaidTimePatch time, MenuTimePatch menuTime, RaidStartPatch start, GameStartPatch gameStart, StashPatch stashPatch, RaidListPatch raidList, ReconnectPatch reconnect, SocketGatePatch sockets, LauncherLoginPatch login, LauncherRemovePatch remove, LauncherWipePatch wipe, StashService stash, QuestDiceService quests, OutbreakService outbreaks, BotNameService names, ISptLogger<Startup> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        patch.Enable();
        diceRolls.Remember();
        dice.Enable();
        if (abps.Active) abpsLimit.Enable();
        weather.Enable();
        time.Enable();
        menuTime.Enable();
        start.Enable();
        gameStart.Enable();
        stashPatch.Enable();
        sockets.Enable();
        login.Enable();
        remove.Enable();
        wipe.Enable();
        reconnect.Enable();
        if (RaidListPatch.Target is not null) raidList.Enable();
        rounds.ApplyWorld();
        stash.ApplyAll();
        outbreaks.Prepare();
        try { names.Apply(rounds.State.Settings.BotNames); }
        catch (Exception ex) { logger.Error($"[Hideout] Eigene Namen nicht übernommen: {ex.Message}", ex); }
        try { quests.Apply(); }
        catch (Exception ex) { logger.Error($"[Hideout] Quests nicht ausgelost, es gelten die Originale: {ex.Message}", ex); }
        var state = rounds.State;
        logger.Success($"[Hideout] Bereit: {(state.Settings.Ranked ? "gewertet" : "ungewertet")}, PMCs {state.Settings.Mode}, Scavs {state.Settings.ScavMode}, nächste Karte {Maps.Display(state.NextMap)}. Schlüssel: {Path.Combine(storage.Data, "keys.json")}");
        return Task.CompletedTask;
    }
}

[Injectable(InjectionType.Singleton)]
public sealed class RaidEndPatch : AbstractPatch
{
    private static RoundService _rounds = null!;
    private static RaidClock _clock = null!;
    private static ISptLogger<RaidEndPatch> _logger = null!;

    public RaidEndPatch(RoundService rounds, RaidClock clock, ISptLogger<RaidEndPatch> logger) => (_rounds, _clock, _logger) = (rounds, clock, logger);

    protected override MethodBase GetTargetMethod() =>
        typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.EndLocalRaidAsync))!;

    [PatchPrefix]
    public static void Prefix(MongoId sessionId, EndLocalRaidRequestData request, out (PlayerRaid Player, string Map)? __state)
    {
        __state = null;
        try { __state = _rounds.Capture(sessionId, request); }
        catch (Exception ex) { _logger.Error($"[Hideout] Raid-Ergebnis nicht lesbar: {ex.Message}", ex); }
    }

    /// <summary>Fika überspringt das Original bei reinen Zuschauern, die dürfen keine Extract-Punkte bekommen.</summary>
    [PatchPostfix]
    public static void Postfix(MongoId sessionId, EndLocalRaidRequestData request, (PlayerRaid Player, string Map)? __state, bool __runOriginal)
    {
        try { _clock.Leave(sessionId, request.Results?.Result == ExitStatus.TRANSIT); }
        catch (Exception ex) { _logger.Error($"[Hideout] Raid-Ende für die Uhr nicht vermerkt: {ex.Message}", ex); }
        if (__state is not { } result || !__runOriginal) return;
        try { _rounds.Commit(result.Player, result.Map); }
        catch (Exception ex) { _logger.Error($"[Hideout] Raid-Ergebnis nicht gespeichert: {ex.Message}", ex); }
    }
}
