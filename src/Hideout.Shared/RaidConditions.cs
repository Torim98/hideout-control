namespace Hideout.Shared;

/// <summary>Was sich außer den Gegnern von Raid zu Raid ändert. Jeder Teil ist ein eigener Würfel und läuft unabhängig von den anderen.</summary>
public sealed record ConditionSettings
{
    public const int AirdropColumns = 4, LeastFog = 5, MostFog = 100;

    public bool Airdrops { get; init; } = true;
    /// <summary>Anteile für 0 bis 3 Airdrops im Raid.</summary>
    public int[] AirdropShares { get; init; } = [65, 27, 7, 1];

    public bool Weather { get; init; } = true;
    /// <summary>Dichtester möglicher Nebel in Tausendsteln. Tarkov selbst würfelt bis 17. Bei 35 bleiben rechnerisch 50 bis 90 m Sicht, je nachdem, wie der Client den Wert verrechnet.</summary>
    public int Fog { get; init; } = 35;

    /// <summary>Nach jedem Raid eine neue Uhrzeit, sobald auf dem ganzen Server niemand mehr spielt.</summary>
    public bool Time { get; init; } = true;

    /// <summary>Chance in Prozent, dass ein oder zwei Ausgänge zu sind.</summary>
    public int ClosedExits { get; init; } = 6;
    /// <summary>Chance in Prozent, dass schon jemand da war: Ein großer Teil der losen Beute fehlt.</summary>
    public int Looted { get; init; } = 6;
    /// <summary>Chance in Prozent, dass der Strom ausfällt. Schaltet die Client-Mod.</summary>
    public int Blackout { get; init; } = 5;
    /// <summary>Chance in Prozent auf Artilleriebeschuss. Löst die Client-Mod des Hosts aus.</summary>
    public int Artillery { get; init; } = 3;

    /// <summary>Chance in Prozent auf Infizierte. Bei 0 bleibt auch das Halloween-Event von SPT unberührt.</summary>
    public int Zombies { get; init; } = 4;
    /// <summary>Anteile für Spuren, Herd und Ausbruch, siehe <see cref="OutbreakStage"/>.</summary>
    public int[] ZombieShares { get; init; } = [50, 35, 15];
    /// <summary>Nach einem Herd oder Ausbruch ist die Chance dort und nebenan einige Raids lang höher.</summary>
    public bool ZombieSpread { get; init; } = true;

    public static ConditionSettings Clean(ConditionSettings? own)
    {
        var standard = new ConditionSettings();
        if (own is null) return standard;
        return own with { AirdropShares = DiceSettings.Row(own.AirdropShares, standard.AirdropShares), Fog = Math.Clamp(own.Fog, LeastFog, MostFog), ClosedExits = Math.Clamp(own.ClosedExits, 0, 100), Looted = Math.Clamp(own.Looted, 0, 100), Blackout = Math.Clamp(own.Blackout, 0, 100), Artillery = Math.Clamp(own.Artillery, 0, 100),
            Zombies = Math.Clamp(own.Zombies, 0, 100), ZombieShares = DiceSettings.Row(own.ZombieShares, standard.ZombieShares) };
    }
}

/// <param name="Start">Sekunden vom Raidbeginn bis zum ersten Flugzeug.</param>
/// <param name="Gap">Sekunden zwischen zwei Flugzeugen.</param>
public sealed record AirdropRoll(int Count, int Start, int Gap);

/// <param name="Cloud">-1 wolkenlos bis 1 bedeckt.</param>
/// <param name="Rain">Stufe wie in weather.json: 1 trocken, 2 und 3 Regen. Wie stark, sagt <paramref name="RainIntensity"/>.</param>
/// <param name="Warmth">Abweichung vom Üblichen der Tageszeit in Grad.</param>
public sealed record WeatherRoll(double Cloud, int Rain, double RainIntensity, double Fog, int Wind, int WindDirection, double Gusts, int Pressure, int Warmth);

/// <param name="Later">Wetter nach einem Umschwung, null wenn es bleibt.</param>
/// <param name="ChangeAfter">Sekunden bis zum Umschwung.</param>
public sealed record WeatherPlan(WeatherRoll Start, WeatherRoll? Later, int ChangeAfter);

/// <param name="Entries">Startseiten, von denen aus der Ausgang gilt.</param>
/// <param name="Open">Kann in diesem Raid überhaupt offen sein.</param>
/// <param name="Free">Sicher offen und ohne Bedingung.</param>
public sealed record RaidExitInfo(string Name, string[] Entries, bool Open, bool Free);

/// <summary>Was die Client-Mod in diesem Raid auslöst, in Sekunden der gemeinsamen Raidzeit. Lauter Nullen heißt: nichts.</summary>
public sealed record RaidEvents(int BlackoutStart = 0, int BlackoutEnd = 0, int Shelling = 0);

public static class RaidConditions
{
    /// <summary>Karten mit Innenräumen, in denen Lampen etwas ausmachen. Auf Woods gibt es kaum welche.</summary>
    public static readonly IReadOnlyList<string> LampMaps = [.. RaidDice.Maps.Except(["woods"])];
    /// <summary>Nur hier hat Tarkov Gebiete für geplanten Beschuss.</summary>
    public static readonly IReadOnlyList<string> ShelledMaps = ["bigmap", "rezervbase", "shoreline", "woods"];

