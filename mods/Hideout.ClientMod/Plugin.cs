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

    public override void Load()
    {
        LogSource = Log;
        // Vor dem Anmelden lesen, danach steht die neue Vorgabe in der Datei
        var oldMic = File.Exists(Config.ConfigFilePath) && OpenMic.HasOldDefault(File.ReadAllText(Config.ConfigFilePath));
        OpenMicOn = Config.Bind("Voice", "OpenMic", true, "Im Sprachchat ohne Sprechtaste sprechen. Die Sprechtaste schaltet dann stumm.");
        if (oldMic) OpenMicOn.Value = true;
        // Eigene Komponenten kennt das Spiel erst nach der Anmeldung
        try { Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log); }
        catch (Exception ex) { Log.LogError($"Komponenten nicht angemeldet: {ex.Message}"); }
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
        ModulePatch.Summarise("Hideout Control");

        FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(_ => TeamTracker.Begin());
        FikaEventDispatcher.SubscribeEvent<FikaGameEndedEvent>(_ => { RaidEventRunner.End(); TeamTracker.End(); PlanClient.Reset(); });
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

    public static RaidPlan Current => _plan;

    public static void Reset() => (_plan, _map) = (null, null);

    /// <summary>Liefert null, wenn der Server nicht antwortet. Der Raid läuft dann als normaler Coop-Raid.</summary>
    public static RaidPlan Fetch(string map = null)
    {
        // Ein Headless-Host ist kein Mitspieler und darf keinen Teamplatz belegen
        if (FikaBackendUtils.IsHeadless) return null;
        _map = map?.ToLowerInvariant() ?? _map;
        if (_map is null) return null;
        try
        {
            // ServerGuid bleibt bei einem Transit gleich, erst mit der Karte ist die Kennung eindeutig
            var raid = $"{FikaBackendUtils.ServerGuid:N}{new string(_map.Where(char.IsLetterOrDigit).ToArray())}";
            var json = Send(HttpMethod.Get, $"/hideout/client/plan?raid={raid}&map={Uri.EscapeDataString(_map)}", null);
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
        if (_plan is null || _plan.Mode == TeamMode.OneTeam) return true;
        var entry = _plan.Roster.FirstOrDefault(match);
        // Wer nach mir geladen hat, fehlt noch in meiner Liste
        entry ??= Fetch()?.Roster.FirstOrDefault(match);
        return entry is not null && entry.Team == _plan.Team;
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
