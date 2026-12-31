namespace Hideout.Shared;

public static class TeamDraw
{
    private static readonly string[] TeamNames = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima"];

    public static string NameOf(int index) => index < TeamNames.Length ? TeamNames[index] : $"Team {index + 1}";

    /// <summary>
    /// Lost Teams aus. Geht die Zahl nicht auf, werden die Teams so gleichmäßig wie möglich besetzt
    /// (5 Spieler in 2er-Teams = 2/2/1, 7 in 3er-Teams = 3/2/2), statt am Ende einen Rest zu bilden.
    /// </summary>
    public static List<TeamInfo> Draw(IEnumerable<string> players, TeamMode mode, int teamSize, int seed, bool scav = false)
    {
        var pool = players.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (pool.Length == 0) return [];
        new Random(seed).Shuffle(pool);

        var size = SizeOf(mode, teamSize);
        var count = mode == TeamMode.OneTeam ? 1 : (int)Math.Ceiling(pool.Length / (double)size);
        var teams = Enumerable.Range(0, count).Select(i => new TeamInfo(i, NameOf(i), [], scav)).ToList();
        for (var i = 0; i < pool.Length; i++) teams[i % count].Members.Add(pool[i]);
        return teams;
    }

    /// <summary>Setzt einen Nachzügler ins kleinste Team mit freiem Platz oder eröffnet ein neues. Liefert den Teamindex.</summary>
    public static int AddLate(List<TeamInfo> teams, string player, TeamMode mode, int teamSize, bool scav = false)
    {
        var existing = teams.Find(team => team.Members.Contains(player));
        if (existing is not null && existing.Scav == scav) return existing.Index;
        // Ausgelost für die andere Seite. Das leere Team bleibt stehen, damit sich keine Nummer verschiebt
        existing?.Members.Remove(player);

        var size = SizeOf(mode, teamSize);
        var target = teams.Where(team => team.Scav == scav && team.Members.Count < size).MinBy(team => team.Members.Count);
        if (target is null)
        {
            target = new TeamInfo(teams.Count, NameOf(teams.Count), [], scav);
            teams.Add(target);
        }
        target.Members.Add(player);
        return target.Index;
    }

    private static int SizeOf(TeamMode mode, int teamSize) => mode switch
    {
        TeamMode.OneTeam => int.MaxValue,
        TeamMode.FreeForAll => 1,
        _ => Math.Clamp(teamSize, 2, BotGroups.LargestTeam),
    };
}

/// <summary>Passt die Gruppengrößen der KI-PMCs an die Teamgröße der Spieler an.</summary>
public static class BotGroups
{
    public const int LargestTeam = 10, LargestGroup = 10;
    private const int MaxEntries = 100;

    /// <summary>
    /// Vorgabe in Prozent, Zeile = eigene Teamgröße ab 1, Spalte = Gruppengröße ab 1. Streut breit um das eigene Team,
    /// damit niemand vorher weiß, was kommt: am häufigsten etwa gleich groß, dazu Einzelgänger und ab und zu ein größerer Trupp.
    /// </summary>
    public static int[][] DefaultShares() =>
    [
        [70, 20, 7, 3, 0, 0, 0, 0, 0, 0],
        [25, 38, 22, 10, 5, 0, 0, 0, 0, 0],
        [15, 22, 30, 18, 10, 5, 0, 0, 0, 0],
        [10, 14, 20, 28, 16, 8, 4, 0, 0, 0],
        [8, 10, 15, 20, 25, 14, 8, 0, 0, 0],
        [6, 8, 10, 14, 18, 24, 12, 8, 0, 0],
        [5, 6, 8, 10, 14, 18, 22, 10, 7, 0],
        [5, 5, 6, 8, 11, 14, 18, 20, 8, 5],
        [5, 5, 5, 7, 9, 12, 15, 17, 17, 8],
        [5, 5, 5, 6, 8, 10, 12, 14, 16, 19],
    ];

    /// <summary>Bringt die Tabelle auf volle Größe. Fehlende oder leere Zeilen bekommen die Vorgabe.</summary>
    public static int[][] Clean(int[][]? shares) => DefaultShares().Select((standard, index) =>
    {
        var row = shares is not null && index < shares.Length && shares[index] is { } own ? Enumerable.Range(0, LargestGroup).Select(i => i < own.Length ? Math.Clamp(own[i], 0, 100) : 0).ToArray() : standard;
        return row.Sum() > 0 ? row : standard;
    }).ToArray();

    /// <summary>EFT zieht für jede Gruppe zufällig einen Eintrag der Liste als Zahl der Begleiter, mehrfache Einträge kommen entsprechend öfter.</summary>
    public static string EscortAmount(RoundSettings settings, int playerCount)
    {
        var size = settings.Mode switch
        {
            TeamMode.FreeForAll => 1,
            TeamMode.OneTeam => Math.Clamp(playerCount, 1, LargestTeam),
            _ => Math.Clamp(settings.TeamSize, 2, LargestTeam),
        };
        var row = Clean(settings.BotGroupShares)[size - 1];
        var divisor = row.Aggregate(Divisor);
        double sum = row.Sum();
        // Kurz halten, aber keine gewünschte Größe ganz verlieren
        var counts = sum / divisor <= MaxEntries ? row.Select(share => share / divisor) : row.Select(share => share == 0 ? 0 : Math.Max(1, (int)Math.Round(share * MaxEntries / sum)));
        return string.Join(',', counts.SelectMany((count, escorts) => Enumerable.Repeat(escorts, count)));
    }

    private static int Divisor(int a, int b) => b == 0 ? a : Divisor(b, a % b);

    public static double AverageSize(string? escorts)
    {
        var values = (escorts ?? "0").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(value => int.TryParse(value, out var number) ? number : 0).ToArray();
        return 1 + (values.Length == 0 ? 0 : values.Average());
    }

    /// <summary>
    /// Größere Gruppen bedeuten mehr Bots. Der Faktor senkt die Spawnchance so, dass höchstens die Hälfte
    /// mehr KI-PMCs als im Original entsteht, sonst bricht die Leistung des Raid-Hosts ein.
    /// </summary>
    public static double ChanceFactor(double originalTotal, double newTotal) =>
        newTotal <= 0 || originalTotal <= 0 ? 1 : Math.Min(1, originalTotal * 1.5 / newTotal);
}
