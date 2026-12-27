using System.Reflection;
using System.Text.Json;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.InRaid;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt Gegner für genau einen Raid. Verändert nur die Kopie der Karte, die SPT für diesen Raid anlegt, die Datenbank bleibt unberührt.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidDiceService(RoundService rounds, LocationTable locations, Storage storage, ISptLogger<RaidDiceService> logger)
{
    private readonly Lock _gate = new();

    public void Apply(string name, LocationBase location)
    {
        var map = name.ToLowerInvariant();
        var settings = DiceSettings.Clean(rounds.State.Settings.Dice);
        if (!settings.Enabled || !RaidDice.Maps.Contains(map) || location.BossLocationSpawn is null) return;

        var random = Random.Shared;
        var roll = RaidDice.Draw(settings, map, random);
        var raidSeconds = location.EscapeTimeLimit * 60;
        var zones = BossZones(location);
        var spawns = new List<BossLocationSpawn>();

        foreach (var spawn in location.BossLocationSpawn)
        {
            if (IsTriggered(spawn)) spawns.Add(spawn);
            else if (IsPmcSquad(spawn))
            {
                var copies = RaidDice.Round((spawn.BossChance ?? 0) / 100 * roll.Pmcs, random);
                for (var i = 0; i < copies; i++)
                    spawns.Add(spawn with
                    {
                        BossChance = 100, BossEscortAmount = RaidDice.PickEscort(spawn.BossEscortAmount, random),
                        // Zusätzliche Trupps kommen später dazu, damit es auch in der Raidmitte noch Begegnungen gibt
                        Time = i == 0 ? spawn.Time : Math.Round(raidSeconds * (0.05 + 0.5 * random.NextDouble())),
                    });
            }
            else if (!RaidDice.Bosses.ContainsKey(spawn.BossName ?? "")) spawns.Add(spawn);
        }

        foreach (var boss in roll.Bosses)
        {
            // Von anderen Mods hinzugefügte Bosse zählen nicht als heimisch, sonst stünden sie immer am selben Ort
            var home = !RaidDice.Bosses[boss].Contains(map) ? null : location.BossLocationSpawn.Find(spawn => spawn.BossName == boss && !IsTriggered(spawn) && !string.IsNullOrEmpty(spawn.BossZone));
            if ((home ?? Template(boss, RaidDice.Bosses[boss][0])) is { } template) spawns.Add(Place(template, home?.BossZone, -1));
        }
        foreach (var group in roll.Groups)
        {
            var late = random.Next(2) == 0 ? -1 : Math.Round(raidSeconds * (0.1 + 0.4 * random.NextDouble()));
            if (Template(group, RaidDice.Groups[group]) is { } template) spawns.Add(Place(template, null, late));
        }

        double Others() => spawns.Where(spawn => !IsTriggered(spawn)).Sum(spawn => (spawn.BossChance ?? 0) / 100 * Size(spawn));
        // PMC-Trupps beachten die Obergrenze des Spiels nicht, deshalb fallen überzählige hier weg
        while (Others() > settings.MaxBots - RaidDice.FewestScavs && spawns.Where(IsPmcSquad).ToList() is { Count: > 0 } squads) spawns.Remove(squads[random.Next(squads.Count)]);
        var others = Others();
        var limit = RaidDice.BotLimit(location.BotMax, roll.Scavs, others, settings.MaxBots);
        var waves = (location.Waves ?? []).Select(wave =>
        {
            if (wave.WildSpawnType != WildSpawnType.assault) return wave;
            var least = RaidDice.Round(wave.SlotsMin * roll.Scavs, random);
            return wave with { SlotsMin = least, SlotsMax = Math.Max(least, RaidDice.Round(wave.SlotsMax * roll.Scavs, random)) };
        }).ToList();

        // Erst ganz am Ende übernehmen: Schlägt vorher etwas fehl, läuft der Raid mit den Originalwerten
        (location.BossLocationSpawn, location.Waves, location.BotMax, location.BotMaxPvE) = (spawns, waves, limit, limit);
        Record(map, roll, spawns, others, limit);

        BossLocationSpawn Place(BossLocationSpawn template, string? homeZone, double time)
        {
            var zone = homeZone;
            if (zone is null)
            {
                // Jede Gruppe bekommt möglichst ihr eigenes Gebiet
                if (zones.Count == 0) zones = BossZones(location);
                zone = zones.Count == 0 ? "" : zones[random.Next(zones.Count)];
                zones.Remove(zone);
            }
            return template with
            {
                BossChance = 100, BossZone = zone, Time = time, BossEscortAmount = RaidDice.PickEscort(template.BossEscortAmount, random), IgnoreMaxBots = true,
                IsRandomTimeSpawn = false, ShowOnTarkovMap = false, ShowOnTarkovMapPvE = false,
            };
        }
    }

    /// <summary>Gebiete, die EFT selbst für Bosse vorsieht. Scharfschützenposten und Zryachiys Insel scheiden aus.</summary>
    private static List<string> BossZones(LocationBase location) => location.SpawnPointParams
        .Where(point => !string.IsNullOrEmpty(point.BotZoneName) && point.Categories.Contains("Boss"))
        .GroupBy(point => point.BotZoneName!)
        .Where(zone => !zone.Key.Contains("Snip", StringComparison.OrdinalIgnoreCase) && zone.Key != "Zone_Island")
        .Select(zone => zone.Key).ToList();

    private BossLocationSpawn? Template(string role, string map)
    {
        var template = locations.GetLocation(map)?.Base?.BossLocationSpawn?.Find(spawn => spawn.BossName == role && !IsTriggered(spawn));
        if (template is null) logger.Warning($"[Hideout] Keine Spawn-Vorlage für {role} auf {map} gefunden");
        return template;
    }

    private static bool IsTriggered(BossLocationSpawn spawn) => !string.IsNullOrEmpty(spawn.TriggerId) || !string.IsNullOrEmpty(spawn.TriggerName);

    private static bool IsPmcSquad(BossLocationSpawn spawn) => !IsTriggered(spawn) && RoleClassifier.Classify(spawn.BossName) == VictimKind.PmcBot;

    private static double Size(BossLocationSpawn spawn) => spawn.Supports?.ToList() is { Count: > 0 } supports
        ? 1 + supports.Sum(support => BotGroups.AverageSize(support.BossEscortAmount) - 1)
        : BotGroups.AverageSize(spawn.BossEscortAmount);

    /// <summary>Nur zum Nachmessen. Steht absichtlich nicht im Log, damit der Host keinen Hinweis auf den Raid bekommt.</summary>
    private void Record(string map, RaidRoll roll, List<BossLocationSpawn> spawns, double others, int limit)
    {
        var line = JsonSerializer.Serialize(new
        {
            time = DateTimeOffset.UtcNow, map, pmcFactor = Math.Round(roll.Pmcs, 2), scavFactor = Math.Round(roll.Scavs, 2), roll.Bosses, roll.Groups,
            pmcs = spawns.Where(IsPmcSquad).Sum(Size), special = Math.Round(others, 1), botLimit = limit,
            zones = spawns.Where(spawn => roll.Bosses.Contains(spawn.BossName ?? "") && !IsTriggered(spawn)).Select(spawn => $"{spawn.BossName}:{spawn.BossZone}"),
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        lock (_gate) File.AppendAllText(Path.Combine(storage.Data, "rolls.jsonl"), line + "\n");
    }
}

[Injectable(InjectionType.Singleton)]
public sealed class RaidDicePatch : AbstractPatch
{
    private static RaidDiceService _dice = null!;
    private static ISptLogger<RaidDicePatch> _logger = null!;

    public RaidDicePatch(RaidDiceService dice, ISptLogger<RaidDicePatch> logger) => (_dice, _logger) = (dice, logger);

    protected override MethodBase GetTargetMethod() =>
        typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.GenerateLocationAndLoot))!;

    [PatchPostfix]
    public static void Postfix(string name, LocationBase __result)
    {
        try { _dice.Apply(name, __result); }
        catch (Exception ex) { _logger.Error($"[Hideout] Gegner nicht gewürfelt, der Raid läuft normal weiter: {ex.Message}", ex); }
    }
}
