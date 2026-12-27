using System.Collections.Concurrent;
using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Weather;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Spt.Weather;
using SPTarkov.Server.Core.Utils;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt alles außer den Gegnern. Verändert wie der Gegner-Würfel nur die Kopie der Karte, die SPT für diesen Raid anlegt.
/// Jeder Teil ist einzeln abgesichert: Schlägt einer fehl, gilt dort das Original.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidConditionsService(RoundService rounds, WeatherHelper clock, WeatherConfig weather, TimeUtil time, LocationTable locations, TemplateTable templates, FikaMatches matches, OutbreakService outbreaks, Storage storage, ISptLogger<RaidConditionsService> logger)
{
    private readonly Lock _gate = new();
    /// <summary>Letzter Raid je Host mit seinem Wetter und dem, was die Client-Mod auslöst. Mehrere Gruppen spielen gleichzeitig, und ein Host kann mehrere Raids nacheinander im selben Match spielen.</summary>
    private readonly Dictionary<MongoId, (string Map, List<Weather>? Weather, RaidEvents Events)> _raids = [];
    /// <summary>Vorgeschriebene Fundorte je Karte, dort liegen Quest-Gegenstände und Schlüssel. Das Lesen dauert, deshalb nur einmal.</summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _fixed = [];

    public void Apply(MongoId host, string name, LocationBase location)
    {
        var map = name.ToLowerInvariant();
        lock (_gate) _raids[host] = (map, null, new());
        if (!RaidDice.Maps.Contains(map)) return;
        var settings = ConditionSettings.Clean(rounds.State.Settings.Conditions);
        OutbreakPlan? outbreak = null;
        Try("Zombies", () => outbreak = outbreaks.Apply(map, location));
        Try("Airdrops", () => Airdrops(settings, map, location));
        // Aus einem Ausbruch muss man fliehen können
        if (outbreak?.Stage != OutbreakStage.Outbreak) Try("Ausgänge", () => Exits(settings, map, location));
        Try("Beute", () => Loot(settings, map, location));
        Try("Ereignisse", () => Events(settings, host, map, location, outbreak?.Blackout ?? 0));
    }

    private void Events(ConditionSettings settings, MongoId host, string map, LocationBase location, int outage)
    {
        var (events, raid) = (new RaidEvents(), (int)(location.EscapeTimeLimit * 60));
        if (RaidConditions.LampMaps.Contains(map) && (outage > 0 || RaidConditions.Happens(settings.Blackout, Random.Shared)))
        {
            events = outage > 0 ? new(outage, int.MaxValue) : RaidConditions.Blackout(raid, Random.Shared);
            storage.Roll(new { dice = "blackout", time = DateTimeOffset.UtcNow, map, start = events.BlackoutStart, end = events.BlackoutEnd });
        }
        if (RaidConditions.ShelledMaps.Contains(map) && RaidConditions.Happens(settings.Artillery, Random.Shared))
        {
            events = events with { Shelling = RaidConditions.Shelling(raid, Random.Shared) };
            storage.Roll(new { dice = "artillery", time = DateTimeOffset.UtcNow, map, start = events.Shelling });
        }
        lock (_gate) _raids[host] = _raids[host] with { Events = events };
    }

    /// <summary>Jeder bekommt das Ergebnis seines Hosts, auch wer später dazukommt. Wer in keinem Match ist, bekommt nichts.</summary>
    public RaidEvents EventsFor(MongoId player)
    {
        if (matches.HostOf(player) is not { } host) return new();
        lock (_gate) return _raids.TryGetValue(host, out var raid) ? raid.Events : new();
    }

    private void Exits(ConditionSettings settings, string map, LocationBase location)
    {
        if (!RaidConditions.ClosableMaps.Contains(map) || !RaidConditions.Happens(settings.ClosedExits, Random.Shared)) return;
        var exits = location.Exits.ToList();
        var closed = RaidConditions.CloseExits(exits.ConvertAll(Describe), Random.Shared);
        if (closed.Count == 0) return;
        location.Exits = exits.ConvertAll(exit => closed.Contains(exit.Name) ? exit with { Chance = 0, ChancePVE = 0 } : exit);
        storage.Roll(new { dice = "exits", time = DateTimeOffset.UtcNow, map, closed });
    }

    private static RaidExitInfo Describe(Exit exit)
    {
        var chance = Math.Min(exit.Chance ?? 100, exit.ChancePVE ?? exit.Chance ?? 100);
        return new(exit.Name, (exit.EntryPoints ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), Math.Max(exit.Chance ?? 100, exit.ChancePVE ?? 0) > 0,
            chance >= 100 && exit.PassageRequirement == RequirementState.None && (exit.MinTime ?? 0) <= 0 && (exit.MinTimePVE ?? 0) <= 0 && !RaidConditions.NeedsFlare(exit.Name));
    }

    /// <summary>Behälter, feste Waffen und alles, was immer oder für Quests daliegt, bleibt.</summary>
    private void Loot(ConditionSettings settings, string map, LocationBase location)
    {
        if (location.Loot?.ToList() is not { Count: > 0 } loot || !RaidConditions.Happens(settings.Looted, Random.Shared)) return;
        if (!_fixed.TryGetValue(map, out var kept)) _fixed[map] = kept = locations.GetLocation(map)?.LooseLoot?.Value?.SpawnpointsForced?.Select(point => point.Template?.Id).OfType<string>().ToHashSet() ?? [];
        var loose = loot.Where(spot => !spot.IsContainer && !spot.IsAlwaysSpawn && !kept.Contains(spot.Id) && !spot.Items.Any(item => templates.Items.GetValueOrDefault(item.Template)?.Properties?.QuestItem == true)).ToArray();
        Random.Shared.Shuffle(loose);
        var gone = loose.Take((int)Math.Round(loose.Length * RaidConditions.LootedShare)).ToHashSet<object>(ReferenceEqualityComparer.Instance);
        location.Loot = loot.Where(spot => !gone.Contains(spot)).ToList();
        storage.Roll(new { dice = "looted", time = DateTimeOffset.UtcNow, map, loose = loose.Length, removed = gone.Count });
    }

    /// <summary>Den Abruf macht nur der Host, er verteilt das Ergebnis an seine Mitspieler. Jeder weitere Abruf im selben Raid liefert dasselbe.</summary>
    public void Weather(MongoId host, GetLocalWeatherResponseData response)
    {
        var settings = ConditionSettings.Clean(rounds.State.Settings.Conditions);
        lock (_gate)
        {
            // Karten außerhalb der Liste behalten ihr eigenes Wetter
            if (!settings.Weather || !_raids.TryGetValue(host, out var raid) || !RaidDice.Maps.Contains(raid.Map))
            {
                response.Weather = response.Weather?.ConvertAll(weather => MenuTimePatch.Retime(weather, clock));
                return;
            }
            if (raid.Weather is null)
            {
                var plan = RaidConditions.Weather(settings, Random.Shared);
                _raids[host] = raid = raid with { Weather = Forecast(plan, response.Weather?.FirstOrDefault() ?? new Weather()) };
                storage.Roll(new { dice = "weather", time = DateTimeOffset.UtcNow, map = raid.Map, plan.Start, plan.Later, plan.ChangeAfter });
            }
            response.Weather = [.. raid.Weather!];
        }
    }

    /// <summary>Der Client gleitet zwischen den Einträgen. Zwei gleiche hintereinander halten das Wetter also fest.</summary>
    private List<Weather> Forecast(WeatherPlan plan, Weather template)
    {
        var now = time.GetTimeStamp();
        List<(long At, WeatherRoll Sky)> steps = [(now - 60, plan.Start)];
        if (plan.Later is { } later) steps.AddRange([(now + plan.ChangeAfter, plan.Start), (now + plan.ChangeAfter + RaidConditions.WeatherTurn, later)]);
        steps.Add((now + 86400, plan.Later ?? plan.Start));
        return steps.Select(step =>
        {
            var (at, sky) = step;
            var inRaid = clock.GetInRaidTime(at);
            return template with
            {
                Timestamp = at, SptInRaidTimestamp = at, Date = time.GetDateTimeFromTimeStamp(at).FormatToBsgDate(), Time = MenuTimePatch.Show(inRaid),
                Cloud = sky.Cloud, SptTargetCloud = sky.Cloud, Rain = sky.Rain, RainIntensity = sky.RainIntensity, Fog = sky.Fog, WindSpeed = sky.Wind, WindDirection = (WindDirection)sky.WindDirection,
                WindGustiness = sky.Gusts, Pressure = sky.Pressure, Temperature = weather.Weather.Temperature.ByInRaidHour[inRaid.Hour] + sky.Warmth,
            };
        }).ToList();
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

/// <summary>Nur das Wetter für den Raid. Was das Menü zeigt (client/weather), bleibt original und verrät nichts.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidWeatherPatch : AbstractPatch
{
    private static RaidConditionsService _conditions = null!;
    private static ISptLogger<RaidWeatherPatch> _logger = null!;

    public RaidWeatherPatch(RaidConditionsService conditions, ISptLogger<RaidWeatherPatch> logger) => (_conditions, _logger) = (conditions, logger);

    protected override MethodBase GetTargetMethod() => typeof(WeatherController).GetMethod(nameof(WeatherController.GenerateLocal))!;

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, GetLocalWeatherResponseData __result)
    {
        try { _conditions.Weather(sessionId, __result); }
        catch (Exception ex) { _logger.Error($"[Hideout] Wetter nicht gewürfelt, es gilt das Original: {ex.Message}", ex); }
    }
}
