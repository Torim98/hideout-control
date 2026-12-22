namespace Hideout.Shared;

public static class TeamDraw
{
    private static readonly string[] TeamNames = ["Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima"];

    public static string NameOf(int index) => index < TeamNames.Length ? TeamNames[index] : $"Team {index + 1}";

    /// <summary>
    /// Lost Teams aus. Geht die Zahl nicht auf, werden die Teams so gleichmäßig wie möglich besetzt
    /// (5 Spieler in 2er-Teams = 2/2/1, 7 in 3er-Teams = 3/2/2), statt am Ende einen Rest zu bilden.
    /// </summary>
    public static List<TeamInfo> Draw(IEnumerable<string> players, TeamMode mode, int teamSize, int seed)
    {
        var pool = players.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (pool.Length == 0) return [];
        new Random(seed).Shuffle(pool);

        var size = SizeOf(mode, teamSize);
        var count = mode == TeamMode.OneTeam ? 1 : (int)Math.Ceiling(pool.Length / (double)size);
        var teams = Enumerable.Range(0, count).Select(i => new TeamInfo(i, NameOf(i), [])).ToList();
        for (var i = 0; i < pool.Length; i++) teams[i % count].Members.Add(pool[i]);
        return teams;
    }

    /// <summary>Setzt einen Nachzügler ins kleinste Team mit freiem Platz oder eröffnet ein neues. Liefert den Teamindex.</summary>
    public static int AddLate(List<TeamInfo> teams, string player, TeamMode mode, int teamSize)
    {
        var existing = teams.Find(team => team.Members.Contains(player));
        if (existing is not null) return existing.Index;

        var size = SizeOf(mode, teamSize);
        var target = teams.Where(team => team.Members.Count < size).MinBy(team => team.Members.Count);
        if (target is null)
        {
            target = new TeamInfo(teams.Count, NameOf(teams.Count), []);
            teams.Add(target);
        }
        target.Members.Add(player);
        return target.Index;
    }

    private static int SizeOf(TeamMode mode, int teamSize) => mode switch
    {
        TeamMode.OneTeam => int.MaxValue,
        TeamMode.FreeForAll => 1,
        _ => Math.Clamp(teamSize, 2, 5),
    };
}

/// <summary>Passt die Gruppengrößen der KI-PMCs an die Teamgröße der Spieler an.</summary>
public static class BotGroups
{
    private const int LargestGroup = 5;

    /// <summary>
    /// EFT zieht für jede Gruppe zufällig einen Eintrag der Liste als Zahl der Begleiter, mehrfache Einträge kommen öfter.
    /// Die Größen streuen um das Spielerteam: am häufigsten gleich groß, oft um eins daneben, selten um zwei.
    /// Einzelkämpfer treffen meist auf Einzelne und ab und zu auf ein Duo.
    /// </summary>
    public static string EscortAmount(TeamMode mode, int teamSize, int playerCount)
    {
        var size = mode switch
        {
            TeamMode.FreeForAll => 1,
            TeamMode.OneTeam => Math.Clamp(playerCount, 1, LargestGroup),
            _ => Math.Clamp(teamSize, 2, LargestGroup),
        };
        (int Offset, int Weight)[] spread = size == 1 ? [(0, 4), (1, 1)] : [(-2, 1), (-1, 2), (0, 4), (1, 2), (2, 1)];
        return string.Join(',', spread.Where(entry => size + entry.Offset is >= 1 and <= LargestGroup).SelectMany(entry => Enumerable.Repeat(size + entry.Offset - 1, entry.Weight)));
    }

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
