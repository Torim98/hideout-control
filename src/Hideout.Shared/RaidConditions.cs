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

    public static ConditionSettings Clean(ConditionSettings? own)
    {
        var standard = new ConditionSettings();
        if (own is null) return standard;
        return own with { AirdropShares = DiceSettings.Row(own.AirdropShares, standard.AirdropShares), Fog = Math.Clamp(own.Fog, LeastFog, MostFog) };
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

public static class RaidConditions
{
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

    private static WeatherRoll Sky(ConditionSettings settings, Random random)
    {
        double Between(double from, double to) => Math.Round(from + (to - from) * random.NextDouble(), 4);
        var (rain, fog) = (random.Next(2) == 0, random.Next(2) == 0);
        return new(Between(rain ? RainCloud : -0.9, 0.9), rain ? random.Next(2, 4) : 1, rain ? Between(0.05, 1) : 0, fog ? Between(ConditionSettings.LeastFog / 1000.0, settings.Fog / 1000.0) : Between(0.001, 0.004),
            random.Next(1, 4), random.Next(1, 9), Between(0, 0.87), random.Next(752, 770), random.Next(-5, 6));
    }
}
