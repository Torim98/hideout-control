namespace Hideout.Shared;

/// <summary>Wie stark die Raids schwanken. Jede Gegnerart wird für sich gewürfelt, dadurch entstehen beliebige Mischungen.</summary>
public sealed record DiceSettings
{
    public const int Moods = 4, Forms = 4, BossColumns = 5, GroupColumns = 4;

    public bool Enabled { get; init; } = true;
    /// <summary>Anteile für ruhig, normal, voll und Eskalation.</summary>
    public int[] Pmcs { get; init; } = [25, 40, 25, 10];
    public int[] Scavs { get; init; } = [25, 40, 25, 10];
    /// <summary>Tagesform der KI-PMCs: Anteile für Anfänger, gemischt, erfahren und Profis. Mit der Vorgabe bleibt der Durchschnitt über viele Raids wie ohne sie.</summary>
    public int[] Skills { get; init; } = [30, 50, 15, 5];
    /// <summary>Anteile für 0 bis 4 Bosse gleichzeitig.</summary>
    public int[] Bosses { get; init; } = [25, 40, 22, 10, 3];
    /// <summary>Anteile für 0 bis 3 zusätzliche Gruppen Raider, Rogues oder Kultisten.</summary>
    public int[] Groups { get; init; } = [55, 30, 12, 3];
    /// <summary>So viel wahrscheinlicher ist ein Boss auf seiner Heimatkarte als ein fremder. Sonst wären Boss-Quests kaum lösbar.</summary>
    public int HomeBoss { get; init; } = 3;
    /// <summary>Obergrenze aus PMCs, Bossen, Wachen und Scavs zusammen, damit volle Raids flüssig bleiben.</summary>
    public int MaxBots { get; init; } = 45;
    /// <summary>Trupps der KI-PMCs starten irgendwo. Tarkov schickt viele davon auf einigen Karten immer in dieselben Gebiete.</summary>
    public bool FreePmcs { get; init; } = true;

    public static DiceSettings Clean(DiceSettings? own)
    {
        var standard = new DiceSettings();
        if (own is null) return standard;
        return own with
        {
            Pmcs = Row(own.Pmcs, standard.Pmcs), Scavs = Row(own.Scavs, standard.Scavs), Skills = Row(own.Skills, standard.Skills), Bosses = Row(own.Bosses, standard.Bosses), Groups = Row(own.Groups, standard.Groups),
            HomeBoss = Math.Clamp(own.HomeBoss, 1, 20), MaxBots = Math.Clamp(own.MaxBots, 15, 80),
        };
    }

    internal static int[] Row(int[]? own, int[] standard)
    {
        var row = Enumerable.Range(0, standard.Length).Select(i => own is not null && i < own.Length ? Math.Clamp(own[i], 0, 100) : 0).ToArray();
        return row.Sum() > 0 ? row : standard;
    }
}

/// <summary>Verteilt Trupps über die Karte: Erst wenn jedes Gebiet dran war, kommt eines doppelt vor.</summary>
public sealed class ZoneBag(IEnumerable<string> zones, Random random)
{
    private readonly string[] _all = zones.Distinct(StringComparer.Ordinal).ToArray();
    private readonly List<string> _left = [];

    /// <summary>Mit nur einem Gebiet gibt es nichts zu verteilen.</summary>
    public bool Useful => _all.Length > 1;

    public string Next()
    {
        if (_left.Count == 0) _left.AddRange(_all);
        var index = random.Next(_left.Count);
        var zone = _left[index];
        _left.RemoveAt(index);
        return zone;
    }
}

public sealed record RaidRoll(double Pmcs, double Scavs, List<string> Bosses, List<string> Groups, int Form = 1);

