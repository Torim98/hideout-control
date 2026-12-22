using Hideout.Shared;

namespace Hideout.Tests;

public class ScoringTests
{
    [Theory]
    [InlineData("assault", VictimKind.Scav), InlineData("marksman", VictimKind.Scav), InlineData("infectedAssault", VictimKind.Scav)]
    [InlineData("pmcBot", VictimKind.Elite), InlineData("exUsec", VictimKind.Elite), InlineData("followerBully", VictimKind.Elite), InlineData("sectantPriest", VictimKind.Elite), InlineData("bossBoarSniper", VictimKind.Elite)]
    [InlineData("pmcUSEC", VictimKind.PmcBot), InlineData("PMCBEAR", VictimKind.PmcBot)]
    [InlineData("bossKilla", VictimKind.Boss), InlineData("bossKnight", VictimKind.Boss), InlineData("followerBigPipe", VictimKind.Boss), InlineData("followerBirdEye", VictimKind.Boss)]
    [InlineData("gifter", VictimKind.Ignored), InlineData("shooterBTR", VictimKind.Ignored), InlineData(null, VictimKind.Ignored)]
    public void Rollen_landen_in_der_richtigen_Klasse(string? role, VictimKind expected) => Assert.Equal(expected, RoleClassifier.Classify(role));

    [Fact]
    public void Scav_Kills_als_Scav_zaehlen_nicht_alles_andere_schon()
    {
        var player = new PlayerRaid { AsScav = true, Exit = RaidExit.Survived, Kills = [new() { Kind = VictimKind.Scav }, new() { Kind = VictimKind.Human }] };
        Assert.Equal(5 + 5, Scorer.Points(player, new ScoringRules()));
        Assert.Equal(1 + 5 + 5, Scorer.Points(player with { AsScav = false }, new ScoringRules()));
    }

    [Theory]
    [InlineData(RaidExit.Survived, 5), InlineData(RaidExit.RunThrough, 1), InlineData(RaidExit.Killed, 0), InlineData(RaidExit.MissingInAction, 0), InlineData(RaidExit.Transit, 0)]
    public void Ausgang_bringt_die_richtigen_Punkte(RaidExit exit, int points) => Assert.Equal(points, Scorer.Points(new PlayerRaid { Exit = exit }, new ScoringRules()));
}

public class TeamDrawTests
{
    private static string[] People(int count) => Enumerable.Range(0, count).Select(i => $"p{i:00}").ToArray();

    [Fact]
    public void Jeder_ist_genau_einmal_dabei_und_Teams_sind_ausgeglichen()
    {
        for (var players = 1; players <= 12; players++)
            for (var size = 2; size <= 4; size++)
                for (var seed = 0; seed < 20; seed++)
                {
                    var teams = TeamDraw.Draw(People(players), TeamMode.Teams, size, seed);
                    Assert.Equal(People(players), teams.SelectMany(t => t.Members).Order());
                    Assert.All(teams, team => Assert.InRange(team.Members.Count, 1, size));
                    Assert.True(teams.Max(t => t.Members.Count) - teams.Min(t => t.Members.Count) <= 1);
                }
    }

    [Fact]
    public void Auslosung_mischt_wirklich() => Assert.True(Enumerable.Range(0, 50).Select(seed => string.Join(',', TeamDraw.Draw(People(4), TeamMode.Teams, 2, seed)[0].Members.Order())).Distinct().Count() >= 5);

    [Fact]
    public void Modi()
    {
        Assert.Single(TeamDraw.Draw(People(7), TeamMode.OneTeam, 2, 1));
        Assert.Equal(7, TeamDraw.Draw(People(7), TeamMode.FreeForAll, 2, 1).Count);
        Assert.Empty(TeamDraw.Draw([], TeamMode.Teams, 2, 1));
    }

