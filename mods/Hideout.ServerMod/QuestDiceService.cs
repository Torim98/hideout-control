using System.Security.Cryptography;
using System.Text;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Utils.Json;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt die Aufgaben der Händlerquests aus. Alle Spieler bekommen dieselben, damit man sie gemeinsam spielen kann. Der Plan liegt in
/// data/quests.json und bleibt gleich, bis jemand neu auslost. Die Originale bleiben im Speicher, Abschalten stellt sie sofort wieder her.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class QuestDiceService(RoundService rounds, TemplateTable templates, LocationTable locations, LocaleService locales, SaveServer saveServer, Storage storage, ICloner cloner,
    ISptLogger<QuestDiceService> logger)
{
    private static readonly HashSet<string> Traders = ["54cb50c76803fa8b248b4571", "54cb57776803fa99248b456e", "58330581ace78e27b8b10cee", "5935c25fb3acc3127c3d8cd9", "5a7c2eca46aef81a7ca2145d", "5ac3b934156ae10c4430e83c", "5c0647fdd443bc2504c2d371"];
    private static readonly QuestTypeEnum[] NoExtraKills = [QuestTypeEnum.WeaponAssembly, QuestTypeEnum.Skill, QuestTypeEnum.Loyalty, QuestTypeEnum.Standing, QuestTypeEnum.Experience, QuestTypeEnum.Merchant];
    private static readonly List<string> ScavRoles = ["assault", "assaultGroup", "savage", "marksman"];
    private const string Money = "543be5dd4bdc2deb348b4569";

    private readonly Lock _gate = new();
    private Dictionary<MongoId, Quest>? _originals;
    private QuestDiceSettings? _applied;

    public void Apply()
    {
        lock (_gate)
        {
            var settings = QuestDiceSettings.Clean(rounds.State.Settings.Quests);
            if (settings == _applied) return;
            _originals ??= templates.Quests.Values.Where(IsEligible).ToDictionary(quest => quest.Id, quest => cloner.Clone(quest)!);
            if (!settings.Enabled)
            {
                foreach (var (id, quest) in _originals) templates.Quests[id] = cloner.Clone(quest)!;
                _applied = settings;
                return;
            }

            var path = Path.Combine(storage.Data, "quests.json");
            var plan = storage.Read<QuestPlan>(path);
            if (!QuestDice.IsComplete(plan, settings, _originals.Keys.Select(id => id.ToString())))
            {
                var stages = new Dictionary<MongoId, int>();
                plan = QuestDice.Update(plan, settings, _originals.Values.Select(quest => Describe(quest, stages)), Running(), Pool, Random.Shared);
                storage.Write(path, plan);
            }
            // Fertig bauen, bevor die Datenbank etwas davon sieht
            var prototype = _originals.Values.SelectMany(quest => quest.Conditions.AvailableForFinish).First(condition => GenericKill(condition) is not null);
            var changed = _originals.ToDictionary(entry => entry.Key, entry => Build(entry.Value, plan!.Quests[entry.Key.ToString()], prototype, settings));
            foreach (var (id, quest) in changed) templates.Quests[id] = quest;
            _applied = settings;
            logger.Info($"[Hideout] Zufällige Quests: {plan!.Quests.Values.Count(list => list.Count > 0)} von {plan.Quests.Count} verändert (Auslosung {plan.Draw})");
        }
    }

    private static bool IsEligible(Quest quest) => Traders.Contains(quest.TraderId.ToString()) && quest.IsStoryQuest != true && quest.NotDisplayedQuest != true && !quest.SecretQuest && quest.Localization is { Count: > 0 };

    private HashSet<string> Running() => saveServer.GetProfiles().Values.SelectMany(profile => profile.CharacterData?.PmcData?.Quests ?? [])
        .Where(quest => quest.Status is QuestStatusEnum.Started or QuestStatusEnum.AvailableForFinish).Select(quest => quest.QId.ToString()).ToHashSet();

    private QuestInfo Describe(Quest quest, Dictionary<MongoId, int> stages)
    {
        var finish = quest.Conditions.AvailableForFinish;
        var goals = new List<QuestGoal>();
        foreach (var condition in finish)
        {
            if (GenericKill(condition) is { } target)
                goals.Add(new QuestGoal(condition.Id.ToString(), ObjectiveKind.Kill, (int)(condition.Value ?? 1)) { Target = target, HasMap = condition.Counter!.Conditions.Exists(part => part.ConditionType == "Location") });
            else if (condition.ConditionType == "HandoverItem" && Targets(condition) is { Count: > 0 } wanted && condition.DogtagLevel is null or 0 && Price(wanted) is { } price)
            {
                var partner = finish.Find(other => other.ConditionType == "FindItem" && Targets(other) is { } found && found.Count == wanted.Count && !found.Except(wanted).Any());
                goals.Add(new QuestGoal(condition.Id.ToString(), ObjectiveKind.Handover, (int)(condition.Value ?? 1)) { Price = price, FoundInRaid = condition.OnlyFoundInRaid == true, Partner = partner?.Id.ToString() });
            }
        }
        var fights = finish.Exists(condition => condition.Counter?.Conditions.Exists(part => part.ConditionType == "Kills") == true);
        return new QuestInfo(quest.Id.ToString(), Stage(quest, stages, []) == 1, !fights && !NoExtraKills.Contains(quest.Type), goals);
    }

    /// <summary>Nur einfache Kampfziele. Alles mit Boss, Ausrüstung, Zone oder „in einem Raid“ behält seinen besonderen Reiz.</summary>
    private static QuestTarget? GenericKill(QuestCondition condition)
    {
        if (condition.ConditionType != "CounterCreator" || condition.OneSessionOnly == true || condition.Counter is not { } counter || counter.Conditions.Exists(part => part.ConditionType is not ("Kills" or "Location"))) return null;
        if (counter.Conditions.Where(part => part.ConditionType == "Kills").ToList() is not [var kills]) return null;
        if (kills.EnemyEquipmentInclusive?.Any() == true || kills.EnemyEquipmentExclusive?.Any() == true || kills.WeaponModsInclusive?.Any() == true || kills.WeaponModsExclusive?.Any() == true || kills.EnemyHealthEffects?.Count > 0 || kills.EnemyHealthBuffs?.Count > 0) return null;
        if (counter.Conditions.Exists(part => part.ConditionType == "Location" && part.Target?.List?.Exists(map => map.Contains("event", StringComparison.OrdinalIgnoreCase) || map is "Terminal" or "Labyrinth" or "Icebreaker") == true)) return null;
        var roles = kills.SavageRole ?? [];
        return (kills.Target?.Item ?? kills.Target?.List?.FirstOrDefault()) switch
        {
            "Any" when roles.Count == 0 => QuestTarget.Any,
            "AnyPmc" when roles.Count == 0 => QuestTarget.Pmc,
            "Savage" when roles.Count == 0 || roles.Contains("assault") && !roles.Except(ScavRoles).Any() => QuestTarget.Scav,
            _ => null,
        };
    }

    private static List<string> Targets(QuestCondition condition) => condition.Target?.List ?? (condition.Target?.Item is { } single ? [single] : []);

    /// <summary>Mittlerer Handbuchwert. Null bei Questgegenständen und Geld, die lassen sich nicht tauschen.</summary>
    private double? Price(List<string> wanted)
    {
        var prices = new List<double>();
        foreach (var id in wanted)
        {
            if (!templates.Items.TryGetValue(new MongoId(id), out var item) || item.Properties?.QuestItem == true || item.Parent.ToString() == Money) return null;
            if (Handbook.TryGetValue(id, out var price) && price > 0) prices.Add(price);
        }
        return prices.Count == 0 ? null : prices.Order().ElementAt(prices.Count / 2);
    }

    private Dictionary<string, double>? _handbook;
    private Dictionary<string, double> Handbook => _handbook ??= templates.Handbook.Items.GroupBy(item => item.Id.ToString()).ToDictionary(group => group.Key, group => group.First().Price ?? 0);

    /// <summary>Händlerstufe, ab der die Quest erreichbar ist, geschätzt über ihre Voraussetzungen.</summary>
    private int Stage(Quest quest, Dictionary<MongoId, int> known, HashSet<MongoId> path)
    {
        if (known.TryGetValue(quest.Id, out var stage)) return stage;
        if (!path.Add(quest.Id)) return 1;
        stage = 1;
        foreach (var condition in quest.Conditions.AvailableForStart)
        {
            var value = (int)(condition.Value ?? 0);
            if (condition.ConditionType == "TraderLoyalty") stage = Math.Max(stage, value);
            else if (condition.ConditionType == "Level") stage = Math.Max(stage, value >= 30 ? 4 : value >= 20 ? 3 : value >= 12 ? 2 : 1);
            else if (condition.ConditionType == "Quest")
                foreach (var id in Targets(condition)) if (templates.Quests.TryGetValue(new MongoId(id), out var before)) stage = Math.Max(stage, Stage(before, known, path));
            // Aufgabengruppen: Wer genug Quests der Gruppe schafft, schaltet die nächsten frei. Es zählt der leichteste Einstieg in die Gruppe
            else if (condition.ConditionType == "GlobalVariableValue" && Targets(condition).FirstOrDefault() is { } variable && templates.QuestVariables.TryGetValue(new MongoId(variable), out var group))
                stage = Math.Max(stage, group.Quests.Keys.Select(id => templates.Quests.GetValueOrDefault(new MongoId(id.ToString()))?.Conditions.AvailableForStart.Where(start => start.ConditionType == "TraderLoyalty").Max(start => (int?)start.Value)).Min() ?? 1);
        }
        path.Remove(quest.Id);
        return known[quest.Id] = stage;
    }

    private QuestPool Pool()
    {
        var (de, en) = (locales.GetLocaleDb("ge"), locales.GetLocaleDb("en"));
        string Name(Dictionary<string, string> names, string id) => names.GetValueOrDefault($"{id} Name") ?? en.GetValueOrDefault($"{id} Name") ?? id;
        var weapons = templates.Items.Values.Where(item => Handbook.ContainsKey(item.Id.ToString())).ToLookup(item => item.Parent.ToString());

        var groups = new List<WeaponGroup>();
        void Class(string key, string german, string english, bool early, params string[] parents) => groups.Add(new(key, "mit " + german, "with " + english, parents.SelectMany(parent => weapons[parent]).Select(item => item.Id.ToString()).ToList(), early, key is "smg" or "shotgun" or "pistol"));
        Class("assault", "Sturmgewehren", "assault rifles or carbines", true, "5447b5f14bdc2d61278b4567", "5447b5fc4bdc2d87278b4567");
        Class("smg", "Maschinenpistolen", "submachine guns", true, "5447b5e04bdc2d62278b4567");
        Class("shotgun", "Schrotflinten", "shotguns", true, "5447b6094bdc2dc3278b4567");
        Class("pistol", "Pistolen", "pistols", true, "5447b5cf4bdc2d65278b4567");
        Class("bolt", "Repetiergewehren", "bolt-action rifles", false, "5447b6254bdc2dc3278b4568");
        Class("marksman", "halbautomatischen Präzisionsgewehren", "marksman rifles", false, "5447b6194bdc2d67278b4567");
        var guns = groups.SelectMany(group => group.Weapons).ToHashSet();
        foreach (var (caliber, label, early) in new[] { ("Caliber545x39", "5.45x39", true), ("Caliber762x39", "7.62x39", true), ("Caliber9x19PARA", "9x19", true), ("Caliber556x45NATO", "5.56x45", false), ("Caliber762x51", "7.62x51", false), ("Caliber762x54R", "7.62x54R", false), ("Caliber9x39", "9x39", false), ("Caliber1143x23ACP", ".45 ACP", false) })
            groups.Add(new(caliber, $"mit Waffen im Kaliber {label}", $"with {label} weapons", guns.Where(id => templates.Items[new MongoId(id)].Properties?.AmmoCaliber == caliber).ToList(), early));
        groups.RemoveAll(group => group.Weapons.Count < 2);
        var close = groups.Where(group => group.Close).SelectMany(group => group.Weapons).ToHashSet();
        var single = guns.Select(id => new WeaponGroup(id, $"mit folgender Waffe: {Name(de, id)}", $"with this weapon: {Name(en, id)}", [id], false, close.Contains(id))).ToList();

        // Nur was in Behältern auf den Karten liegt, sonst wäre die Quest nicht zu schaffen
        HashSet<string> kinds = ["5448eb774bdc2d0a728b4567", "543be6674bdc2df1348b4569", "543be5664bdc2dd4348b4569"];
        var found = RaidDice.Maps.Select(map => locations.GetLocation(map)?.StaticLoot?.Value).OfType<Dictionary<MongoId, SPTarkov.Server.Core.Models.Eft.Common.StaticLootDetails>>()
            .SelectMany(loot => loot.Values).SelectMany(container => container.ItemDistribution).Select(entry => entry.Tpl.ToString()).ToHashSet();
        var items = found.Where(id => Handbook.GetValueOrDefault(id) > 0 && templates.Items.TryGetValue(new MongoId(id), out var item) && item.Properties?.QuestItem != true && IsKind(item, kinds))
            .Order(StringComparer.Ordinal).Select(id => new LootItem(id, Name(de, id), Name(en, id), Handbook[id])).ToList();
        return new QuestPool(groups, single, items);
    }

    private bool IsKind(TemplateItem item, HashSet<string> kinds)
    {
        for (var steps = 0; steps < 10; steps++)
        {
            if (kinds.Contains(item.Parent.ToString())) return true;
            if (!templates.Items.TryGetValue(item.Parent, out var parent)) return false;
            item = parent;
        }
        return false;
    }

    private Quest Build(Quest original, List<QuestChange> changes, QuestCondition prototype, QuestDiceSettings settings)
    {
        var quest = cloner.Clone(original)!;
        foreach (var reward in quest.Rewards?.Values.SelectMany(list => list) ?? []) if (reward.Type == RewardType.Experience && reward.Value > 0) reward.Value = Math.Round(reward.Value.Value * settings.Experience / 100);
        if (changes.Count == 0) return quest;

        var finish = quest.Conditions.AvailableForFinish;
        foreach (var change in changes)
        {
            if (change.Kind == ObjectiveKind.Handover)
            {
                foreach (var (id, de, en) in new[] { (change.Id, change.De, change.En), (change.Partner, change.PartnerDe, change.PartnerEn) })
                {
                    if (id is null || finish.Find(condition => condition.Id.ToString() == id) is not { } goal) continue;
                    (goal.Target, goal.Value, goal.MinDurability, goal.MaxDurability) = (new ListOrT<string>([change.Item!], null), change.Count, 0, 100);
                    Say(quest, id, de!, en!);
                }
                continue;
            }
            QuestCondition kill;
            if (change.Kind == ObjectiveKind.AddedKill)
            {
                kill = cloner.Clone(prototype)!;
                (kill.Id, kill.Index, kill.ParentId, kill.VisibilityConditions) = (Id(quest, "kill"), finish.Max(condition => condition.Index ?? 0) + 1, "", []);
                kill.Counter!.Id = Id(quest, "counter").ToString();
                finish.Add(kill);
            }
            else if (finish.Find(condition => condition.Id.ToString() == change.Id) is { } known) kill = known;
            else continue;

            kill.Value = change.Count;
            var parts = kill.Counter!.Conditions;
            var shots = parts.Find(part => part.ConditionType == "Kills")!;
            if (change.Kind == ObjectiveKind.AddedKill) shots.Id = Id(quest, "shots");
            shots.Target = new ListOrT<string>(null, change.Target switch { QuestTarget.Scav => "Savage", QuestTarget.Pmc => "AnyPmc", _ => "Any" });
            shots.SavageRole = change.Target == QuestTarget.Scav ? [.. ScavRoles] : [];
            (shots.Weapon, shots.WeaponCaliber, shots.BodyPart) = ([.. change.Weapons], [], change.BodyPart is { } body ? [body] : []);
            shots.Distance = new CounterConditionDistance { Value = change.Distance, CompareMethod = ">=" };
            shots.Daytime = change.Night ? new DaytimeCounter { From = 22, To = 5 } : new DaytimeCounter { From = 0, To = 0 };
            parts.RemoveAll(part => part.ConditionType == "Location");
            if (change.Maps.Count > 0) parts.Add(new QuestConditionCounterCondition { Id = Id(quest, "map" + change.Id), DynamicLocale = false, ConditionType = "Location", Target = new ListOrT<string>([.. change.Maps], null) });
            Say(quest, kill.Id.ToString(), change.De, change.En);
        }
        // Der Kartenhinweis des Originals führt sonst an den falschen Ort
        if (changes.Exists(change => change.Kind == ObjectiveKind.Kill) && finish.TrueForAll(condition => changes.Exists(change => change.Kind == ObjectiveKind.Kill && change.Id == condition.Id.ToString()))) quest.Location = "any";
        foreach (var (language, texts) in quest.Localization!)
            if (texts.TryGetValue(quest.Description, out var story) && story.Length > 0)
                texts[quest.Description] = story + (language == "ge" ? "\n\nNachtrag: Die Lage hat sich geändert. Halte dich an deine Aufgabenliste, was dort steht, gilt." : "\n\nP.S. The situation has changed. Go by your task list, what it says is what I need.");
        return quest;
    }

    private static void Say(Quest quest, string id, string de, string en)
    {
        foreach (var (language, texts) in quest.Localization!) texts[id] = language == "ge" ? de : en;
    }

    /// <summary>Immer dieselbe Kennung für dieselbe Quest, sonst ginge der Fortschritt beim Neustart verloren.</summary>
    private static MongoId Id(Quest quest, string part) => new(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"hideout|{quest.Id}|{part}")))[..24]);
}
