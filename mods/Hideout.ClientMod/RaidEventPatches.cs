using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Comfort.Common;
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

    public static void Begin(GameWorld world)
    {
        End();
        try
        {
            if (!FikaBackendUtils.IsHeadless && RaidConditions.LampMaps.Contains(world.LocationId.ToLowerInvariant(), StringComparer.Ordinal)) _blackout = new Blackout();
            _answer = Task.Run(Ask);
            _ticker = world.gameObject.AddComponent<RaidEventTicker>();
        }
        catch (Exception ex) { Fail(ex); }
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
        try
        {
            if (_answer.Result is not { } events || _blackout is null || events.BlackoutEnd <= 0) { _answer = null; return; }
            _blackout.Tick(events, Clock());
        }
        catch (Exception ex) { Fail(ex); }
    }

    /// <summary>Sekunden seit Raidbeginn. Fika gibt allen dieselbe Startzeit, auch wer später dazukommt. Davor 0.</summary>
    private static double Clock()
    {
        var timer = Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance.GameTimer : null;
        return timer is null || timer.Status == GameTimer.EGameTimerStatus.Unknown ? 0 : timer.PastTime.TotalSeconds;
    }

    /// <summary>Stellt alles zurück. Läuft am Raid-Ende, beim Abräumen der Karte und vor jedem neuen Raid.</summary>
    public static void End()
    {
        var blackout = _blackout;
        (_answer, _ticker, _blackout) = (null, null, null);
        try { blackout?.Restore(); }
        catch (Exception ex) { Plugin.LogSource.LogError($"Raid-Bedingungen nicht ganz zurückgestellt: {ex.GetType().Name}"); }
    }

    public static void Destroyed(RaidEventTicker ticker)
    {
        // Räumt das Spiel die alte Karte erst nach dem nächsten Start ab, darf das den neuen Raid nicht beenden
        if (ReferenceEquals(ticker, _ticker)) End();
    }

    private static void Fail(Exception ex)
    {
        Plugin.LogSource.LogError($"Raid-Bedingungen nicht vollständig, der Raid läuft normal weiter: {ex.GetType().Name}");
        End();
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

public class RaidEventTicker : MonoBehaviour
{
    public RaidEventTicker(IntPtr pointer) : base(pointer) { }

    private void Update() => RaidEventRunner.Tick();
    private void OnDestroy() => RaidEventRunner.Destroyed(this);
}
