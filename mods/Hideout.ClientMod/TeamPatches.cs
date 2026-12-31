using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Factories;
using Fika.Core.Main.Players;
using HarmonyLib;
using Hideout.Shared;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Hideout.ClientMod;

/// <summary>Namensschild und Lebensbalken nur für das eigene Team.</summary>
internal class NamePlatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FikaHealthBar), nameof(FikaHealthBar.Create));

    [PatchPrefix]
    public static bool Prefix(ObservedPlayer player, ref FikaHealthBar __result)
    {
        if (player == null || PlanClient.Current is not { TeamOnlyNamePlates: true }) return true;
        var name = player.Profile.Info.MainProfileNickname;
        if (PlanClient.IsTeammate(entry => entry.Id == player.ProfileId || entry.Name == name)) return true;
        __result = null;
        return false;
    }
}

/// <summary>Fika schickt Pings an alle, ein Gegner würde also jede Markierung sehen.</summary>
internal class PingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PingFactory), nameof(PingFactory.ReceivePing));

    [PatchPrefix]
    public static bool Prefix(string nickname) => PlanClient.IsTeammate(entry => entry.Name == nickname);
}

/// <summary>Misst alle zwei Sekunden den Abstand zum nächsten lebenden Mitspieler.</summary>
public class TeamTracker : MonoBehaviour
{
    private const float Interval = 2f;
    private const float TogetherMeters = 50f;
    private static TeamTracker _current;

    private RaidPlan _plan;
    private float _wait;
    private double _distance, _together, _measured;

    public TeamTracker(IntPtr pointer) : base(pointer) { }

    public static void Begin()
    {
        var plan = PlanClient.Current;
        if (plan is null || plan.Mode == TeamMode.FreeForAll || !Singleton<GameWorld>.Instantiated) return;
        _current = Singleton<GameWorld>.Instance.gameObject.AddComponent<TeamTracker>();
        _current._plan = plan;
    }

    public static void End()
    {
        var tracker = _current;
        _current = null;
        if (tracker is null || tracker._measured <= 0) return;
        PlanClient.SendTelemetry(new TeamTelemetry(tracker._plan.RaidId, Math.Round(tracker._distance / tracker._measured, 1),
            Math.Round(tracker._together), Math.Round(tracker._measured)));
    }

    private void Update()
    {
        _wait += Time.deltaTime;
        if (_wait < Interval) return;
        var elapsed = _wait;
        _wait = 0;

        var self = Singleton<GameWorld>.Instance?.MainPlayer;
        if (self == null || !self.HealthController.IsAlive || !CoopHandler.TryGetCoopHandler(out var handler) || handler == null) return;

        var nearest = float.MaxValue;
        foreach (var player in handler.HumanPlayers)
        {
            if (player == null || player.IsYourPlayer || !player.HealthController.IsAlive) continue;
            var name = player.Profile.Info.MainProfileNickname;
            var entry = _plan.Roster.FirstOrDefault(entry => entry.Name == name);
            if (entry is null ? _plan.Mode == TeamMode.Teams : entry.Team != _plan.Team) continue;
            nearest = Math.Min(nearest, Vector3.Distance(self.Position, player.Position));
        }
        if (nearest == float.MaxValue) return;

        _distance += nearest * elapsed;
        _measured += elapsed;
        if (nearest <= TogetherMeters) _together += elapsed;
    }
}