public static class RaidDice
{
    /// <summary>Boss und seine Heimatkarten, auf der ersten steht die Vorlage samt Wachen. Zryachiy und Partisan bleiben bei ihren eigenen Regeln.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Bosses = new Dictionary<string, string[]>
    {
        ["bossBully"] = ["bigmap"], ["bossGluhar"] = ["rezervbase"], ["bossKilla"] = ["interchange"], ["bossKojaniy"] = ["woods"], ["bossSanitar"] = ["shoreline"],
        ["bossTagilla"] = ["factory4_day", "factory4_night", "interchange"], ["bossKnight"] = ["bigmap", "woods", "lighthouse", "shoreline"],
        ["bossBoar"] = ["tarkovstreets"], ["bossKolontay"] = ["tarkovstreets", "sandbox_high"],
    };

    public static readonly IReadOnlyDictionary<string, string> Groups = new Dictionary<string, string>
    {
        ["pmcBot"] = "rezervbase", ["exUsec"] = "lighthouse", ["sectantPriest"] = "bigmap",
    };

    /// <summary>Nur normale Karten. Labyrinth, Terminal, Icebreaker und Events haben eigene Abläufe.</summary>
    public static readonly IReadOnlyList<string> Maps =
        ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high"];

    private static readonly (double From, double To)[] Factors = [(0.35, 0.7), (0.8, 1.2), (1.3, 1.7), (1.8, 2.4)];

    public static readonly IReadOnlyList<string> FormNames = ["Anfänger", "gemischt", "erfahren", "Profis"];
    private static readonly string[] Difficulties = ["easy", "normal", "hard", "impossible"];
    /// <summary>Anteile der vier Schwierigkeiten je Tagesform. Auch ein Raid voller Anfänger hat Könner und umgekehrt, sonst wäre er nach dem ersten Kampf durchschaut.</summary>
    private static readonly int[][] FormShares = [[30, 55, 15, 0], [10, 50, 30, 10], [3, 27, 50, 20], [0, 10, 45, 45]];

    public static string Difficulty(int form, Random random) => Difficulties[Index(FormShares[form], random)];

    public static RaidRoll Draw(DiceSettings settings, string map, Random random)
    {
        settings = DiceSettings.Clean(settings);
        var bosses = Pick(Bosses.Keys, boss => Bosses[boss].Contains(map, StringComparer.OrdinalIgnoreCase) ? settings.HomeBoss : 1, Index(settings.Bosses, random), random);
        return new RaidRoll(Factor(settings.Pmcs, random), Factor(settings.Scavs, random), bosses, Pick(Groups.Keys, _ => 1, Index(settings.Groups, random), random), Index(settings.Skills, random));
    }

    public const int FewestScavs = 5;

    /// <summary>Rundet zufällig auf oder ab, sodass der Durchschnitt stimmt.</summary>
    public static int Round(double value, Random random) => (int)Math.Floor(value) + (random.NextDouble() < value - Math.Floor(value) ? 1 : 0);

    /// <summary>Obergrenze für gleichzeitige Bots. PMCs, Bosse und Wachen erscheinen auch darüber hinaus, deshalb zählen sie hier vorab mit.</summary>
    public static int BotLimit(int original, double factor, double others, int maximum)
    {
        return (int)Math.Round(Math.Clamp(original * factor, FewestScavs, Math.Max(FewestScavs, maximum - others)));
    }

    /// <summary>EFT wählt aus der Liste einen Eintrag, hier fällt die Wahl schon vorher.</summary>
    public static string PickEscort(string? escorts, Random random)
    {
        var values = (escorts ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return values.Length == 0 ? "0" : values[random.Next(values.Length)];
    }

    private static double Factor(int[] shares, Random random)
    {
        var (from, to) = Factors[Index(shares, random)];
        return from + (to - from) * random.NextDouble();
    }

    internal static int Index(int[] shares, Random random)
    {
        var hit = random.Next(shares.Sum());
        for (var i = 0; i < shares.Length; i++) if ((hit -= shares[i]) < 0) return i;
        return shares.Length - 1;
    }

    private static List<string> Pick(IEnumerable<string> pool, Func<string, int> weight, int count, Random random)
    {
        var (left, picked) = (pool.ToList(), new List<string>());
        while (picked.Count < count && left.Count > 0)
        {
            var name = left[Index(left.Select(weight).ToArray(), random)];
            left.Remove(name);
            picked.Add(name);
        }
        return picked;
    }
}
