using System.Collections;
using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Hideout.ServerMod;

/// <summary>
/// Scavs und PMCs im selben Raid. Fika führt beim Laden und Auswerten jeden Spieler ohnehin mit seiner eigenen Seite, gesperrt ist nur der Beitritt.
/// Dazu fehlen einem Scav bei einem PMC als Host die Scav-Ausgänge, die SPT nur für die Seite des Hosts einträgt.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class MixedRaidService(RoundService rounds, LocationTable locations)
{
    public bool Enabled => rounds.State.Settings.MixedSides;

    /// <summary>Gleichnamige Ausgänge behalten die Werte der PMCs, der Client nimmt immer den ersten Eintrag.</summary>
    public void AddScavExits(string map, LocationBase location)
    {
        if (!Enabled || location.Exits is null || locations.GetLocation(map)?.AllExtracts is not { } all) return;
        var exits = location.Exits.ToList();
        var known = exits.Select(exit => exit.Name).ToHashSet();
        exits.AddRange(all.Where(exit => string.Equals(exit.Side, "scav", StringComparison.OrdinalIgnoreCase) && known.Add(exit.Name)));
        location.Exits = exits;
    }

    /// <summary>Jeder sieht die Raids so, als hätte der Host seine Seite gewählt.</summary>
    public void ShowAll(IEnumerable raids, string side)
    {
        if (!Enabled) return;
        foreach (var raid in raids)
            if (raid?.GetType().GetProperty("Side") is { CanWrite: true } property && Enum.TryParse(property.PropertyType, side, true, out var value)) property.SetValue(raid, value);
    }

    /// <summary>Fika bietet nach einem Absturz den Charakter auf der Seite des Hosts zur Rückkehr an. Richtig ist der, mit dem man drin war.</summary>
    public void FixReconnect(string session, List<ProfileStatusData> profiles)
    {
        if (profiles.Find(profile => profile.Status == "Busy") is not { } offered || rounds.IsScavInRaid(session) is not { } scav) return;
        if (profiles.Find(profile => profile.ProfileId == session != scav) is not { } right || right == offered) return;
        (right.Status, right.Sid, right.Location) = (offered.Status, offered.Sid, offered.Location);
        (offered.Status, offered.Sid, offered.Location) = ("Free", "", null);
    }
}

/// <summary>Raidliste im Spiel. Ohne Fika gibt es nichts zu ändern.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidListPatch : AbstractPatch
{
    private static MixedRaidService _mixed = null!;
    private static ISptLogger<RaidListPatch> _logger = null!;

    public RaidListPatch(MixedRaidService mixed, ISptLogger<RaidListPatch> logger) => (_mixed, _logger) = (mixed, logger);

    public static MethodBase? Target => AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("FikaServer.Controllers.LocationController")).FirstOrDefault(type => type is not null)?.GetMethod("HandleGetRaids");

    protected override MethodBase GetTargetMethod() => Target!;

    [PatchPostfix]
    public static void Postfix(GetRaidConfigurationRequestData request, object __result)
    {
        try { if (request.Side is { } side && __result is IEnumerable raids) _mixed.ShowAll(raids, side.ToString()); }
        catch (Exception ex) { _logger.Error($"[Hideout] Raidliste nicht für beide Seiten geöffnet: {ex.Message}", ex); }
    }
}

[Injectable(InjectionType.Singleton)]
public sealed class ReconnectPatch : AbstractPatch
{
    private static MixedRaidService _mixed = null!;
    private static ISptLogger<ReconnectPatch> _logger = null!;

    public ReconnectPatch(MixedRaidService mixed, ISptLogger<ReconnectPatch> logger) => (_mixed, _logger) = (mixed, logger);

    protected override MethodBase GetTargetMethod() => typeof(ProfileController).GetMethod(nameof(ProfileController.GetProfileStatus))!;

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, GetProfileStatusResponseData __result)
    {
        try { if (__result.Profiles is { } profiles) _mixed.FixReconnect(sessionId.ToString(), profiles); }
        catch (Exception ex) { _logger.Error($"[Hideout] Seite für die Rückkehr in den Raid nicht geprüft: {ex.Message}", ex); }
    }
}
