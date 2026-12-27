using System.Collections;
using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Weather;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Stellt die Uhr nach jedem Raid neu, gemeinsam für den ganzen Server. Sie springt nur, wenn niemand mehr im Raid ist, und nur in dem Moment, in dem ein Menü nach der Zeit fragt.
/// So zeigt das Menü immer die Zeit, mit der auch der Server die Bots ausrüstet.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidClock(RoundService rounds, ProfileActivityService activity, TimeUtil time, IServiceProvider services, Storage storage, ISptLogger<RaidClock> logger)
{
    /// <param name="Offset">Verschiebung der Uhr in Sekunden, 0 ist die Zeit von Tarkov.</param>
    /// <param name="Played">Seit dem letzten Sprung hat ein Raid begonnen.</param>
    /// <param name="Raids">Wer im Raid ist und wann das spätestens vorbei sein muss.</param>
    private sealed record Saved(int Offset, bool Played, Dictionary<string, long> Raids);

    /// <summary>Wer so lange nichts schickt, ist abgestürzt. Das Spiel meldet sich sonst auch im Raid regelmäßig.</summary>
    private const int Silence = 600;
    private const int LongestRaid = 3 * 3600, LongestTransit = 600;

    private readonly Lock _gate = new();
    private readonly long _started = time.GetTimeStamp();
    private Saved? _state;
    private bool _matchSeen;
    private Func<int>? _matches;
    private string StatePath => Path.Combine(storage.Data, "clock.json");
    private Saved State => _state ??= storage.Read<Saved>(StatePath) ?? new Saved(0, false, []);

    public int Offset { get { lock (_gate) return State.Offset; } }

    public void Enter(MongoId player)
    {
        lock (_gate)
        {
            _matchSeen |= Matches() > 0;
            State.Raids[player.ToString()] = time.GetTimeStamp() + LongestRaid;
            Save(State with { Played = true });
        }
    }

    /// <summary>Bei einem Transit geht es gleich auf der nächsten Karte weiter, ohne dass der Client die Zeit neu abfragt.</summary>
    public void Leave(MongoId player, bool transit)
    {
        lock (_gate)
        {
            if (transit) State.Raids[player.ToString()] = time.GetTimeStamp() + LongestTransit;
            else State.Raids.Remove(player.ToString());
            Save(State with { Played = true });
        }
    }

    /// <summary>Wer das Spiel neu startet, war nach einem Absturz sicher nicht mehr im Raid.</summary>
    public void Restarted(MongoId player)
    {
        lock (_gate) if (State.Raids.Remove(player.ToString())) Save(State);
    }

    public void Advance()
    {
        lock (_gate)
        {
            var random = ConditionSettings.Clean(rounds.State.Settings.Conditions).Time;
            if (!(random ? State.Played || State.Offset == 0 : State.Offset != 0) || Busy()) return;
            Save(new Saved(random ? Random.Shared.Next(1, 86400) : 0, false, []));
            storage.Roll(new { dice = "time", time = DateTimeOffset.UtcNow, State.Offset });
        }
    }

    private bool Busy()
    {
        // Fika führt jedes Match, bis der Host es verlässt, auch wenn er längst tot ist. Bricht seine Verbindung ab, räumt Fika nach wenigen Minuten selbst auf
        if (Matches() > 0) return _matchSeen = true;
        if (_matchSeen) State.Raids.Clear();
        _matchSeen = false;
        // Ohne Fika, und nach einem Neustart des Servers mitten im Raid
        var now = time.GetTimeStamp();
        foreach (var (player, latest) in State.Raids.ToList())
            if (now > latest || now - Math.Max(activity.GetLastActive(player) ?? 0, _started) > Silence) State.Raids.Remove(player);
        return State.Raids.Count > 0;
    }

    /// <summary>Fika ist keine feste Voraussetzung, deshalb über den Namen.</summary>
    private int Matches()
    {
        if (_matches is null)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("FikaServer.Services.MatchService")).FirstOrDefault(type => type is not null);
            var matches = type is null || services.GetService(type) is not { } service ? null : type.GetProperty("Matches")?.GetValue(service) as ICollection;
            if (type is not null && matches is null) logger.Warning("[Hideout] Fikas Raidliste ist nicht lesbar, die Uhr richtet sich nur nach Start und Ende der einzelnen Spieler");
            _matches = () => matches?.Count ?? 0;
        }
        return _matches();
    }

    private void Save(Saved state) => storage.Write(StatePath, _state = state);
}

