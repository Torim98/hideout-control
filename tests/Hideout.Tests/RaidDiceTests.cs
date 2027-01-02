using Hideout.Shared;

namespace Hideout.Tests;

public class RaidDiceTests
{
    private static List<RaidRoll> Rolls(DiceSettings settings, string map, int count = 20000)
    {
        var random = new Random(7);
        return Enumerable.Range(0, count).Select(_ => RaidDice.Draw(settings, map, random)).ToList();
    }

    [Fact]
    public void Anteile_stimmen_und_Mischungen_kommen_vor()
    {
        var rolls = Rolls(new DiceSettings(), "bigmap");
        double Share(Func<RaidRoll, bool> test) => rolls.Count(test) / (double)rolls.Count;
        Assert.Equal(0.25, Share(roll => roll.Pmcs < 0.75), 0.02);
        Assert.Equal(0.10, Share(roll => roll.Scavs > 1.75), 0.02);
        Assert.Equal(0.25, Share(roll => roll.Bosses.Count == 0), 0.02);
        Assert.Equal(0.03, Share(roll => roll.Bosses.Count == 4), 0.01);
        Assert.Contains(rolls, roll => roll is { Pmcs: < 0.7, Scavs: > 1.8, Bosses.Count: >= 3 });
        Assert.All(rolls, roll => Assert.Equal(roll.Bosses.Count, roll.Bosses.Distinct().Count()));
    }

    [Fact]
    public void Tagesform_schwankt_aber_der_Durchschnitt_bleibt()
    {
        var random = new Random(11);
        var raids = Rolls(new DiceSettings(), "woods", 8000).Select(roll => (roll.Form, Squads: Enumerable.Range(0, 20).Select(_ => RaidDice.Difficulty(roll.Form, random)).ToList())).ToList();
        double Share(string level, int? form = null) => raids.Where(raid => form is null || raid.Form == form).SelectMany(raid => raid.Squads).Average(squad => squad == level ? 1.0 : 0);
        // Anteile von ABPS: 30 % schwer, 10 % sehr schwer
        Assert.Equal(0.30, Share("hard"), 0.02); Assert.Equal(0.10, Share("impossible"), 0.015);
        Assert.Equal(0, Share("impossible", 0)); Assert.Equal(0.45, Share("impossible", 3), 0.03); Assert.True(Share("hard", 0) > 0.1);
        Assert.Equal(0.05, raids.Count(raid => raid.Form == 3) / 8000.0, 0.01);
        // Alte Einstellungen ohne Tagesform bekommen die Vorgabe
        Assert.Equal([30, 50, 15, 5], DiceSettings.Clean(new DiceSettings { Skills = null! }).Skills);
    }

    [Fact]
    public void Trupps_verteilen_sich_erst_ueber_alle_Gebiete()
    {
        var bag = new ZoneBag(["A", "B", "C", "A"], new Random(3));
        Assert.True(bag.Useful);
        var draws = Enumerable.Range(0, 300).Select(_ => bag.Next()).Chunk(3).ToList();
        Assert.All(draws, round => Assert.Equal(["A", "B", "C"], round.Order()));
        Assert.True(draws.Select(round => string.Concat(round)).Distinct().Count() > 4);
        Assert.False(new ZoneBag(["A"], new Random(3)).Useful); Assert.False(new ZoneBag([], new Random(3)).Useful);
    }

    [Theory, MemberData(nameof(AllMaps))]
    public void Jeder_Boss_kommt_auf_jeder_Karte_vor(string map) =>
        Assert.Equal(RaidDice.Bosses.Keys.Order(), Rolls(new DiceSettings(), map, 3000).SelectMany(roll => roll.Bosses).Distinct().Order());

    public static TheoryData<string> AllMaps => [.. RaidDice.Maps];

    [Fact]
    public void Heimatboss_ist_haeufiger()
    {
        var bosses = Rolls(new DiceSettings { Bosses = [0, 100, 0, 0, 0] }, "woods").GroupBy(roll => roll.Bosses[0]).ToDictionary(group => group.Key, group => group.Count());
        Assert.InRange(bosses["bossKojaniy"] / (double)bosses["bossKilla"], 2.6, 3.4);
    }

