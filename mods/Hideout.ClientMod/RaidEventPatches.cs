using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Comfort.Common;
using CommonAssets.Scripts.ArtilleryShelling;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using HarmonyLib;
using Hideout.Shared;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Hideout.ClientMod;

/// <summary>Bis hierher haben Mitspieler auf den Host gewartet, der Server hat also schon gewürfelt. Die Karte ist geladen, der Raid läuft noch nicht.</summary>
internal class RaidEventPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BaseGameController), nameof(BaseGameController.InitShellingController));

    [PatchPostfix]
    public static void Postfix(GameWorld gameWorld) => RaidEventRunner.Begin(gameWorld);
}

/// <summary>
/// Löst aus, was der Server für diesen Raid gewürfelt hat. Meldungen nennen nie, worum es geht, sonst stünde das Ergebnis im Log.
/// </summary>
internal static class RaidEventRunner
{
    private static Task<RaidEvents> _answer;
    private static RaidEventTicker _ticker;
    private static Blackout _blackout;
    private static Shelling _shelling;
    private static string _map;
    private static bool _planned;

    public static void Begin(GameWorld world)
    {
        End();
        Try(() =>
        {
            _map = world.LocationId;
            _answer = Task.Run(Ask);
            _ticker = world.gameObject.AddComponent<RaidEventTicker>();
        });
        Try(() => { if (!FikaBackendUtils.IsHeadless && RaidConditions.LampMaps.Contains(_map.ToLowerInvariant(), StringComparer.Ordinal)) _blackout = new Blackout(); });
    }

    private static async Task<RaidEvents> Ask()
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return JsonSerializer.Deserialize<RaidEvents>(PlanClient.Send(System.Net.Http.HttpMethod.Get, "/hideout/client/event", null), PlanClient.Options); }
            catch (Exception ex)
            {
                if (attempt < 3) { await Task.Delay(5000).ConfigureAwait(false); continue; }
                Plugin.LogSource.LogWarning($"Keine Raid-Bedingungen vom Server, der Raid läuft normal weiter: {ex.Message}");
                return null;
            }
        }
    }

    public static void Tick()
    {
        if (_answer is not { IsCompleted: true }) return;
        if (_answer.Result is not { } events) { _answer = null; return; }
        if (!_planned)
        {
            _planned = true;
            // Nach dem Start liest das Spiel die Einstellung nicht mehr
            if (events.Shelling > 0 && FikaBackendUtils.IsServer) Try(() => { if (Clock() <= 0) (_shelling = new Shelling(_map)).Plan(events.Shelling); });
        }
        if (events.BlackoutEnd <= 0 || _blackout is not { } blackout) return;
        if (Try(() => blackout.Tick(events, Clock()))) return;
        _blackout = null;
        Try(blackout.Restore);
    }

    /// <summary>Sekunden seit Raidbeginn. Fika gibt allen dieselbe Startzeit, auch wer später dazukommt. Davor 0.</summary>
    private static double Clock()
    {
        var timer = Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance.GameTimer : null;
        return timer is null || timer.Status == GameTimer.EGameTimerStatus.Unknown ? 0 : Math.Max(0, timer.PastTime.TotalSeconds);
    }

    /// <summary>Stellt alles zurück. Läuft am Raid-Ende, beim Abräumen der Karte und vor jedem neuen Raid.</summary>
    public static void End()
    {
        var (blackout, shelling) = (_blackout, _shelling);
        (_answer, _ticker, _blackout, _shelling, _planned) = (null, null, null, null, false);
        Try(() => shelling?.Restore());
        Try(() => blackout?.Restore());
    }

    /// <summary>Jeder Teil für sich: Geht einer schief, laufen die übrigen und der Raid weiter.</summary>
    private static bool Try(Action part)
    {
        try { part(); return true; }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Raid-Bedingungen nicht vollständig, der Raid läuft normal weiter: {ex.GetType().Name}");
            return false;
        }
    }

    public static void Destroyed(RaidEventTicker ticker)
    {
        // Räumt das Spiel die alte Karte erst nach dem nächsten Start ab, darf das den neuen Raid nicht beenden
        if (_ticker is not null && ticker.Pointer == _ticker.Pointer) End();
    }
}

/// <summary>
/// Schaltet nur die Lampen, nicht die Stromversorgung: Türen, Schalter, Ausgänge und die Lampen der Spieler merken davon nichts.
/// „Enabled“ ist die Sperre des Spiels selbst. Eine gesperrte Lampe merkt sich, was Schalter inzwischen von ihr wollen, und holt es danach nach.
/// </summary>
internal sealed class Blackout
{
    private const int LampsPerFrame = 100;

    private sealed class Lamp
    {
        public LampController Controller;
        public Turnable.EState Loaded;
        public bool Dark, Timed;
    }

    private readonly List<Lamp> _lamps = [];
    private int _next, _dark;
    private bool? _rejoined;

    /// <summary>Einmal beim Laden suchen, im Raid würde das ruckeln.</summary>
    public Blackout()
    {
        foreach (var lamp in LocationScene.GetAllObjects<LampController>(true))
            if (lamp != null) _lamps.Add(new Lamp { Controller = lamp, Loaded = lamp.LampState });
    }

