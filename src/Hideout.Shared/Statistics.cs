namespace Hideout.Shared;

public sealed record PlayerStats
{
    /// <summary>0, solange es zu wenige Raids mit Vergleich gibt.</summary>
    public int Rank { get; init; }
    public Rating Rating { get; init; } = new(0, 0);
    public string PlayerId { get; init; } = "";
    public string Name { get; init; } = "";
    public int Points { get; init; }
    public int Raids { get; init; }
    public double PointsPerRaid => Raids == 0 ? 0 : (double)Points / Raids;
    public int Survived { get; init; }
    public int RunThroughs { get; init; }
    public int Deaths { get; init; }
    public double SurvivalRate => Raids == 0 ? 0 : (double)Survived / Raids;
    public int Kills { get; init; }
    public double KillsPerDeath => Kills / (double)Math.Max(1, Deaths);
    public int ScavKills { get; init; }
    public int EliteKills { get; init; }
    public int PmcBotKills { get; init; }
    public int HumanKills { get; init; }
    public int BossKills { get; init; }
    public int TeamKills { get; init; }
    public int KilledByTeammate { get; init; }
    public double HeadshotRate { get; init; }
    public double LongestKill { get; init; }
    public int BestRaid { get; init; }
    public string FavouriteWeapon { get; init; } = "–";
    public string Nemesis { get; init; } = "–";
    /// <summary>Anteil an den Punkten des eigenen Teams, 0..1. Nur Raids mit mindestens einem Mitspieler.</summary>
    public double? CarryShare { get; init; }
    public double? AverageTeamDistance { get; init; }
    /// <summary>Zeitanteil in höchstens 50 m Entfernung zum nächsten Mitspieler.</summary>
    public double? TogetherShare { get; init; }
}

public sealed record DuoStats(string PlayerA, string PlayerB, int Raids, double PointsPerRaid, double BothSurvivedRate, int TeamKills, double? AverageDistance);

public static class Statistics
{
    /// <param name="rankedOnly">Nur gewertete Raids; für die Rangliste immer true.</param>
    public static List<PlayerStats> Leaderboard(IEnumerable<RaidRecord> raids, bool rankedOnly = true, RankingMode mode = RankingMode.Performance)
    {
        var all = raids.Where(raid => raid.Ranked || !rankedOnly).OrderBy(raid => raid.Started).ToList();
        var names = all.SelectMany(raid => raid.Players).GroupBy(p => p.PlayerId).ToDictionary(g => g.Key, g => g.Last().Name);

        var ratings = Ratings.Of(all, mode);
        return all.SelectMany(raid => raid.Players.Select(player => (raid, player)))
            .GroupBy(entry => entry.player.PlayerId)
            .Select(group => Build(group.Key, names, group.ToList()) with { Rating = ratings.GetValueOrDefault(group.Key) ?? new Rating(0, 0) })
            .OrderByDescending(s => s.Rating.Placed).ThenByDescending(s => s.Rating.Placed ? s.Rating.Value : 0).ThenByDescending(s => s.Points).ThenByDescending(s => s.PointsPerRaid).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select((stats, index) => stats with { Rank = stats.Rating.Placed ? index + 1 : 0 })
            .ToList();
    }

