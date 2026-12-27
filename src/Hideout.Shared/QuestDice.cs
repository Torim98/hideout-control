namespace Hideout.Shared;

/// <summary>Zufällige Quests. Alle Angaben in Prozent, die Vorgaben entsprechen dem alten Quest Randomizer, nur die Erfahrung ist nicht mehr halbiert.</summary>
public sealed record QuestDiceSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>Kampfziel verlangt eine Waffengattung, ein Kaliber oder selten eine bestimmte Waffe.</summary>
    public int Weapon { get; init; } = 70;
    public int Location { get; init; } = 25;
    /// <summary>Je für Körpertreffer, Entfernung und Nacht.</summary>
    public int Special { get; init; } = 5;
    /// <summary>Quest ohne Kampf bekommt ein Kampfziel dazu.</summary>
    public int AddKills { get; init; } = 60;
    public int Items { get; init; } = 85;
    public int Experience { get; init; } = 100;
    /// <summary>Nummer der Auslosung. Eine höhere Nummer lost neu aus.</summary>
    public int Draw { get; init; } = 1;

    public static QuestDiceSettings Clean(QuestDiceSettings? own) => own is null ? new() : own with
    {
        Weapon = Math.Clamp(own.Weapon, 0, 100), Location = Math.Clamp(own.Location, 0, 100), Special = Math.Clamp(own.Special, 0, 100), AddKills = Math.Clamp(own.AddKills, 0, 100),
        Items = Math.Clamp(own.Items, 0, 100), Experience = Math.Clamp(own.Experience, 10, 300), Draw = Math.Max(1, own.Draw),
    };
}

public enum QuestTarget { Any, Scav, Pmc }
public enum ObjectiveKind { Kill, AddedKill, Handover }

/// <param name="Close">Für kurze Entfernungen gemacht, verträgt keine Mindestentfernung.</param>
public sealed record WeaponGroup(string Key, string De, string En, List<string> Weapons, bool Early, bool Close = false);
public sealed record LootItem(string Id, string De, string En, double Price);

/// <summary>Woraus gewürfelt wird.</summary>
public sealed record QuestPool(List<WeaponGroup> Groups, List<WeaponGroup> Single, List<LootItem> Items);

/// <summary>Ein veränderbares Ziel einer Quest.</summary>
/// <param name="Partner">Zugehöriges „Finde“-Ziel einer Abgabe.</param>
public sealed record QuestGoal(string Id, ObjectiveKind Kind, int Count)
{
    public QuestTarget Target { get; init; }
    public bool HasMap { get; init; }
    public double Price { get; init; }
    public bool FoundInRaid { get; init; }
    public string? Partner { get; init; }
}

/// <param name="Early">Anfängerquest: keine seltenen Waffen, keine PMCs, keine Sonderbedingungen.</param>
/// <param name="CanAddKills">Hat selbst kein Kampfziel und verträgt ein zusätzliches.</param>
public sealed record QuestInfo(string Id, bool Early, bool CanAddKills, List<QuestGoal> Goals);

/// <summary>Ausgelostes Ziel samt fertigem Text.</summary>
public sealed record QuestChange(string Id, ObjectiveKind Kind, int Count, string De, string En)
{
    public QuestTarget Target { get; init; }
    public List<string> Weapons { get; init; } = [];
    public List<string> Maps { get; init; } = [];
    public string? BodyPart { get; init; }
    public int Distance { get; init; }
    public bool Night { get; init; }
    public string? Item { get; init; }
    public string? Partner { get; init; }
    public string? PartnerDe { get; init; }
    public string? PartnerEn { get; init; }
}

/// <summary>Eine leere Liste heißt: Diese Quest bleibt, wie sie ist.</summary>
public sealed record QuestPlan(int Draw, Dictionary<string, List<QuestChange>> Quests);

