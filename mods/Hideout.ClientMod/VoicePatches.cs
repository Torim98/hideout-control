using System;
using System.Reflection;
using Diz.Binding;
using EFT;
using Fika.Core.Main.Players;
using HarmonyLib;
using Hideout.Shared;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Hideout.ClientMod;

/// <summary>
/// Sprechen ohne Taste in Fikas Sprachchat. Fika kennt nur die Sprechtaste und unterbricht nach 20 Sekunden. Gesendet wird trotzdem
/// nur, wenn man wirklich spricht, das erkennt das Spiel selbst.
/// </summary>
internal class OpenMicPatch : ModulePatch
{
    private static readonly Type Controller = typeof(FikaPlayer).Assembly.GetType("Fika.Core.Networking.VOIP.FikaVOIPController", true);
    private static readonly MethodInfo Status = AccessTools.PropertyGetter(Controller, "Status");
    private static readonly MethodInfo Toggle = AccessTools.Method(Controller, "ToggleTalk");

    private static object _current;
    private static OpenMic _mic;
    private static bool _broken;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(Controller, "Update");

    [PatchPostfix]
    public static void Postfix(object __instance)
    {
        if (_broken || !Plugin.OpenMicOn.Value) return;
        try
        {
            if (!ReferenceEquals(_current, __instance)) { Unlimit(__instance); (_current, _mic) = (__instance, new OpenMic()); }
            // Ohne Mikrofon legt Fika den Status nie an
            if (Status.Invoke(__instance, null) is not BindableState<EVoipControllerStatus> status) return;
            var state = status.Value switch { EVoipControllerStatus.Ready => MicState.Ready, EVoipControllerStatus.Talking => MicState.Talking, _ => MicState.Unavailable };
            if (_mic.Step(state, Time.realtimeSinceStartupAsDouble)) Toggle.Invoke(__instance, null);
        }
        catch (Exception ex)
        {
            // Jeden Frame derselbe Fehler würde das Log fluten, die Sprechtaste geht weiterhin
            _broken = true;
            Plugin.LogSource.LogError($"Sprechen ohne Taste nicht möglich: {(ex.InnerException ?? ex).Message}");
        }
    }

    private static void Unlimit(object controller)
    {
        AccessTools.Property(Controller, "SpeakingSecondsLimit").SetValue(controller, TimeSpan.FromHours(12));
        AccessTools.Property(Controller, "SpeakingSecondsInterval").SetValue(controller, TimeSpan.FromHours(12));
        if (AccessTools.Field(Controller, "_checker").GetValue(controller) is not { } checker) return;
        AccessTools.Field(checker.GetType(), "_timeStates").SetValue(checker, null);
        AccessTools.Field(checker.GetType(), "_activationsLimit").SetValue(checker, (byte)0);
    }
}
