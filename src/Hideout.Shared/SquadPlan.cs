namespace Hideout.Shared;

/// <param name="Source">Welcher Trupp der anderen Mod als Vorlage dient.</param>
/// <param name="Extra">Zusätzlich gewürfelt, kommt erst im Lauf des Raids.</param>
public readonly record struct Squad(int Source, double Time, int Size, bool Extra);

/// <summary>Würfelt Trupps auf Grundlage einer Mod, die selbst schon Zeiten und Startplätze vergibt. Bestimmt nur, wie viele es sind und wie groß.</summary>
public static class SquadPlan
{
    /// <summary>So lange zählt ein Trupp als lebend, wenn es um die Zahl gleichzeitiger Bots geht.</summary>
    public const double Lifetime = 900;

    /// <param name="sizes">Gewünschte Gruppengrößen zum Ziehen, null behält die der Vorlage. Die Gesamtzahl bleibt in beiden Fällen gleich.</param>
    public static List<Squad> Draw(IReadOnlyList<(double Time, int Size)> source, double factor, IReadOnlyList<int>? sizes, double raidSeconds, Random random)
    {
        var result = new List<Squad>();
        if (source.Count == 0) return result;
        var left = RaidDice.Round(source.Sum(squad => squad.Size) * factor, random);
        double Late() => Math.Round(raidSeconds * (0.05 + 0.5 * random.NextDouble()));
        var slots = new List<(int Source, bool Extra)>();
        for (var i = 0; i < source.Count; i++)
            for (var copy = RaidDice.Round(factor, random) - 1; copy >= 0; copy--) slots.Add((i, copy > 0));
        // Gemischt, damit kleine Mengen nicht immer nur aus den ersten Trupps bestehen
        foreach (var (index, extra) in slots.OrderBy(_ => random.Next())) Add(index, extra);
        while (left > 0) Add(random.Next(source.Count), true);
        return [.. result.OrderBy(squad => squad.Time)];

        void Add(int index, bool extra)
        {
            if (left <= 0) return;
            var size = Math.Clamp(sizes is { Count: > 0 } ? sizes[random.Next(sizes.Count)] : source[index].Size, 1, left);
            left -= size;
            result.Add(new Squad(index, extra ? Late() : source[index].Time, size, extra));
        }
    }

    /// <summary>Meiste Bots zur selben Zeit. Wer bleibt, bis er stirbt, hat keine Lebensdauer.</summary>
    public static double Peak(IReadOnlyCollection<(double Time, double Size)> passing, double staying) =>
        staying + passing.Select(now => passing.Where(other => other.Time <= now.Time && other.Time > now.Time - Lifetime).Sum(other => other.Size)).DefaultIfEmpty().Max();

    /// <summary>
    /// Obergrenze aller gleichzeitigen Bots. Für Scavs bleibt, was die andere Mod neben ihren Starttrupps vorsieht, mal dem Würfel.
    /// Von den übrigen zählt nur die Hälfte: Im Lauf des Raids stirbt ein Teil, und voll gezählt rückten für jeden davon Scavs nach.
    /// </summary>
    public static int BotLimit(int original, double opening, double factor, double peak, int maximum) =>
        (int)Math.Round(Math.Clamp(peak / 2 + Math.Max(RaidDice.FewestScavs, (original - opening) * factor), RaidDice.FewestScavs, maximum));
}
