using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Dissonance;
using Comfort.Common;
using Dissonance.Audio.Playback;
using Dissonance.Integrations.MirrorIgnorance;
using Diz.Binding;
using EFT;
using EFT.Settings;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.VOIP;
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

/// <summary>
/// Fika wartet beim Laden ohne Zeitlimit auf den Sprachchat. Startet der nicht, hängt der Raid für immer bei „Coop game created“.
/// Nach Ablauf der Frist geht es deshalb ohne Sprachchat weiter.
/// </summary>
internal static class VoiceStart
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public static async Task Guard(Task start)
    {
        if (!Plugin.VoiceSwitchedOn.Value && !FikaBackendUtils.IsHeadless)
            try { Singleton<SettingsManager>.Instance.Sound.Settings.VoipEnabled.Value = true; }
            catch (Exception ex) { Plugin.LogSource.LogWarning($"Sprachchat des Spiels nicht eingeschaltet: {ex.Message}"); }
        if (!start.IsCompleted && !FikaBackendUtils.IsHeadless && !FikaGlobals.VOIPHandler.MicrophoneChecked)
        {
            // Dann startet Fika den Sprachchat gar nicht erst, wartet aber trotzdem auf ihn
            Plugin.LogSource.LogWarning("Kein Mikrofon gefunden, der Raid läuft ohne Sprachchat");
            FikaGlobals.NetworkManager.AllowVOIP = false;
            return;
        }
        var clock = Stopwatch.StartNew();
        while (!start.IsCompleted)
        {
            if (clock.Elapsed > Limit)
            {
                Plugin.LogSource.LogError($"Sprachchat startet nicht, der Raid läuft ohne ihn weiter. Mikrofon erkannt: {FikaGlobals.VOIPHandler.MicrophoneChecked}, Sprachmodul geladen: {DissonanceComms.Instance != null}");
                // Sonst greift Fika später auf den fehlenden Sprachchat zu
                FikaGlobals.NetworkManager.AllowVOIP = false;
                return;
            }
            // Wie Fika selbst, damit es danach im Hauptthread weitergeht
            await Task.Yield();
        }
        await start;
    }
}

internal class HostVoiceStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FikaServer), nameof(FikaServer.InitializeVOIP));

    [PatchPostfix]
    public static void Postfix(ref Task __result) => __result = VoiceStart.Guard(__result);
}

internal class ClientVoiceStartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FikaClient), nameof(FikaClient.InitializeVOIP));

    [PatchPostfix]
    public static void Postfix(ref Task __result) => __result = VoiceStart.Guard(__result);
}

/// <summary>
/// Das Sprachmodul nimmt das erste Netzwerkbauteil am Objekt. Fika 3.0.0 entfernt das alte erst am Ende des Frames, also startet das
/// falsche und Fika wartet ewig auf das eigene. Nach 3.0.0 in Fika behoben (f916dd91), dann findet der Patch nichts mehr zu tun.
/// </summary>
internal class VoiceNetworkPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(DissonanceComms), nameof(DissonanceComms.Initialize));

    [PatchPrefix]
    public static void Prefix(DissonanceComms __instance)
    {
        if (__instance.GetComponent<FikaCommsNetwork>() == null) return;
        foreach (var network in __instance.GetComponents<MirrorIgnoranceCommsNetwork>())
            if (network.TryCast<FikaCommsNetwork>() is null) UnityEngine.Object.DestroyImmediate(network);
    }
}

/// <summary>
/// Tarkov gibt Mitspielern im Sprachchat ihre Spielernummer, Fika meldet sie dort aber mit der Profil-ID an. Ohne Angleichung bleibt
/// es still. Nach 3.0.0 in Fika behoben (dcf7c634).
/// </summary>
internal class VoiceIdPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ObservedPlayer), nameof(ObservedPlayer.InitVoip));

    [PatchPrefix]
    public static void Prefix(ObservedPlayer __instance, Player.EVoipState voipState)
    {
        if (voipState == Player.EVoipState.Available) __instance.VoipID = __instance.ProfileId;
    }
}

/// <summary>
/// Fika hängt den Lautstärkeregler des Sprachchats an den eigenen Sendekanal. Er änderte also, wie laut man bei anderen ankommt.
/// Gesendet wird jetzt immer voll, der Regler wirkt in <see cref="VoiceVolumePatch"/> auf das, was man selbst hört.
/// </summary>
internal class VoiceSendPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ObservedPlayer), "ChangeVoipDeviceSensitivity");

    [PatchPrefix]
    public static void Prefix(ref int value) => value = 100;
}

/// <summary>Lautstärke der Mitspieler: Regler des Spiels mal Verstärkung. Das Sprachmodul lässt über seine Schnittstelle höchstens 100 % zu.</summary>
internal class VoiceVolumePatch : ModulePatch
{
    private static float _next;
    private static bool _broken;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FikaPlayer).Assembly.GetType("Fika.Core.Networking.VOIP.FikaVOIPController", true), "Update");

    [PatchPostfix]
    public static void Postfix()
    {
        // Das Sprachmodul setzt den Wert bei neuen Stimmen zurück, deshalb regelmäßig statt einmal
        if (_broken || (Time.unscaledTime < _next && _next - Time.unscaledTime <= 0.5f)) return;
        _next = Time.unscaledTime + 0.5f;
        try
        {
            if (!CoopHandler.TryGetCoopHandler(out var handler) || handler == null) return;
            var gain = VoiceSettings.Gain(Singleton<SettingsManager>.Instance.Sound.Settings.VoiceChatVolume.Value, Plugin.VoiceBoost.Value);
            foreach (var player in handler.HumanPlayers)
            {
                if (player == null || player.IsYourPlayer) continue;
                var source = player.VoipAudioSource;
                if (source == null) continue;
                var voice = source.GetComponent<VoicePlayback>();
                if (voice == null || Mathf.Approximately(voice._Dissonance_Audio_Playback_IVoicePlaybackInternal_PlaybackVolume_k__BackingField, gain)) continue;
                voice._Dissonance_Audio_Playback_IVoicePlaybackInternal_PlaybackVolume_k__BackingField = gain;
                Plugin.LogSource.LogInfo($"Stimme eines Mitspielers auf {gain:P0}");
            }
        }
        catch (Exception ex)
        {
            _broken = true;
            Plugin.LogSource.LogError($"Lautstärke der Mitspieler nicht einstellbar: {ex.Message}");
        }
    }
}
