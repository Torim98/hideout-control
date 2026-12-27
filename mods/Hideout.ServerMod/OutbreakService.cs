using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables.Globals;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Zombies als seltenes Ereignis. Nutzt, was Tarkov für sein Halloween-Event mitbringt: Infizierte, Kreischer und Horden. Alles gilt nur in der Kopie der Karte für diesen einen Raid.
/// Die Client-Mod des Hosts schaltet dazu die Steuerung der Horden ein, sobald die Kopie einen Infektionsgrad nennt.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class OutbreakService(RoundService rounds, SeasonalEventConfig seasons, GlobalTable globals, Storage storage, ISptLogger<OutbreakService> logger)
{
    private const string Event = "halloweenzombies", Buff = "BuffsZombieInfection";
    /// <summary>Durst durch Ansteckung je Sekunde. Das Original (-0,5) leert den Wasservorrat in gut drei Minuten, dieser Wert verdoppelt den normalen Durst etwa.</summary>
    private const double Thirst = -0.05;

    private readonly Lock _gate = new();
    private (List<StimulatorBuff> Buffs, double Thirst, bool Display)? _original;
    private string TrailPath => Path.Combine(storage.Data, "plague.json");

    /// <summary>
    /// Im Original kostet schon der erste Treffer eines Infizierten bis zum Raidende ein Leben pro Sekunde. Bei uns bleiben Durst und dumpfes Gehör.
    /// Der Client lädt diese Werte beim Anmelden, sie gelten also ab dem nächsten Spielstart.
    /// </summary>
    public void Prepare()
    {
        try
        {
            var (effects, display) = (globals.Configuration.Health.Effects, globals.Configuration.SeasonActivity.InfectionHalloween);
            lock (_gate)
            {
                var (buffs, thirst, shown) = _original ??= (effects.Stimulator.Buffs[Buff].ToList(), effects.ZombieInfection.Dehydration, display.DisplayUIEnabled);
                var on = Settings.Zombies > 0;
                effects.Stimulator.Buffs[Buff] = on ? Mild(buffs) : buffs;
                effects.ZombieInfection.Dehydration = on ? Thirst : thirst;
                // Ende Oktober zeigt Tarkov sonst je Karte an, wie verseucht sie ist
                display.DisplayUIEnabled = !on && shown;
            }
        }
        catch (Exception ex) { logger.Error($"[Hideout] Ansteckung nicht entschärft, dort gilt das Original: {ex.Message}", ex); }
    }

    private static List<StimulatorBuff> Mild(List<StimulatorBuff> buffs)
    {
        var infected = buffs.SelectMany(buff => buff.ApplyToRole ?? []).Where(Outbreak.IsInfected).Distinct().ToList();
        return buffs.Where(buff => buff.BuffType != "HealthRate" || buff.Value >= 0)
            // Was allen Kraft gibt, hilft sonst auch angesteckten Spielern
            .Select(buff => buff.BuffType == "ZombieInfection" || buff.ApplyToRole is { Count: > 0 } ? buff : buff with { ApplyToRole = infected, ApplyToSide = ["Savage"] }).ToList();
    }

    private ConditionSettings Settings => ConditionSettings.Clean(rounds.State.Settings.Conditions);

    /// <summary>Würfelt für einen Raid. Null heißt: keine Zombies.</summary>
    public OutbreakPlan? Apply(string map, LocationBase location)
    {
        var settings = Settings;
        // Ohne Würfel bleibt auch das Halloween-Event von SPT, wie es ist
        if (settings.Zombies <= 0 || location.Events?.Halloween2024 is not { } crowd) return null;
        location.BossLocationSpawn = location.BossLocationSpawn.Where(spawn => !Outbreak.IsInfected(spawn.BossName)).ToList();
        crowd.InfectionPercentage = 0;

        lock (_gate)
        {
            var trails = settings.ZombieSpread ? storage.Read<List<PlagueTrail>>(TrailPath) ?? [] : [];
            var chance = Plague.Chance(settings.Zombies, map, trails, (location.Transits ?? []).Where(transit => transit.IsActive == true).Select(transit => transit.Location ?? ""));
            var plan = RaidConditions.Happens(chance, Random.Shared) ? Infect(settings, map, location, crowd) : null;
            var after = settings.ZombieSpread ? Plague.After(trails, map, plan?.Stage) : [];
            if (after.Count > 0 || File.Exists(TrailPath)) storage.Write(TrailPath, after);
            if (plan is not null) storage.Roll(new { dice = "zombies", time = DateTimeOffset.UtcNow, map, chance, stage = plan.Stage.ToString(), plan.Silence, plan.Blackout, groups = plan.Groups.Select(group => $"{group.Size}x {group.Role} ({group.Difficulty}) {group.Zone} ab {group.Time}") });
            return plan;
        }
    }

    private OutbreakPlan Infect(ConditionSettings settings, string map, LocationBase location, Halloween2024 crowd)
    {
        var spawns = seasons.EventBossSpawns[Event];
        // Labs hat keine eigene Vorlage. Gebiet, Zeit und Rolle setzen wir ohnehin selbst
        var template = (spawns.GetValueOrDefault(map) ?? spawns["bigmap"]).First(spawn => spawn.BossName == Outbreak.Screamer);
        var plan = Outbreak.Plan(settings.ZombieShares, (int)(location.EscapeTimeLimit * 60), crowd.CrowdAttackSpawnParams.Select(kind => new InfectedKind(kind.Role, kind.Difficulty, kind.Weight)), RaidDiceService.BossZones(location), Random.Shared);

        var added = plan.Groups.Select(group => template with
        {
            BossName = group.Role, BossEscortType = group.Role, BossDifficulty = group.Difficulty, BossEscortDifficulty = group.Difficulty, BossEscortAmount = (group.Size - 1).ToString(),
            BossZone = group.Zone, Time = group.Time, BossChance = 100, IgnoreMaxBots = true, IsRandomTimeSpawn = false, ShowOnTarkovMap = false, ShowOnTarkovMapPvE = false, TriggerId = "", TriggerName = "",
        }).ToList();
        var hostility = Hostility(location.BotLocationModifier.AdditionalHostilitySettings ?? []);

        // Erst ganz am Ende übernehmen: Schlägt vorher etwas fehl, bleibt es ein normaler Raid
        location.BossLocationSpawn = [.. location.BossLocationSpawn, .. added];
        location.BotLocationModifier.AdditionalHostilitySettings = hostility;
        crowd.CrowdAttackSpawnParams = crowd.CrowdAttackSpawnParams.Select(kind => kind.Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase) ? kind with { Weight = 0 } : kind).ToList();
        (crowd.CrowdsLimit, crowd.CrowdCooldownPerPlayerSec, crowd.InfectionPercentage) = (plan.Crowds, plan.Cooldown, plan.Infection);
        if (plan.Silence > 0)
        {
            // Die Scavs kommen später, aber es werden nicht weniger
            location.BotStart = Math.Max(location.BotStart, plan.Silence);
            location.Waves = (location.Waves ?? []).Select(wave => wave.WildSpawnType != WildSpawnType.assault || wave.TimeMin >= plan.Silence ? wave
                : wave with { TimeMin = plan.Silence, TimeMax = Math.Max(wave.TimeMax, plan.Silence + 60) }).ToList();
        }
        return plan;
    }

    /// <summary>Infizierte greifen jeden an, und wer auf der Karte eigene Regeln hat, wehrt sich. Kreischer bleiben für Bots wie im Original.</summary>
    private List<AdditionalHostilitySettings> Hostility(IEnumerable<AdditionalHostilitySettings> current)
    {
        var rules = seasons.HostilitySettingsForEvent["zombies"]["default"];
        var infected = rules.Where(rule => Outbreak.IsInfected(rule.BotRole)).ToList();
        var roles = infected.Select(rule => rule.BotRole).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. current.Where(rule => !roles.Contains(rule.BotRole)).Select(rule => rule.BotRole == Outbreak.Screamer ? rule : rule with
            {
                AlwaysEnemies = [.. rule.AlwaysEnemies ?? [], .. roles], Neutral = rule.Neutral?.Where(role => !roles.Contains(role)).ToHashSet(),
            }),
            .. infected,
        ];
    }
}
