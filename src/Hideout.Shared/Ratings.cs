namespace Hideout.Shared;

/// <summary>Wonach die Rangliste sortiert.</summary>
public enum RankingMode { Performance, Elo }

/// <param name="Raids">Raids mit Vergleich, also mit mindestens einem weiteren PMC.</param>
public sealed record Rating(double Value, int Raids)
{
    /// <summary>Vorher hängt der Wert zu sehr an einzelnen Raids.</summary>
    public bool Placed => Raids >= Ratings.RaidsForPlace;
}

/// <summary>
/// Misst Spieler an denen, die im selben Raid waren. Karte und Gegnerzahl fallen dadurch weitgehend heraus, und viel zu spielen bringt allein nichts.
/// Alles entsteht aus den gespeicherten Raids, die Art der Wertung lässt sich also jederzeit rückwirkend wechseln.
/// </summary>
public static class Ratings
{
    public const int RaidsForPlace = 5;
    /// <summary>So viele Raids zählen für die Leistung, ältere verblassen.</summary>
    public const int Window = 20;
    /// <summary>Durchschnittliche Raids, mit denen jeder rechnerisch startet.</summary>
    private const int Prior = 5;
    public const double EloStart = 1000;
    /// <summary>Größte Änderung je Raid. Kleiner findet zu langsam die Reihenfolge, größer lässt die Tabelle springen.</summary>
    private const double EloStep = 16;

    private sealed record Entry(string Id, double Points);

    public static Dictionary<string, Rating> Of(IEnumerable<RaidRecord> raids, RankingMode mode)
    {
        // Als Scav gelten andere Punkte, und allein fehlt der Vergleich
        var compared = raids.OrderBy(raid => raid.Started).ThenBy(raid => raid.Id, StringComparer.Ordinal)
            .Select(raid => raid.Players.Where(player => !player.AsScav).Select(player => new Entry(player.PlayerId, Scorer.Points(player, raid.Rules))).ToList())
            .Where(entries => entries.Count > 1).ToList();
        return mode == RankingMode.Elo ? Elo(compared) : Performance(compared);
    }

    /// <summary>Eigene Punkte im Verhältnis zum Schnitt der anderen, 100 = genauso gut.</summary>
    private static Dictionary<string, Rating> Performance(List<List<Entry>> raids)
    {
        var history = new Dictionary<string, List<(double Own, double Others)>>();
        foreach (var raid in raids)
        {
            var total = raid.Sum(entry => entry.Points);
            foreach (var entry in raid)
            {
                if (!history.TryGetValue(entry.Id, out var list)) history[entry.Id] = list = [];
                list.Add((entry.Points, (total - entry.Points) / (raid.Count - 1)));
            }
        }
        var start = Prior * raids.SelectMany(raid => raid).Select(entry => entry.Points).DefaultIfEmpty().Average();
        return history.ToDictionary(player => player.Key, player =>
        {
            var recent = player.Value.TakeLast(Window).ToList();
            var value = start > 0 ? 100 * (recent.Sum(raid => raid.Own) + start) / (recent.Sum(raid => raid.Others) + start) : 100;
            return new Rating(value, player.Value.Count);
        });
    }

    /// <summary>Jeder Raid ist ein Duell jeder gegen jeden. Das Ergebnis ist der Punkteanteil, ein knapper Raid bewegt also wenig.</summary>
    private static Dictionary<string, Rating> Elo(List<List<Entry>> raids)
    {
        var ratings = new Dictionary<string, Rating>();
        foreach (var raid in raids)
        {
            // Erst alle Änderungen aus den alten Werten berechnen, sonst hinge das Ergebnis von der Reihenfolge ab
            var before = raid.Select(entry => ratings.GetValueOrDefault(entry.Id) ?? new Rating(EloStart, 0)).ToList();
            for (var i = 0; i < raid.Count; i++)
            {
                double surprise = 0;
                for (var j = 0; j < raid.Count; j++)
                {
                    if (i == j) continue;
                    var sum = raid[i].Points + raid[j].Points;
                    surprise += (sum > 0 ? raid[i].Points / sum : 0.5) - Expected(before[i].Value, before[j].Value);
                }
                ratings[raid[i].Id] = new Rating(before[i].Value + EloStep * surprise / (raid.Count - 1), before[i].Raids + 1);
            }
        }
        return ratings;
    }

    /// <summary>Erwarteter Punkteanteil im Duell, 0..1.</summary>
    public static double Expected(double own, double other) => 1 / (1 + Math.Pow(10, (other - own) / 400));
}
