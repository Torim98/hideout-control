namespace Hideout.Shared;

/// <summary>Was sich außer den Gegnern von Raid zu Raid ändert. Jeder Teil ist ein eigener Würfel und läuft unabhängig von den anderen.</summary>
public sealed record ConditionSettings
{
    public const int AirdropColumns = 4;

    public bool Airdrops { get; init; } = true;
    /// <summary>Anteile für 0 bis 3 Airdrops im Raid.</summary>
    public int[] AirdropShares { get; init; } = [65, 27, 7, 1];

    public static ConditionSettings Clean(ConditionSettings? own)
    {
        var standard = new ConditionSettings();
        if (own is null) return standard;
        return own with { AirdropShares = DiceSettings.Row(own.AirdropShares, standard.AirdropShares) };
    }
}

/// <param name="Start">Sekunden vom Raidbeginn bis zum ersten Flugzeug.</param>
/// <param name="Gap">Sekunden zwischen zwei Flugzeugen.</param>
public sealed record AirdropRoll(int Count, int Start, int Gap);

public static class RaidConditions
{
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
}
