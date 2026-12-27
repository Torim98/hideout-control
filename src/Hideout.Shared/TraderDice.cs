namespace Hideout.Shared;

/// <summary>Wechselnde Bestände und Preise der Händler. Angaben in Prozent, soweit nichts anderes dabeisteht.</summary>
public sealed record TraderDiceSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>Anteil ausverkaufter Angebote. Munition weicht je nach Durchschlag davon ab.</summary>
    public int SoldOut { get; init; } = 35;
    /// <summary>Vorrat für alle zusammen, gemessen am Kauflimit pro Person.</summary>
    public int StockMin { get; init; } = 30;
    public int StockMax { get; init; } = 150;
    /// <summary>Übliche Abweichung vom Originalpreis und die seltene größte.</summary>
    public int Price { get; init; } = 15;
    public int PriceRare { get; init; } = 30;
    /// <summary>Minuten bis zur nächsten Ware.</summary>
    public int MinutesMin { get; init; } = 60;
    public int MinutesMax { get; init; } = 90;
    /// <summary>Grundversorgung und per Quest freigeschaltete Angebote sind bei jeder Lieferung dabei.</summary>
    public bool Protect { get; init; }
    /// <summary>Nummer der Lieferung. Eine höhere Nummer bringt sofort neue Ware.</summary>
    public int Draw { get; init; } = 1;

    public static TraderDiceSettings Clean(TraderDiceSettings? own)
    {
        if (own is null) return new();
        var (stock, price, minutes) = (Math.Clamp(own.StockMin, 1, 1000), Math.Clamp(own.Price, 0, TraderDice.LargestPrice), Math.Clamp(own.MinutesMin, 5, 1440));
        return own with
        {
            SoldOut = Math.Clamp(own.SoldOut, 0, 100), StockMin = stock, StockMax = Math.Clamp(own.StockMax, stock, 1000), Price = price, PriceRare = Math.Clamp(own.PriceRare, price, TraderDice.LargestPrice),
            MinutesMin = minutes, MinutesMax = Math.Clamp(own.MinutesMax, minutes, 1440), Draw = Math.Max(1, own.Draw),
        };
    }
}

/// <param name="Limit">Kauflimit pro Person. Fehlt es, bleibt die Menge original.</param>
/// <param name="Penetration">Durchschlag, nur bei Munition.</param>
/// <param name="Basic">Gehört zur Grundversorgung.</param>
public sealed record TraderOffer(string Id, int? Limit, int Stock, int? Penetration, bool ForMoney, bool Basic);

/// <summary>Lieferung eines Händlers: Vorrat je Angebot und Preisfaktor je Angebot gegen Geld.</summary>
/// <param name="Next">Zeitpunkt der nächsten Lieferung in Unix-Sekunden.</param>
public sealed record TraderShelf(long Next, Dictionary<string, int> Stock, Dictionary<string, double> Prices);

public static class TraderDice
{
    /// <summary>Unter etwa 60 % des Preises lohnt sich der Weiterverkauf an andere Händler.</summary>
    public const int LargestPrice = 35;
    private const double RareShare = 0.1;

    public static double SoldOutChance(TraderDiceSettings settings, TraderOffer offer)
    {
        if (settings.Protect && offer.Basic) return 0;
        // Bei der Vorgabe 25 % für Durchschlag bis 20 und 60 % ab 60
        var factor = offer.Penetration is { } power ? (25 + 35 * Math.Clamp((power - 20) / 40.0, 0, 1)) / 35 : 1;
        return Math.Min(1, settings.SoldOut / 100.0 * factor);
    }

    public static int Stock(TraderDiceSettings settings, TraderOffer offer, Random random)
    {
        if (random.NextDouble() < SoldOutChance(settings, offer)) return 0;
        return offer.Limit is { } limit ? Math.Max(1, (int)Math.Round(limit * Between(settings.StockMin, settings.StockMax, random) / 100)) : Math.Max(1, offer.Stock);
    }

    /// <summary>Weicht nach oben und unten gleich oft ab, der Durchschnittspreis bleibt also.</summary>
    public static double PriceFactor(TraderDiceSettings settings, Random random)
    {
        var change = random.NextDouble() < RareShare ? Between(settings.Price, settings.PriceRare, random) * (random.Next(2) * 2 - 1) : Between(-settings.Price, settings.Price, random);
        return Math.Round(1 + change / 100, 4);
    }

    /// <summary>Ganze Preise bleiben ganz, sehr kleine und krumme haben wie im Original zwei Nachkommastellen.</summary>
    public static double Price(double original, double factor) => Math.Max(Math.Min(original, 0.01), Math.Round(original * factor, original % 1 == 0 && original >= 10 ? 0 : 2));

    public static TraderShelf Fill(TraderDiceSettings settings, IReadOnlyCollection<TraderOffer> offers, long next, Random random) =>
        new(next, offers.ToDictionary(offer => offer.Id, offer => Stock(settings, offer, random)), offers.Where(offer => offer.ForMoney).ToDictionary(offer => offer.Id, _ => PriceFactor(settings, random)));

    private static double Between(double from, double to, Random random) => from + (to - from) * random.NextDouble();
}

/// <summary>Höchstens so viel hat Fence im Angebot. Der Rabattbereich für hohes Ansehen schrumpft im selben Verhältnis.</summary>
public static class WeakFence
{
    public const int Items = 40, Weapons = 5, Armor = 2, DiscountItems = 8, DiscountWeapons = 1, DiscountArmor = 1;
    /// <summary>Schlechtester Zustand in Prozent.</summary>
    public const int Condition = 30;
    public const int RefreshSeconds = 3600;
    /// <summary>Aufschlag auf den Handbuchwert. Das Original nimmt 1,62.</summary>
    public const double Price = 2;
}