    private static PlayerStats Build(string id, Dictionary<string, string> names, List<(RaidRecord raid, PlayerRaid player)> entries)
    {
        var kills = entries.SelectMany(e => e.player.Kills).Where(k => k.Kind != VictimKind.Ignored).ToList();
        var hostile = kills.Where(k => k.Kind != VictimKind.Teammate).ToList();
        var points = entries.Select(e => Scorer.Points(e.player, e.raid.Rules)).ToList();
        int Count(VictimKind kind) => kills.Count(k => k.Kind == kind);

        double own = 0, team = 0;
        foreach (var (raid, player) in entries)
        {
            var mates = raid.Players.Where(p => p.Team == player.Team).ToList();
            if (mates.Count < 2) continue;
            own += Scorer.Points(player, raid.Rules);
            team += mates.Sum(mate => Scorer.Points(mate, raid.Rules));
        }

        var measured = entries.Where(e => e.player.SecondsMeasured > 0).Select(e => e.player).ToList();
        var seconds = measured.Sum(p => p.SecondsMeasured!.Value);
        var killers = entries.Where(e => e.player.KilledByPlayerId is not null && e.player.KilledByPlayerId != id).ToList();

        return new PlayerStats
        {
            PlayerId = id, Name = names[id], Points = points.Sum(), BestRaid = points.Max(), Raids = entries.Count,
            Survived = entries.Count(e => e.player.Exit == RaidExit.Survived),
            RunThroughs = entries.Count(e => e.player.Exit == RaidExit.RunThrough),
            Deaths = entries.Count(e => e.player.Exit is RaidExit.Killed or RaidExit.MissingInAction or RaidExit.Left),
            Kills = hostile.Count, ScavKills = Count(VictimKind.Scav), EliteKills = Count(VictimKind.Elite),
            PmcBotKills = Count(VictimKind.PmcBot), HumanKills = Count(VictimKind.Human), BossKills = Count(VictimKind.Boss),
            TeamKills = Count(VictimKind.Teammate),
            KilledByTeammate = killers.Count(e => e.raid.Players.Any(p => p.PlayerId == e.player.KilledByPlayerId && p.Team == e.player.Team)),
            HeadshotRate = hostile.Count == 0 ? 0 : hostile.Count(k => k.BodyPart.Equals("Head", StringComparison.OrdinalIgnoreCase)) / (double)hostile.Count,
            LongestKill = hostile.Count == 0 ? 0 : hostile.Max(k => k.Distance),
            FavouriteWeapon = hostile.Where(k => k.Weapon != "").GroupBy(k => k.Weapon).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "–",
            Nemesis = killers.GroupBy(e => e.player.KilledByPlayerId!).OrderByDescending(g => g.Count())
                .Select(g => $"{names.GetValueOrDefault(g.Key, "?")} ({g.Count()}×)").FirstOrDefault() ?? "–",
            CarryShare = team > 0 ? own / team : null,
            AverageTeamDistance = seconds > 0 ? measured.Sum(p => p.AverageTeamDistance!.Value * p.SecondsMeasured!.Value) / seconds : null,
            TogetherShare = seconds > 0 ? measured.Sum(p => p.SecondsTogether!.Value) / seconds : null,
        };
    }

    /// <summary>Wie gut spielen zwei Leute zusammen? Ein Eintrag je Paar, das mindestens einmal im selben Team war.</summary>
    public static List<DuoStats> Duos(IEnumerable<RaidRecord> raids, bool rankedOnly = true)
    {
        var pairs = new Dictionary<(string, string), List<(RaidRecord raid, PlayerRaid a, PlayerRaid b)>>();
        var names = new Dictionary<string, string>();
        foreach (var raid in raids.Where(raid => raid.Ranked || !rankedOnly).OrderBy(raid => raid.Started))
        {
            foreach (var player in raid.Players) names[player.PlayerId] = player.Name;
            foreach (var team in raid.Players.GroupBy(player => player.Team))
            {
                var members = team.OrderBy(player => player.PlayerId, StringComparer.Ordinal).ToList();
                for (var i = 0; i < members.Count; i++)
                    for (var j = i + 1; j < members.Count; j++)
                    {
                        var key = (members[i].PlayerId, members[j].PlayerId);
                        if (!pairs.TryGetValue(key, out var list)) pairs[key] = list = [];
                        list.Add((raid, members[i], members[j]));
                    }
            }
        }

        return pairs.Select(pair =>
        {
            var together = pair.Value;
            var distances = together.SelectMany(t => new[] { t.a.AverageTeamDistance, t.b.AverageTeamDistance }).OfType<double>().ToList();
            return new DuoStats(names[pair.Key.Item1], names[pair.Key.Item2], together.Count,
                together.Average(t => Scorer.Points(t.a, t.raid.Rules) + Scorer.Points(t.b, t.raid.Rules)),
                together.Count(t => t.a.Exit == RaidExit.Survived && t.b.Exit == RaidExit.Survived) / (double)together.Count,
                together.Sum(t => t.a.Kills.Count(k => k.Kind == VictimKind.Teammate && k.VictimId == t.b.PlayerId)
                                + t.b.Kills.Count(k => k.Kind == VictimKind.Teammate && k.VictimId == t.a.PlayerId)),
                distances.Count > 0 ? distances.Average() : null);
        }).OrderByDescending(duo => duo.PointsPerRaid).ToList();
    }
}
