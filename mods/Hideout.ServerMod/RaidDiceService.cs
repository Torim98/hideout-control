using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.InRaid;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt Gegner für genau einen Raid. Verändert nur die Kopie der Karte, die SPT für diesen Raid anlegt, die Datenbank bleibt unberührt.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidDiceService(RoundService rounds, LocationTable locations, Storage storage, AbpsBridge abps, ISptLogger<RaidDiceService> logger)
{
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
        var places = new ZoneBag(SquadZones(location), random);

        // ABPS hat hier schon Starttrupps und Wellen eingetragen und sucht ihre Plätze im Spiel selbst
        var planned = abps.Active ? location.BossLocationSpawn.Where(IsPmcSquad).ToList() : [];
        var opening = planned.Where(IsOpening).Sum(Size);
        if (abps.Active)
        {
            var sizes = rounds.State.Settings.ScaleBotGroups ? BotGroups.EscortAmount(rounds.State.Settings, rounds.ExpectedPlayers()).Split(',').Select(escorts => int.Parse(escorts) + 1).ToList() : null;
            foreach (var squad in SquadPlan.Draw(planned.Select(spawn => (spawn.Time ?? 0, (int)Math.Round(Size(spawn)))).ToList(), roll.Pmcs, sizes, raidSeconds, random))
            {
                var spawn = planned[squad.Source] with { BossChance = 100, BossEscortAmount = $"{squad.Size - 1}", Time = squad.Time };
                // Sonst bekäme ein später Trupp einen Startplatz und dürfte die Obergrenze sprengen
                spawns.Add(squad.Extra ? spawn with { SptId = null, IgnoreMaxBots = false } : spawn);
            }
        }

        foreach (var spawn in location.BossLocationSpawn)
        {
            if (IsTriggered(spawn)) spawns.Add(spawn);
            else if (abps.Active && IsPmcSquad(spawn)) continue;
            else if (IsPmcSquad(spawn))
            {
                var copies = RaidDice.Round((spawn.BossChance ?? 0) / 100 * roll.Pmcs, random);
                for (var i = 0; i < copies; i++)
                    spawns.Add(spawn with
                    {
                        BossChance = 100, BossEscortAmount = RaidDice.PickEscort(spawn.BossEscortAmount, random),
                        BossZone = settings.FreePmcs && places.Useful ? places.Next() : spawn.BossZone,
                        // Zusätzliche Trupps kommen später dazu, damit es auch in der Raidmitte noch Begegnungen gibt
                        Time = i == 0 ? spawn.Time : Math.Round(raidSeconds * (0.05 + 0.5 * random.NextDouble())),
                    });
            }
            else if (!RaidDice.Bosses.ContainsKey(spawn.BossName ?? "")) spawns.Add(spawn);
        }

        // Anführer und Begleiter einzeln: Auch im Trupp eines Profis läuft mal ein Anfänger mit
        for (var i = 0; i < spawns.Count; i++)
            if (IsPmcSquad(spawns[i])) spawns[i] = spawns[i] with { BossDifficulty = RaidDice.Difficulty(roll.Form, random), BossEscortDifficulty = RaidDice.Difficulty(roll.Form, random) };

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
        // Mit ABPS zählt, wer gleichzeitig lebt: Seine Wellen verteilen sich über den ganzen Raid
        double Crowd() => !abps.Active ? Others() : SquadPlan.Peak(spawns.Where(IsPmcSquad).Select(spawn => (spawn.Time ?? 0, Size(spawn))).ToList(), spawns.Where(spawn => !IsTriggered(spawn) && !IsPmcSquad(spawn)).Sum(spawn => (spawn.BossChance ?? 0) / 100 * Size(spawn)));
        // PMC-Trupps beachten die Obergrenze des Spiels nicht, deshalb fallen überzählige hier weg
        while (Crowd() > settings.MaxBots - RaidDice.FewestScavs && spawns.Where(IsPmcSquad).ToList() is { Count: > 0 } squads) spawns.Remove(squads[random.Next(squads.Count)]);
        var others = Crowd();
        var limit = abps.Active ? SquadPlan.BotLimit(abps.BotLimit(map) ?? location.BotMax, opening, roll.Scavs, others, settings.MaxBots) : RaidDice.BotLimit(location.BotMax, roll.Scavs, others, settings.MaxBots);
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
    internal static List<string> BossZones(LocationBase location) => location.SpawnPointParams
        .Where(point => !string.IsNullOrEmpty(point.BotZoneName) && point.Categories.Contains("Boss"))
        .GroupBy(point => point.BotZoneName!)
        .Where(zone => !zone.Key.Contains("Snip", StringComparison.OrdinalIgnoreCase) && zone.Key != "Zone_Island")
        .Select(zone => zone.Key).ToList();

    /// <summary>Ohne Boss-Spawnpunkte erscheint in einem Gebiet niemand. Ausnahme sind die Gebiete, in die Tarkov selbst PMCs schickt.</summary>
    internal static List<string> SquadZones(LocationBase location)
    {
        var known = location.SpawnPointParams.Select(point => point.BotZoneName).OfType<string>().ToHashSet();
        return BossZones(location).Concat(location.BossLocationSpawn.Where(IsPmcSquad).SelectMany(spawn => (spawn.BossZone ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Where(known.Contains)).Distinct().ToList();
    }

    private readonly Dictionary<string, BossLocationSpawn> _originals = [];

    /// <summary>Merkt sich Tarkovs eigene Vorlagen. ABPS ersetzt die Listen kurz danach, und dort fehlen etwa die Rogues.</summary>
    public void Remember()
    {
        foreach (var (role, map) in RaidDice.Bosses.Select(boss => (boss.Key, boss.Value[0])).Concat(RaidDice.Groups.Select(group => (group.Key, group.Value))))
            if (Current(role, map) is { } spawn) _originals[role] = spawn with { };
    }

    private BossLocationSpawn? Current(string role, string map) => locations.GetLocation(map)?.Base?.BossLocationSpawn?.Find(spawn => spawn.BossName == role && !IsTriggered(spawn));

    private BossLocationSpawn? Template(string role, string map)
    {
        var template = Current(role, map) ?? _originals.GetValueOrDefault(role);
        if (template is null) logger.Warning($"[Hideout] Keine Spawn-Vorlage für {role} auf {map} gefunden");
        return template;
    }

    private static bool IsTriggered(BossLocationSpawn spawn) => !string.IsNullOrEmpty(spawn.TriggerId) || !string.IsNullOrEmpty(spawn.TriggerName);

    private static bool IsOpening(BossLocationSpawn spawn) => spawn.SptId?.StartsWith(AbpsBridge.OpeningPrefix, StringComparison.Ordinal) == true;

    private static bool IsPmcSquad(BossLocationSpawn spawn) => !IsTriggered(spawn) && RoleClassifier.Classify(spawn.BossName) == VictimKind.PmcBot;

    private static double Size(BossLocationSpawn spawn) => spawn.Supports?.ToList() is { Count: > 0 } supports
        ? 1 + supports.Sum(support => BotGroups.AverageSize(support.BossEscortAmount) - 1)
        : BotGroups.AverageSize(spawn.BossEscortAmount);

    private void Record(string map, RaidRoll roll, List<BossLocationSpawn> spawns, double others, int limit) => storage.Roll(new
    {
        dice = "enemies", time = DateTimeOffset.UtcNow, map, pmcFactor = Math.Round(roll.Pmcs, 2), scavFactor = Math.Round(roll.Scavs, 2), roll.Bosses, roll.Groups, form = RaidDice.FormNames[roll.Form],
        pmcs = spawns.Where(IsPmcSquad).Sum(Size), abps = abps.Active, late = spawns.Where(spawn => IsPmcSquad(spawn) && spawn.Time > 300).Sum(Size), special = Math.Round(others, 1), botLimit = limit,
        pmcZones = spawns.Where(IsPmcSquad).Select(spawn => spawn.BossZone ?? ""),
        zones = spawns.Where(spawn => roll.Bosses.Contains(spawn.BossName ?? "") && !IsTriggered(spawn)).Select(spawn => $"{spawn.BossName}:{spawn.BossZone}"),
    });
}

[Injectable(InjectionType.Singleton)]
public sealed class RaidDicePatch : AbstractPatch
{
    private static RaidDiceService _dice = null!;
    private static RaidConditionsService _conditions = null!;
    private static MixedRaidService _mixed = null!;
    private static ISptLogger<RaidDicePatch> _logger = null!;

    public RaidDicePatch(RaidDiceService dice, RaidConditionsService conditions, MixedRaidService mixed, ISptLogger<RaidDicePatch> logger) => (_dice, _conditions, _mixed, _logger) = (dice, conditions, mixed, logger);

    protected override MethodBase GetTargetMethod() =>
        typeof(LocationLifecycleService).GetMethod(nameof(LocationLifecycleService.GenerateLocationAndLoot))!;

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, string name, LocationBase __result)
    {
        try { _dice.Apply(name, __result); }
        catch (Exception ex) { _logger.Error($"[Hideout] Gegner nicht gewürfelt, der Raid läuft normal weiter: {ex.Message}", ex); }
        _conditions.Apply(sessionId, name, __result);
        // Zuletzt: Beim Sperren von Ausgängen zählen nur die der PMCs
        try { _mixed.AddScavExits(name, __result); }
        catch (Exception ex) { _logger.Error($"[Hideout] Scav-Ausgänge nicht ergänzt: {ex.Message}", ex); }
    }
}