public static class QuestDice
{
    private sealed record Map(string De, string En, string[] Ids, bool Early);
    private static readonly Map[] MapPool =
    [
        new("Customs", "Customs", ["bigmap"], true), new("Woods", "Woods", ["Woods"], true), new("Interchange", "Interchange", ["Interchange"], true), new("Factory", "Factory", ["factory4_day", "factory4_night"], true),
        new("Ground Zero", "Ground Zero", ["Sandbox", "Sandbox_high"], true), new("Shoreline", "Shoreline", ["Shoreline"], true), new("Reserve", "Reserve", ["RezervBase"], false),
        new("Lighthouse", "Lighthouse", ["Lighthouse"], false), new("Streets of Tarkov", "Streets of Tarkov", ["TarkovStreets"], false),
    ];
    private static readonly (string Id, string De, string En)[] Parts = [("Head", "mit Kopftreffern", "with headshots"), ("Chest", "mit Treffern in den Brustkorb", "with thorax shots"), ("Stomach", "mit Bauchtreffern", "with stomach shots")];

    /// <summary>
    /// Ergänzt den Plan um fehlende Quests oder lost bei neuer Nummer alles neu aus. Begonnene Quests ändern sich nie,
    /// sonst wäre der Fortschritt eines Mitspielers verloren.
    /// </summary>
    public static QuestPlan Update(QuestPlan? old, QuestDiceSettings settings, IEnumerable<QuestInfo> quests, IReadOnlySet<string> running, Func<QuestPool> pool, Random random)
    {
        settings = QuestDiceSettings.Clean(settings);
        var keep = old is not null && old.Draw == settings.Draw;
        var plan = new Dictionary<string, List<QuestChange>>();
        QuestPool? source = null;
        foreach (var quest in quests)
        {
            if (old?.Quests.GetValueOrDefault(quest.Id) is { } known && (keep || running.Contains(quest.Id))) plan[quest.Id] = known;
            else plan[quest.Id] = running.Contains(quest.Id) ? [] : Roll(quest, settings, source ??= pool(), random);
        }
        return new QuestPlan(settings.Draw, plan);
    }

    public static bool IsComplete(QuestPlan? plan, QuestDiceSettings settings, IEnumerable<string> quests) => plan is not null && plan.Draw == QuestDiceSettings.Clean(settings).Draw && quests.All(plan.Quests.ContainsKey);

    public static List<QuestChange> Roll(QuestInfo quest, QuestDiceSettings settings, QuestPool pool, Random random)
    {
        var changes = new List<QuestChange>();
        var used = new HashSet<string>();
        foreach (var goal in quest.Goals)
        {
            if (goal.Kind == ObjectiveKind.Kill) changes.Add(Kill(goal, quest.Early, settings, pool, random));
            else if (goal.Kind == ObjectiveKind.Handover && Hit(settings.Items, random) && Handover(goal, pool, used, random) is { } change) changes.Add(change);
        }
        if (quest.CanAddKills && Hit(settings.AddKills, random)) changes.Add(Kill(new QuestGoal("", ObjectiveKind.AddedKill, 5), quest.Early, settings, pool, random));
        return changes;
    }

    private static bool Hit(int percent, Random random) => random.Next(100) < percent;
    private static T Any<T>(IReadOnlyList<T> list, Random random) => list[random.Next(list.Count)];

    private static double Effort(QuestTarget target) => target switch { QuestTarget.Any => 1.2, QuestTarget.Scav => 1, _ => 0.6 };