    [Fact]
    public void Nachzuegler_fuellen_erst_Luecken_auf()
    {
        var teams = TeamDraw.Draw(People(3), TeamMode.Teams, 2, 5);
        var open = teams.Single(t => t.Members.Count == 1).Index;
        Assert.Equal(open, TeamDraw.AddLate(teams, "neu", TeamMode.Teams, 2));
        Assert.Equal(open, TeamDraw.AddLate(teams, "neu", TeamMode.Teams, 2));
        Assert.Equal(2, TeamDraw.AddLate(teams, "noch einer", TeamMode.Teams, 2));
    }

    [Theory]
    [InlineData(TeamMode.FreeForAll, 2, 5, 1.2), InlineData(TeamMode.Teams, 2, 6, 2.2), InlineData(TeamMode.Teams, 3, 6, 3), InlineData(TeamMode.OneTeam, 2, 4, 3.8), InlineData(TeamMode.OneTeam, 2, 9, 4.4)]
    public void Botgruppen_streuen_um_die_Teamgroesse(TeamMode mode, int size, int players, double average) =>
        Assert.Equal(average, BotGroups.AverageSize(BotGroups.EscortAmount(new RoundSettings { Mode = mode, TeamSize = size }, players)), 0.1);

    [Fact]
    public void Eigene_Gruppentabelle_bis_zehn()
    {
        int[] Row(params (int Size, int Share)[] shares) { var row = new int[10]; foreach (var (size, share) in shares) row[size - 1] = share; return row; }
        string Escorts(int[] row) => BotGroups.EscortAmount(new RoundSettings { Mode = TeamMode.FreeForAll, BotGroupShares = [row] }, 1);
        Assert.Equal("9", Escorts(Row((10, 100))));
        Assert.Equal("0,0,0,9", Escorts(Row((1, 75), (10, 25))));
        var odd = Escorts(Row((1, 98), (2, 1), (10, 1))).Split(',');
        Assert.InRange(odd.Length, 40, 55);
        Assert.Contains("1", odd); Assert.Contains("9", odd);
        Assert.Equal(BotGroups.DefaultShares()[0], BotGroups.Clean([new int[10]])[0]);
        Assert.Equal(BotGroups.DefaultShares(), BotGroups.Clean(null));
        Assert.All(BotGroups.DefaultShares(), row => Assert.Equal((10, 100), (row.Length, row.Sum())));
        Assert.Equal(5, RoundLogic.Configure(new RoundState(), new RoundSettings { BotGroupShares = [[500, -3]] }).Settings.BotGroupShares.Length);
    }

    [Fact]
    public void Botzahl_waechst_hoechstens_um_die_Haelfte()
    {
        Assert.Equal(1, BotGroups.ChanceFactor(100, 120));
        Assert.Equal(150, 300 * BotGroups.ChanceFactor(100, 300), 6);
        Assert.Equal(4.25, BotGroups.AverageSize("2,3,4,4"));
    }
}

