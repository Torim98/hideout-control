using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt alles außer den Gegnern. Verändert wie der Gegner-Würfel nur die Kopie der Karte, die SPT für diesen Raid anlegt.
/// Jeder Teil ist einzeln abgesichert: Schlägt einer fehl, gilt dort das Original.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidConditionsService(RoundService rounds, Storage storage, ISptLogger<RaidConditionsService> logger)
{
    public void Apply(string name, LocationBase location)
    {
        var map = name.ToLowerInvariant();
        if (!RaidDice.Maps.Contains(map)) return;
        var settings = ConditionSettings.Clean(rounds.State.Settings.Conditions);
        Try("Airdrops", () => Airdrops(settings, map, location));
    }

    private void Try(string part, Action roll)
    {
        try { roll(); }
        catch (Exception ex) { logger.Error($"[Hideout] {part} nicht gewürfelt, dort gilt das Original: {ex.Message}", ex); }
    }

    private void Airdrops(ConditionSettings settings, string map, LocationBase location)
    {
        // Factory und Labs haben keine
        if (!settings.Airdrops || location.AirdropParameters?.FirstOrDefault() is not { } original) return;
        var raid = (int)(location.EscapeTimeLimit * 60);
        var roll = RaidConditions.Airdrops(settings, raid, Random.Shared);
        // Ohne Abwurf bleibt die Höchstzahl stehen, sonst könnte auch die rote Leuchtrakete keinen mehr rufen
        location.AirdropParameters = [roll.Count == 0 ? original with { PlaneAirdropChance = 0 } : original with
        {
            PlaneAirdropChance = 1, PlaneAirdropMax = roll.Count, PlaneAirdropStartMin = roll.Start, PlaneAirdropStartMax = roll.Start,
            PlaneAirdropCooldownMin = roll.Gap, PlaneAirdropCooldownMax = roll.Gap, PlaneAirdropEnd = raid, MinimumPlayersCountToSpawnAirdrop = 1,
        }];
        storage.Roll(new { dice = "airdrops", time = DateTimeOffset.UtcNow, map, roll.Count, roll.Start, roll.Gap });
    }
}