    private static QuestChange Kill(QuestGoal goal, bool early, QuestDiceSettings settings, QuestPool pool, Random random)
    {
        var target = (random.Next(3), early && goal.Target != QuestTarget.Pmc) switch { (0, _) => QuestTarget.Any, (1, _) or (_, true) => QuestTarget.Scav, _ => QuestTarget.Pmc };
        double count = goal.Count * Effort(target) / Effort(goal.Target) * (0.8 + 0.4 * random.NextDouble());

        WeaponGroup? weapon = null;
        var groups = early ? pool.Groups.Where(group => group.Early).ToList() : pool.Groups;
        if (groups.Count > 0 && Hit(settings.Weapon, random)) weapon = !early && pool.Single.Count > 0 && Hit(10, random) ? Any(pool.Single, random) : Any(groups, random);
        // Ein ortsgebundenes Ziel bleibt ortsgebunden, nur woanders
        var maps = goal.HasMap || Hit(settings.Location, random) ? MapPool.Where(map => map.Early || !early).OrderBy(_ => random.Next()).Take(2).ToList() : [];
        var part = !early && Hit(settings.Special, random) ? Any(Parts, random) : default;
        var distance = !early && weapon?.Close != true && Hit(settings.Special, random) ? 10 * random.Next(3, 9) : 0;
        var night = !early && Hit(settings.Special, random);

        if (weapon is not null) count *= 0.8;
        if (maps.Count > 0 && !goal.HasMap) count *= 0.8;
        if (part.Id is not null) count *= 0.7;
        if (distance > 0) count *= 0.7;
        if (night) count *= 0.7;

        string Text(bool de)
        {
            var text = (de ? "Eliminiere " : "Eliminate ") + target switch { QuestTarget.Scav => "Scavs", QuestTarget.Pmc => de ? "PMCs" : "PMC operatives", _ => de ? "beliebige Gegner" : "any targets" };
            if (part.Id is not null) text += " " + (de ? part.De : part.En);
            if (weapon is not null) text += " " + (de ? weapon.De : weapon.En);
            if (distance > 0) text += de ? $" aus mindestens {distance} m Entfernung" : $" from at least {distance} meters away";
            if (maps.Count > 0) text += (de ? " auf " : " on ") + string.Join(de ? " oder " : " or ", maps.Select(map => de ? map.De : map.En));
            if (night) text += de ? " zwischen 22:00 und 5:00 Uhr" : " between 22:00 and 05:00";
            return text;
        }
        return new QuestChange(goal.Id, goal.Kind, Math.Max(1, (int)Math.Round(count)), Text(true), Text(false))
        {
            Target = target, Weapons = weapon?.Weapons ?? [], Maps = maps.SelectMany(map => map.Ids).ToList(), BodyPart = part.Id, Distance = distance, Night = night,
        };
    }

    private const int MostItems = 12;
    private const double DearestItem = 200_000;

    /// <summary>Tauscht das Item gegen etwas von ähnlichem Gesamtwert. Statt riesiger Mengen verlangt der Händler lieber etwas Wertvolleres.</summary>
    private static QuestChange? Handover(QuestGoal goal, QuestPool pool, HashSet<string> used, Random random)
    {
        if (goal.Price <= 0) return null;
        var total = goal.Count * goal.Price;
        var most = Math.Min(MostItems, Math.Max(3, goal.Count * 2));
        var unit = Math.Min(DearestItem, Math.Max(goal.Price, total / Math.Min(MostItems, goal.Count)));
        var fitting = pool.Items.Where(item => item.Price >= unit * 0.5 && item.Price <= unit * 1.8 && !used.Contains(item.Id)).ToList();
        if (fitting.Count == 0) return null;
        var item = Any(fitting, random);
        used.Add(item.Id);
        var count = Math.Clamp((int)Math.Round(total / item.Price * (0.75 + 0.65 * random.NextDouble())), 1, most);
        var (de, en) = goal.FoundInRaid ? (" (im Raid gefunden)", " (found in raid)") : ("", "");
        return new QuestChange(goal.Id, ObjectiveKind.Handover, count, $"Übergib: {item.De}{de}", $"Hand over: {item.En}{en}")
        {
            Item = item.Id, Partner = goal.Partner, PartnerDe = goal.Partner is null ? null : $"Finde: {item.De}{de}", PartnerEn = goal.Partner is null ? null : $"Find: {item.En}{en}",
        };
    }
}