    [Fact]
    public void Ungueltige_Einstellungen_fallen_auf_die_Vorgabe()
    {
        var clean = DiceSettings.Clean(new DiceSettings { Pmcs = [], Scavs = null!, Bosses = [0, 0, 0, 0, 0], Groups = [500, -3], HomeBoss = 0, MaxBots = 999 });
        var standard = new DiceSettings();
        Assert.Equal((standard.Pmcs, standard.Scavs, standard.Bosses), (clean.Pmcs, clean.Scavs, clean.Bosses), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3));
        Assert.Equal([100, 0, 0, 0], clean.Groups);
        Assert.Equal((1, 80), (clean.HomeBoss, clean.MaxBots));
        Assert.True(RoundLogic.Configure(new RoundState(), new RoundSettings { Dice = null! }).Settings.Dice.Enabled);
    }

    [Fact]
    public void Scavs_fuellen_nur_bis_zur_Obergrenze_auf()
    {
        Assert.Equal(15, RaidDice.BotLimit(30, 0.5, 12, 45));
        Assert.Equal(20, RaidDice.BotLimit(30, 2, 25, 45));
        Assert.Equal(5, RaidDice.BotLimit(30, 1, 60, 45));
    }

    [Fact]
    public void Trupps_aus_ABPS_behalten_Zeiten_und_Gesamtzahl()
    {
        var random = new Random(5);
        // Neun PMCs zu Beginn, danach vier Wellen
        List<(double Time, int Size)> source = [.. Enumerable.Repeat((1.5, 1), 7), (1.5, 2), (500, 2), (860, 1), (1220, 2), (1580, 1)];
        var total = source.Sum(squad => squad.Size);
        foreach (var sizes in new List<int>?[] { null, [1, 2, 2, 3, 4] })
        {
            foreach (var factor in new[] { 0.35, 1, 2.4 })
            {
                var draws = Enumerable.Range(0, 2000).Select(_ => SquadPlan.Draw(source, factor, sizes, 2400, random)).ToList();
                Assert.Equal(total * factor, draws.Average(squads => squads.Sum(squad => squad.Size)), 0.2);
                Assert.All(draws.SelectMany(squads => squads), squad => Assert.True(squad.Size > 0 && (squad.Extra ? squad.Time is >= 120 and <= 1320 : squad.Time == source[squad.Source].Time)));
                Assert.Contains(draws, squads => squads.Exists(squad => squad.Time > 400));
            }
            Assert.Contains(SquadPlan.Draw(source, 2.4, sizes, 2400, random), squad => squad.Extra);
        }
        Assert.Empty(SquadPlan.Draw([], 2, null, 2400, random));
    }

    [Fact]
    public void Obergrenze_mit_ABPS_zaehlt_nur_gleichzeitige_Bots()
    {
        Assert.Equal(11, SquadPlan.Peak([(1.5, 5), (500, 3), (1000, 4), (3000, 2)], 3));
        Assert.Equal(3, SquadPlan.Peak([], 3));
        Assert.Equal(20, SquadPlan.BotLimit(23, 9, 1, 12, 45));
        Assert.Equal(11, SquadPlan.BotLimit(23, 9, 0.35, 12, 45));
        Assert.Equal(45, SquadPlan.BotLimit(23, 9, 2.4, 30, 45));
    }

    [Fact]
    public void Runden_und_Begleiter()
    {
        var random = new Random(3);
        Assert.Equal(1.3, Enumerable.Range(0, 20000).Average(_ => RaidDice.Round(1.3, random)), 0.02);
        Assert.Equal(["2", "3", "4"], Enumerable.Range(0, 200).Select(_ => RaidDice.PickEscort("2,3,4,4", random)).Distinct().Order());
        Assert.Equal("0", RaidDice.PickEscort(null, random));
    }
}