    /// <summary>So viele freie Ausgänge bleiben jeder Startseite, an der etwas gesperrt wird.</summary>
    public const int FreeExits = 2;
    /// <summary>Anteil der losen Beute, der auf einer geplünderten Karte fehlt.</summary>
    public const double LootedShare = 0.4;
    /// <summary>Auf Factory, Labs und Reserve hängt zu viel an einzelnen Ausgängen.</summary>
    public static readonly IReadOnlyList<string> ClosableMaps = [.. RaidDice.Maps.Except(["factory4_day", "factory4_night", "laboratory", "rezervbase"])];

    /// <summary>So lange dauert ein Wetterumschwung in Sekunden.</summary>
    public const int WeatherTurn = 300;
    /// <summary>Darunter regnet es auch im Original nicht.</summary>
    public const double RainCloud = 0.1;

    /// <summary>Nach 70 % des Raids lohnt sich der Weg zur Kiste nicht mehr.</summary>
    private const double LatestAirdrop = 0.7;
    private const int EarliestAirdrop = 180, ShortestGap = 180, LongestGap = 900;

    public static AirdropRoll Airdrops(ConditionSettings settings, int raidSeconds, Random random)
    {
        var count = RaidDice.Index(settings.AirdropShares, random);
        if (count == 0) return new(0, 0, 0);
        var latest = Math.Max(EarliestAirdrop, (int)(raidSeconds * LatestAirdrop));
        var gap = count == 1 ? LongestGap : random.Next(ShortestGap, Math.Clamp((latest - EarliestAirdrop) / (count - 1), ShortestGap, LongestGap) + 1);
        return new(count, random.Next(EarliestAirdrop, Math.Max(EarliestAirdrop, latest - (count - 1) * gap) + 1), gap);
    }

    /// <summary>Regen und Nebel in jedem zweiten Raid, ein Umschwung in jedem dritten. Alle Werte bleiben in den Grenzen, die Tarkov selbst nutzt, nur der Nebel darf dichter werden.</summary>
    public static WeatherPlan Weather(ConditionSettings settings, Random random)
    {
        var start = Sky(settings, random);
        return random.Next(3) == 0 ? new(start, Sky(settings, random), random.Next(300, 1500)) : new(start, null, 0);
    }

    /// <summary>In jedem dritten Fall ist es von Anfang bis Ende dunkel, sonst für 20 bis 50 % des Raids.</summary>
    public static RaidEvents Blackout(int raidSeconds, Random random)
    {
        if (random.Next(3) == 0) return new(0, int.MaxValue);
        var start = (int)(raidSeconds * (0.1 + 0.5 * random.NextDouble()));
        return new(start, start + (int)(raidSeconds * (0.2 + 0.3 * random.NextDouble())));
    }

    /// <summary>Beginn des Beschusses. Er dauert mit Pausen bis zu einer Viertelstunde und soll deshalb in der ersten Raidhälfte anfangen.</summary>
    public static int Shelling(int raidSeconds, Random random) => random.Next(180, Math.Max(180, (int)(raidSeconds * 0.4)) + 1);

    public static bool Happens(int chance, Random random) => random.Next(100) < chance;

    /// <summary>Fünf Ausgänge brauchen eine grüne Leuchtrakete, in den Kartendaten steht davon nichts. Erkennbar sind sie nur am Namen.</summary>
    public static bool NeedsFlare(string exit) => exit.Contains("flare", StringComparison.OrdinalIgnoreCase) || exit.Contains("sniper", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sperrt einen oder zwei Ausgänge. Leer, wenn die Karte das nicht hergibt: Hat eine Startseite schon von sich aus zu wenige freie Ausgänge, bleibt dort alles offen.</summary>
    public static List<string> CloseExits(IReadOnlyList<RaidExitInfo> exits, Random random)
    {
        var (closed, wanted) = (new List<RaidExitInfo>(), random.Next(1, 3));
        foreach (var exit in exits.Where(exit => exit.Open).OrderBy(_ => random.Next()))
        {
            if (closed.Count == wanted) break;
            if (exit.Entries.All(entry => exits.Except(closed).Count(other => other != exit && other.Free && other.Entries.Contains(entry, StringComparer.OrdinalIgnoreCase)) >= FreeExits)) closed.Add(exit);
        }
        return closed.Select(exit => exit.Name).ToList();
    }

    private static WeatherRoll Sky(ConditionSettings settings, Random random)
    {
        double Between(double from, double to) => Math.Round(from + (to - from) * random.NextDouble(), 4);
        var (rain, fog) = (random.Next(2) == 0, random.Next(2) == 0);
        return new(Between(rain ? RainCloud : -0.9, 0.9), rain ? random.Next(2, 4) : 1, rain ? Between(0.05, 1) : 0, fog ? Between(ConditionSettings.LeastFog / 1000.0, settings.Fog / 1000.0) : Between(0.001, 0.004),
            random.Next(1, 4), random.Next(1, 9), Between(0, 0.87), random.Next(752, 770), random.Next(-5, 6));
    }
}