/// <summary>Grundlage für alles: Menü, Raid, Wetter und Nachtausrüstung der Bots rechnen mit dieser Zeit.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidTimePatch : AbstractPatch
{
    private static RaidClock _clock = null!;

    public RaidTimePatch(RaidClock clock) => _clock = clock;

    protected override MethodBase GetTargetMethod() => typeof(WeatherHelper).GetMethod(nameof(WeatherHelper.GetInRaidTime), [typeof(long)])!;

    [PatchPostfix]
    public static void Postfix(ref DateTime __result) => __result = __result.AddSeconds(_clock.Offset);
}

[Injectable(InjectionType.Singleton)]
public sealed class MenuTimePatch : AbstractPatch
{
    private static RaidClock _clock = null!;
    private static WeatherHelper _helper = null!;
    private static ISptLogger<MenuTimePatch> _logger = null!;

    public MenuTimePatch(RaidClock clock, WeatherHelper helper, ISptLogger<MenuTimePatch> logger) => (_clock, _helper, _logger) = (clock, helper, logger);

    protected override MethodBase GetTargetMethod() => typeof(WeatherController).GetMethod(nameof(WeatherController.Generate))!;

    [PatchPrefix]
    public static void Prefix()
    {
        try { _clock.Advance(); }
        catch (Exception ex) { _logger.Error($"[Hideout] Uhr nicht gestellt, sie läuft normal weiter: {ex.Message}", ex); }
    }

    [PatchPostfix]
    public static void Postfix(WeatherData __result)
    {
        if (__result.Weather is { } weather) __result.Weather = Retime(weather, _helper);
    }

    /// <summary>SPT berechnet die Vorhersage für einen ganzen Tag im Voraus, ihre Uhrzeiten stammen also noch von vor dem Sprung.</summary>
    public static Weather Retime(Weather weather, WeatherHelper helper) => weather.Timestamp is { } at ? weather with { Time = Show(helper.GetInRaidTime(at)) } : weather;

    public static string Show(DateTime inRaid) => $"{inRaid.FormatToBsgDate()} {inRaid.GetBsgFormattedWeatherTime()}";
}

[Injectable(InjectionType.Singleton)]
public sealed class RaidStartPatch : AbstractPatch
{
    private static RaidClock _clock = null!;
    private static ISptLogger<RaidStartPatch> _logger = null!;

    public RaidStartPatch(RaidClock clock, ISptLogger<RaidStartPatch> logger) => (_clock, _logger) = (clock, logger);

    protected override MethodBase GetTargetMethod() => typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.StartLocalRaidAsync))!;

    /// <summary>Fika ersetzt das Original. Ein Postfix läuft trotzdem immer.</summary>
    [PatchPostfix]
    public static void Postfix(MongoId sessionId)
    {
        try { _clock.Enter(sessionId); }
        catch (Exception ex) { _logger.Error($"[Hideout] Raidbeginn für die Uhr nicht vermerkt: {ex.Message}", ex); }
    }
}

[Injectable(InjectionType.Singleton)]
public sealed class GameStartPatch : AbstractPatch
{
    private static RaidClock _clock = null!;
    private static ISptLogger<GameStartPatch> _logger = null!;

    public GameStartPatch(RaidClock clock, ISptLogger<GameStartPatch> logger) => (_clock, _logger) = (clock, logger);

    protected override MethodBase GetTargetMethod() => typeof(GameController).GetMethod(nameof(GameController.GameStart))!;

    [PatchPostfix]
    public static void Postfix(MongoId sessionId)
    {
        try { _clock.Restarted(sessionId); }
        catch (Exception ex) { _logger.Error($"[Hideout] Neustart des Spiels für die Uhr nicht vermerkt: {ex.Message}", ex); }
    }
}
