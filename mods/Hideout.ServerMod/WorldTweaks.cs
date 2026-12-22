using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Locales;

namespace Hideout.ServerMod;

[Injectable(InjectionType.Singleton)]
public sealed class WeaponNames(LocaleService locales)
{
    private Dictionary<string, string>? _names;

    /// <summary>Das Ergebnis enthält nur „&lt;id&gt; Name“ oder „&lt;id&gt; ShortName“.</summary>
    public string Resolve(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        _names ??= locales.GetLocaleDb("en");
        var id = key.Split(' ')[0];
        return _names.GetValueOrDefault($"{id} ShortName") ?? _names.GetValueOrDefault(key) ?? key;
    }
}

/// <summary>Bot-Gruppen und Stash-Größe. Rechnet immer vom Original aus, mehrfaches Anwenden summiert sich also nicht.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class WorldTweaks(LocationTable locations, TemplateTable templates, SaveServer saveServer, ISptLogger<WorldTweaks> logger)
{
    private static readonly string[] StashIds = ["566abbc34bdc2d92178b4576", "5811ce572459770cba1a34ea", "5811ce662459770f6f490f32", "5811ce772459770e9e5f9532"];
    private const string ZeroToHero = "SPT Zero to hero";

    private readonly Lock _gate = new();
    private readonly Dictionary<object, (string? Escorts, double? Chance)> _bots = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _stash = [];
    private readonly Dictionary<string, SPTarkov.Server.Core.Models.Eft.Common.Tables.ProfileSides> _editions = [];

    public void Apply(RoundSettings settings, int players)
    {
        lock (_gate)
        {
            ApplyBots(settings, players);
            ApplyStash(settings);
            ApplyEditions(settings);
        }
    }

    private void ApplyBots(RoundSettings settings, int players)
    {
        var escorts = BotGroups.EscortAmount(settings.Mode, settings.TeamSize, players);
        foreach (var location in locations.GetDictionary().Values)
        {
            var spawns = location.Base?.BossLocationSpawn?.Where(spawn => RoleClassifier.Classify(spawn.BossName) == VictimKind.PmcBot).ToList();
            if (spawns is null || spawns.Count == 0) continue;
            foreach (var spawn in spawns)
            {
                _bots.TryAdd(spawn, (spawn.BossEscortAmount, spawn.BossChance));
                (spawn.BossEscortAmount, spawn.BossChance) = _bots[spawn];
            }
            if (!settings.ScaleBotGroups) continue;

            var original = spawns.Sum(spawn => (spawn.BossChance ?? 0) * BotGroups.AverageSize(spawn.BossEscortAmount));
            var scaled = spawns.Sum(spawn => (spawn.BossChance ?? 0) * BotGroups.AverageSize(escorts));
            var factor = BotGroups.ChanceFactor(original, scaled);
            foreach (var spawn in spawns)
            {
                spawn.BossEscortAmount = escorts;
                spawn.BossChance = Math.Round((spawn.BossChance ?? 0) * factor);
            }
        }
    }

    private void ApplyStash(RoundSettings settings)
    {
        for (var level = 0; level < StashIds.Length; level++)
        {
            var id = new MongoId(StashIds[level]);
            if (!templates.Items.TryGetValue(id, out var item) || item.Properties?.Grids?.FirstOrDefault()?.Properties is not { } grid) continue;
            _stash.TryAdd(StashIds[level], grid.CellsV ?? 0);
            var rows = _stash[StashIds[level]];
            if (settings.CustomStash && level < settings.StashRows.Length)
            {
                rows = Math.Clamp(settings.StashRows[level], 5, 300);
                var used = UsedRows();
                if (used > rows)
                {
                    logger.Warning($"[Hideout] Stash-Stufe {level + 1} bleibt bei {used} statt {rows} Zeilen, weil dort schon Items liegen");
                    rows = used;
                }
            }
            grid.CellsV = rows;
        }
    }

    /// <summary>Unterste belegte Zeile über alle Profile. Ein kleinerer Stash würde diese Items unerreichbar machen.</summary>
    private int UsedRows()
    {
        var max = 0;
        foreach (var profile in saveServer.GetProfiles().Values)
        {
            var inventory = profile.CharacterData?.PmcData?.Inventory;
            if (inventory?.Items is null || inventory.Stash is null) continue;
            foreach (var item in inventory.Items.Where(item => item.ParentId == inventory.Stash.ToString()))
            {
                if (item.GetParsedLocation() is not { } location) continue;
                var size = templates.Items.TryGetValue(item.Template, out var template) ? Math.Max(template.Properties?.Height ?? 1, template.Properties?.Width ?? 1) : 1;
                max = Math.Max(max, (location.Y ?? 0) + size);
            }
        }
        return max;
    }

    private void ApplyEditions(RoundSettings settings)
    {
        foreach (var (name, edition) in templates.Profiles) _editions.TryAdd(name, edition);
        var restrict = settings.CustomStash && settings.ZeroToHeroOnly && _editions.ContainsKey(ZeroToHero);
        foreach (var (name, edition) in _editions)
        {
            if (!restrict || name == ZeroToHero) templates.Profiles[name] = edition;
            else templates.Profiles.Remove(name);
        }
    }
}
