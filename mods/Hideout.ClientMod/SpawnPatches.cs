using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.Communications;
using EFT.Game.Spawning;
using Fika.Core.Main.GameMode;
using Fika.Core.Main.Utils;
using HarmonyLib;
using Hideout.Shared;
using SPTushonka.Reflection.Patching;

namespace Hideout.ClientMod;

/// <summary>
/// Normalerweise fragt ein Client den Host nach dessen Spawnpunkt. Startet sein Team woanders, soll er selbst wählen,
/// genau das macht Fika bei „DifferentPlaces“.
/// </summary>
internal class SeparateSpawnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ClientGameController), nameof(ClientGameController.ReceiveSpawnPoint));

    [PatchPrefix]
    public static void Prefix(ClientGameController __instance, Profile profile)
    {
        // Nach einem Verbindungsabbruch steht der Spieler schon irgendwo auf der Karte
        if (FikaBackendUtils.IsReconnect) return;
        var plan = PlanClient.Fetch(__instance.Location.Id, profile);
        if (plan is not { OwnSpawn: true }) return;
        __instance.RaidSettings.PlayersSpawnPlace = EPlayersSpawnPlace.DifferentPlaces;
    }
}

internal class HostSpawnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(HostGameController), nameof(HostGameController.CreateSpawnSystem));

    [PatchPostfix]
    public static void Postfix(HostGameController __instance, Profile profile)
    {
        PlanClient.Fetch(__instance.Location.Id, profile);
        TeamSpawn.Apply(__instance, profile);
    }
}

internal class ClientSpawnPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ClientGameController), nameof(ClientGameController.CreateSpawnSystem));

    [PatchPostfix]
    public static void Postfix(ClientGameController __instance, Profile profile)
    {
        if (TeamSpawn.Apply(__instance, profile) is not { } point) return;
        __instance.ClientSpawnPosition = point.Position;
        __instance.ClientSpawnRotation = point.Rotation;
    }
}

internal static class TeamSpawn
{
    private static readonly FieldInfo Points = AccessTools.Field(typeof(BaseGameController), "_spawnPoints");
    private static readonly FieldInfo Selected = AccessTools.Field(typeof(BaseGameController), "_spawnPoint");

    /// <summary>Ersetzt den von Fika gewählten Spawnpunkt. Mitglieder eines Teams bekommen denselben Punkt, so wie Fika im Coop.</summary>
    public static ISpawnPoint Apply(BaseGameController controller, Profile profile)
    {
        var plan = PlanClient.Current;
        if (plan is null) return null;
        Announce(plan, profile);
        if (!plan.OwnSpawn) return null;

        try
        {
            var scav = profile.Info.Side == EPlayerSide.Savage;
            var points = new Dictionary<string, ISpawnPoint>();
            foreach (var entry in ((SpawnPointsCollection)Points.GetValue(controller))._dictionary)
            {
                var point = entry.Key;
                if (!point.Categories.HasFlag(ESpawnCategoryMask.Player) || (!scav && string.IsNullOrEmpty(point.Infiltration))) continue;
                // USEC und BEAR müssen dieselbe Liste sehen, sonst rechnen Teamkameraden verschiedene Punkte aus
                var allowed = scav ? point.Sides.HasFlag(EPlayerSideMask.Savage) : (point.Sides & (EPlayerSideMask.Usec | EPlayerSideMask.Bear)) != 0;
                if (allowed) points[point.Id] = point;
            }
            // Reine Scav-Startpunkte haben kein Startgebiet. Die übrigen teilen sich Scavs mit PMCs, sie sind nur die zweite Wahl
            if (scav && points.Values.Any(point => string.IsNullOrEmpty(point.Infiltration)))
                foreach (var shared in points.Values.Where(point => !string.IsNullOrEmpty(point.Infiltration)).ToList()) points.Remove(shared.Id);
            if (points.Count == 0) throw new InvalidOperationException("Karte hat keine passenden Spawnpunkte");

            var pick = SpawnPlanner.Pick(points.Values.Select(p => new SpawnCandidate(p.Id, p.Position.x, p.Position.y, p.Position.z)), plan.Seed, plan.Team);
            var chosen = points[pick.Id];
            Selected.SetValue(controller, chosen);
            // Bestimmt auch, welche Ausgänge offen sind
            controller.InfiltrationPoint = string.IsNullOrEmpty(chosen.Infiltration) ? "MissingInfiltration" : chosen.Infiltration;
            Plugin.LogSource.LogInfo($"{plan.TeamName} startet an {chosen.Id} ({chosen.Infiltration}), Auswahl aus {points.Count} Punkten");
            return chosen;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogError($"Team-Spawn nicht möglich, es bleibt beim normalen Spawn: {ex}");
            return null;
        }
    }

    private static void Announce(RaidPlan plan, Profile profile)
    {
        var mates = plan.Roster.Where(entry => entry.Team == plan.Team).Select(entry => entry.Name);
        var team = plan.Mode switch
        {
            TeamMode.FreeForAll => profile.Info.Side == EPlayerSide.Savage ? "Jeder Scav für sich" : "Alle gegen alle",
            TeamMode.Teams => $"Team {plan.TeamName}: {string.Join(", ", mates)}",
            _ => "Alle in einem Team",
        };
        NotificationManager.DisplayMessageNotification($"{team} · {(plan.Ranked ? "gewertet" : "ohne Wertung")}", ENotificationDurationType.Long);
    }
}
