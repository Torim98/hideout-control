using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Hideout.Shared;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace Hideout.ClientMod;

[BepInPlugin("io.github.torim98.hideoutcontrol", "Hideout Control", "0.1.0")]
[BepInDependency("com.sptushonka.core")]
[BepInDependency("com.fika.core")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource LogSource;
    internal static ConfigEntry<bool> OpenMicOn;
    internal static ConfigEntry<int> VoiceBoost;
    internal static ConfigEntry<bool> VoiceSwitchedOn;

    public override void Load()
    {
        LogSource = Log;
        // Vor dem Anmelden lesen, danach steht die neue Vorgabe in der Datei
        var oldMic = File.Exists(Config.ConfigFilePath) && OpenMic.HasOldDefault(File.ReadAllText(Config.ConfigFilePath));
        OpenMicOn = Config.Bind("Voice", "OpenMic", true, "Im Sprachchat ohne Sprechtaste sprechen. Die Sprechtaste schaltet dann stumm.");
        if (oldMic) OpenMicOn.Value = true;
        VoiceBoost = Config.Bind("Voice", "Boost", VoiceSettings.DefaultBoost, new ConfigDescription("Verstärkung der Mitspieler im Sprachchat in Prozent. Wirkt sofort, auch im Raid.", new AcceptableValueRange<int>(VoiceSettings.MinBoost, VoiceSettings.MaxBoost)));
        VoiceSwitchedOn = Config.Bind("Voice", "SwitchedOn", false, "Merker: Der Sprachchat des Spiels wurde einmal eingeschaltet. Wer ihn danach ausschaltet, behält das.");
        SwitchVoiceOn();
        // Eigene Komponenten kennt das Spiel erst nach der Anmeldung
        try { Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log); }
        catch (Exception ex) { Log.LogError($"Komponenten nicht angemeldet: {ex.Message}"); }
        try { KeyHelp.Setup(this); }
        catch (Exception ex) { Log.LogError($"Tastenübersicht nicht verfügbar: {ex.Message}"); }
        // Einzeln abgesichert: Ändert Fika eine Stelle, sollen die übrigen Funktionen weiterlaufen
        Enable(() => new SeparateSpawnPatch());
        Enable(() => new HostSpawnPatch());
        Enable(() => new ClientSpawnPatch());
        Enable(() => new NamePlatePatch());
        Enable(() => new PingPatch());
        Enable(() => new RaidEventPatch());
        Enable(() => new OutbreakPatch());
        Enable(() => new OpenMicPatch());
        Enable(() => new HostVoiceStartPatch());
        Enable(() => new ClientVoiceStartPatch());
        Enable(() => new VoiceNetworkPatch());
        Enable(() => new VoiceIdPatch());
        Enable(() => new VoiceSendPatch());
        Enable(() => new VoiceVolumePatch());
        ModulePatch.Summarise("Hideout Control");

        FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(_ => TeamTracker.Begin());
        FikaEventDispatcher.SubscribeEvent<FikaGameEndedEvent>(_ => { RaidEventRunner.End(); TeamTracker.End(); PlanClient.Reset(); });
    }

    /// <summary>Läuft, bevor das Spiel seine Einstellungen liest. Beim allerersten Start gibt es die Datei noch nicht, dann hilft VoiceStart im Raid aus.</summary>
    private static void SwitchVoiceOn()
    {
        if (VoiceSwitchedOn.Value) return;
        try
        {
            var path = Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "sptSettings", "Sound.ini");
            if (!File.Exists(path)) return;
            var before = File.ReadAllText(path);
            var after = VoiceSettings.SwitchOn(before);
            if (after != before) { File.WriteAllText(path, after); LogSource.LogInfo("Sprachchat des Spiels eingeschaltet"); }
            VoiceSwitchedOn.Value = true;
        }
        catch (Exception ex) { LogSource.LogWarning($"Sprachchat des Spiels nicht eingeschaltet: {ex.Message}"); }
    }

    private static void Enable(Func<ModulePatch> create)
    {
        try { create().Enable(); }
        catch (Exception ex) { LogSource.LogError($"Patch nicht aktiv, Hideout Control ist vermutlich älter als Fika: {ex.Message}"); }
    }
}

/// <summary>Holt die Teamzuordnung vom Server und merkt sie sich bis zum Raid-Ende.</summary>
internal static class PlanClient
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static RaidPlan _plan;
    private static string _map;
    private static bool _scav;

    public static RaidPlan Current => _plan;

    public static void Reset() => (_plan, _map, _scav) = (null, null, false);

    /// <summary>Liefert null, wenn der Server nicht antwortet. Der Raid läuft dann als normaler Coop-Raid.</summary>
    public static RaidPlan Fetch(string map = null, Profile profile = null)
    {
        // Ein Headless-Host ist kein Mitspieler und darf keinen Teamplatz belegen
        if (FikaBackendUtils.IsHeadless) return null;
        _map = map?.ToLowerInvariant() ?? _map;
        if (_map is null) return null;
        if (profile is not null) _scav = profile.Info.Side == EPlayerSide.Savage;
        try
        {
            // ServerGuid bleibt bei einem Transit gleich, erst mit der Karte ist die Kennung eindeutig
            var raid = $"{FikaBackendUtils.ServerGuid:N}{new string(_map.Where(char.IsLetterOrDigit).ToArray())}";
            var json = Send(HttpMethod.Get, $"/hideout/client/plan?raid={raid}&map={Uri.EscapeDataString(_map)}&scav={(_scav ? 1 : 0)}", null);
            _plan = JsonSerializer.Deserialize<RaidPlan>(json, Options);
            Plugin.LogSource.LogInfo($"{_plan.TeamName} in {_plan.Mode}, Raid {_plan.RaidId}");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Kein Teamplan vom Server: {ex.Message}");
        }
        return _plan;
    }

    public static bool IsTeammate(Func<RosterEntry, bool> match)
    {
        if (_plan is null) return true;
        var entry = _plan.Roster.FirstOrDefault(match);
        // Wer nach mir geladen hat, fehlt noch in meiner Liste
        entry ??= Fetch()?.Roster.FirstOrDefault(match);
        // Auch bei „ein Team“ kann jemand auf der anderen Seite sein, Scavs und PMCs teilen sich keins
        return entry is null ? _plan.Mode == TeamMode.OneTeam : entry.Team == _plan.Team;
    }

    public static void SendTelemetry(TeamTelemetry telemetry) => Task.Run(() =>
    {
        try { Send(HttpMethod.Post, "/hideout/client/telemetry", JsonSerializer.Serialize(telemetry, Options)); }
        catch (Exception ex) { Plugin.LogSource.LogWarning($"Teamstatistik nicht übertragen: {ex.Message}"); }
    });

    // Bewusst nicht RequestHandler.GetJson: Der verwürfelt Anfragen nach EFT-Art, unsere Schnittstelle spricht reines JSON
    internal static string Send(HttpMethod method, string path, string body)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var request = RequestHandler.HttpClient.CreateNewHttpRequest(method, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return Task.Run(async () =>
        {
            using var response = await RequestHandler.HttpClient.HttpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }).GetAwaiter().GetResult();
    }
}