    /// <summary>Geht reihum durch die Lampen. Das verteilt die Arbeit und erwischt auch solche, die das Spiel erst später einschaltet.</summary>
    public void Tick(RaidEvents events, double time)
    {
        var dark = time >= events.BlackoutStart && time < events.BlackoutEnd;
        if (!dark && _dark == 0) return;
        // Beim Wiederverbinden übernimmt Fika den Lampenzustand des Hosts, und dort ist es gerade dunkel
        if (dark) _rejoined ??= FikaBackendUtils.IsReconnect && time > events.BlackoutStart + 5;
        for (var i = Math.Min(LampsPerFrame, _lamps.Count); i > 0; i--)
        {
            _next = (_next + 1) % _lamps.Count;
            Switch(_lamps[_next], dark);
        }
    }

    public void Restore()
    {
        if (_dark == 0) return;
        foreach (var lamp in _lamps) Switch(lamp, false);
    }

    private void Switch(Lamp lamp, bool dark)
    {
        if (!dark && !lamp.Dark) return;
        try
        {
            var controller = lamp.Controller;
            if (controller == null) Forget(lamp);
            else if (!dark)
            {
                Forget(lamp);
                if (lamp.Timed) controller.isTimeOfDayDependant = true;
                controller.Enabled = true;
            }
            // Zerschossene bleiben, wie sie sind. Vor ihrem Start kennt eine Lampe ihren Zustand noch nicht
            else if (controller.Enabled && controller._started && controller.LampState != Turnable.EState.Destroyed)
            {
                if (!lamp.Dark)
                {
                    if (_rejoined == true && controller._disabledState == Turnable.EState.Off) controller._disabledState = lamp.Loaded;
                    // Lampen mit Zeitschaltung gingen sonst trotz Sperre an
                    lamp.Timed = controller.isTimeOfDayDependant;
                    controller.isTimeOfDayDependant = false;
                    lamp.Dark = true;
                    _dark++;
                }
                controller.Enabled = false;
            }
        }
        // Eine einzelne kaputte Lampe soll die übrigen nicht aufhalten
        catch (Exception) { Forget(lamp); }
    }

    private void Forget(Lamp lamp)
    {
        if (lamp.Dark) _dark--;
        lamp.Dark = false;
    }
}

/// <summary>
/// Schaltet den geplanten Beschuss ein, den Tarkov für diese Karten fertig mitbringt. Der Regler des Hosts liest die Einstellung beim Start des Raids,
/// schießt dann selbst, und Fika verteilt die Geschosse. Die Einstellung gilt für das ganze Spiel und muss danach zurück.
/// </summary>
internal sealed class Shelling(string map)
{
    private readonly Il2CppSystem.Collections.Generic.Dictionary<string, ArtilleryShellingMapConfiguration> _maps = Singleton<GlobalConfiguration>.Instance.ArtilleryShelling.ArtilleryMapsConfigs;
    private ArtilleryShellingMapConfiguration _original;

    public void Plan(int start)
    {
        if (!_maps.ContainsKey(map)) return;
        // Ein Wertetyp: Jeder Zugriff liefert eine eigene Kopie, erst das Zurückschreiben ändert etwas
        var (original, changed) = (_maps[map], _maps[map]);
        if (original.PlanedShellingOn) return;
        changed.PlanedShellingOn = true;
        changed.InitShellingTimer = start;
        _original = original;
        _maps[map] = changed;
    }

    public void Restore()
    {
        if (_original is null) return;
        _maps[map] = _original;
        _original = null;
    }
}

/// <summary>
/// Schaltet beim Host Tarkovs Steuerung der Zombies ein, wenn der Server diesem Raid einen Infektionsgrad gegeben hat. Ohne den Schalter stehen Infizierte nur herum, und es kommt keine Horde.
/// Er gilt für das ganze Spiel, deshalb setzt ihn jeder Raid neu.
/// </summary>
internal class OutbreakPatch : ModulePatch
{
    private static bool? _original;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsEventsController), nameof(BotsEventsController.Activate));

    [PatchPrefix]
    public static void Prefix(BotsEventsController __instance)
    {
        try
        {
            var core = BotInternalSettingsController.Core;
            _original ??= core.ACTIVE_HALLOWEEN_ZOMBIES_EVENT;
            core.ACTIVE_HALLOWEEN_ZOMBIES_EVENT = _original.Value || __instance.BotHalloweenWithZombies is { InfectionPercentage: > 0 };
        }
        catch (Exception ex) { Plugin.LogSource.LogError($"Raid-Bedingungen nicht vollständig, der Raid läuft normal weiter: {ex.GetType().Name}"); }
    }
}

public class RaidEventTicker : MonoBehaviour
{
    public RaidEventTicker(IntPtr pointer) : base(pointer) { }

    private void Update() => RaidEventRunner.Tick();
    private void OnDestroy() => RaidEventRunner.Destroyed(this);
}