public class SpawnPlannerTests
{
    private static List<SpawnCandidate> Map(int count, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, count).Select(i => new SpawnCandidate($"s{i}", random.Next(-600, 600), random.Next(-5, 20), random.Next(-400, 400))).ToList();
    }

    [Fact]
    public void Alle_Clients_rechnen_unabhaengig_von_der_Reihenfolge_dasselbe_aus()
    {
        var points = Map(60, 1);
        var shuffled = points.OrderBy(p => p.X).ToList();
        for (var team = 0; team < 8; team++) Assert.Equal(SpawnPlanner.Pick(points, 42, team), SpawnPlanner.Pick(shuffled, 42, team));
    }

    private static double Distance(SpawnCandidate a, SpawnCandidate b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2) + Math.Pow(a.Z - b.Z, 2));

    [Fact]
    public void Teams_starten_zufaellig_aber_nie_direkt_nebeneinander()
    {
        var gaps = new List<double>();
        for (var seed = 0; seed < 400; seed++)
        {
            var points = Map(60, seed);
            var spots = Enumerable.Range(0, 5).Select(team => SpawnPlanner.Pick(points, seed, team)).ToList();
            Assert.Equal(5, spots.Distinct().Count());
            Assert.True((from a in spots from b in spots where a != b select Distance(a, b)).Min() >= 120, $"Seed {seed}");
            gaps.Add(Distance(spots[0], spots[1]));
        }
        // Mal nah, mal fern: Der Abstand darf kein Muster verraten
        Assert.InRange(gaps.Count(gap => gap < 350), 60, 200);
        Assert.InRange(gaps.Count(gap => gap > 700), 60, 200);
    }

    [Fact]
    public void Kleine_Karte_haelt_kleineren_Abstand()
    {
        var factory = Map(20, 3).Select(p => p with { X = p.X / 12, Y = 0, Z = p.Z / 12 }).ToList();
        for (var seed = 0; seed < 100; seed++) Assert.True(Distance(SpawnPlanner.Pick(factory, seed, 0), SpawnPlanner.Pick(factory, seed, 1)) >= 15);
    }

    [Fact]
    public void Startpunkte_wechseln_zwischen_Raids() => Assert.True(Enumerable.Range(0, 50).Select(seed => SpawnPlanner.Pick(Map(60, 1), seed, 0).Id).Distinct().Count() > 20);

    [Fact]
    public void Mehr_Teams_als_Punkte_stuerzt_nicht_ab()
    {
        Assert.Equal(3, Enumerable.Range(0, 3).Select(team => SpawnPlanner.Pick(Map(3, 1), 7, team)).Distinct().Count());
        for (var team = 0; team < 10; team++) SpawnPlanner.Pick(Map(3, 1), 7, team);
        Assert.Throws<ArgumentException>(() => SpawnPlanner.Pick([], 1, 0));
    }
}

public class StatisticsTests
{
    private static PlayerRaid P(string id, int team, RaidExit exit, params KillRecord[] kills) => new() { PlayerId = id, Name = id, Team = team, Exit = exit, Kills = [.. kills] };
    private static KillRecord K(VictimKind kind, string? victim = null, string body = "Head") => new() { Kind = kind, VictimId = victim, BodyPart = body, Weapon = "AK", Distance = 50 };

    private static readonly RaidRecord[] Raids =
    [
        new() { Id = "1", Ranked = true, Started = DateTimeOffset.UnixEpoch, Players = [P("a", 0, RaidExit.Survived, K(VictimKind.Boss)), P("b", 0, RaidExit.Killed, K(VictimKind.Teammate, "a")) with { KilledByPlayerId = "c" }, P("c", 1, RaidExit.RunThrough, K(VictimKind.Human, "b", "Chest"))] },
        new() { Id = "2", Ranked = false, Started = DateTimeOffset.UnixEpoch.AddDays(1), Players = [P("b", 0, RaidExit.Survived, K(VictimKind.Boss), K(VictimKind.Boss))] },
    ];

    [Fact]
    public void Rangliste_ignoriert_ungewertete_Raids()
    {
        var board = Statistics.Leaderboard(Raids);
        Assert.Equal(["a", "c", "b"], board.Select(s => s.PlayerId));
        Assert.Equal([15, 6, 0], board.Select(s => s.Points));
        Assert.Equal("b", Statistics.Leaderboard(Raids, false)[0].PlayerId);
    }

    [Fact]
    public void Teamwerte_stimmen()
    {
        var b = Statistics.Leaderboard(Raids).Single(s => s.PlayerId == "b");
        Assert.Equal((0, 1, 1), (b.Kills, b.TeamKills, b.Deaths));
        Assert.Equal("c (1×)", b.Nemesis);
        Assert.Equal(1.0, Statistics.Leaderboard(Raids).Single(s => s.PlayerId == "a").CarryShare);
        var duo = Assert.Single(Statistics.Duos(Raids));
        Assert.Equal(("a", "b", 1, 15.0, 0.0, 1), (duo.PlayerA, duo.PlayerB, duo.Raids, duo.PointsPerRaid, duo.BothSurvivedRate, duo.TeamKills));
    }
}
