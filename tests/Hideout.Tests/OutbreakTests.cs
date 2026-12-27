using System.Text.Json;
using Hideout.Shared;

namespace Hideout.Tests;

public class OutbreakTests
{
    private static readonly Random Random = new(23);
    private static readonly InfectedKind[] Kinds = [new("infectedAssault", "easy", 30), new("infectedAssault", "normal", 110), new("infectedAssault", "hard", 40), new("infectedPmc", "normal", 55), new("infectedPmc", "hard", 20), new("infectedCivil", "normal", 0)];
    private static readonly string[] Zones = ["A", "B", "C", "D"];

    private static List<OutbreakPlan> Plans(int raid = 2400, params string[] zones) => Enumerable.Range(0, 20000).Select(_ => Outbreak.Plan(new ConditionSettings().ZombieShares, raid, Kinds, zones, Random)).ToList();

    [Fact]
    public void Stufen_treffen_ihre_Anteile_und_niemand_schiesst()
    {
        var plans = Plans(2400, Zones);
        foreach (var (stage, share) in new[] { (OutbreakStage.Traces, 0.5), (OutbreakStage.Nest, 0.35), (OutbreakStage.Outbreak, 0.15) }) Assert.Equal(share, plans.Count(plan => plan.Stage == stage) / 20000.0, 0.015);
        Assert.All(plans.SelectMany(plan => plan.Groups), group => Assert.True(Outbreak.IsInfected(group.Role) && group.Difficulty is "easy" or "normal" && group.Role != "infectedCivil" && group.Size is >= 1 and <= 4));
    }

    [Fact]
    public void Spuren_bringen_keine_Horde_und_ein_Herd_bleibt_an_einem_Ort()
    {
        var plans = Plans(2400, Zones);
        // Die größte Horde, die Tarkov auf einer Karte zulässt, hat 18 Zombies
        Assert.All(plans.Where(plan => plan.Stage == OutbreakStage.Traces), plan => Assert.True(plan.Infection is > 0 && plan.Infection * 18 / 100 == 0 && plan.Groups.Sum(group => group.Size) <= 6 && plan.Groups.All(group => group.Role != Outbreak.Screamer && group.Time <= 960)));
        Assert.All(plans.Where(plan => plan.Stage == OutbreakStage.Nest), plan =>
        {
            Assert.Single(plan.Groups.Select(group => group.Zone).Distinct());
            Assert.Equal(2, plan.Groups.Count(group => group.Role == Outbreak.Screamer));
            Assert.Equal((100, 1, 0, 0), (plan.Infection, plan.Crowds, plan.Silence, plan.Blackout));
        });
        Assert.Equal(Zones.Length, plans.Where(plan => plan.Stage == OutbreakStage.Nest).Select(plan => plan.Groups[0].Zone).Distinct().Count());
    }

    [Fact]
    public void Ein_Ausbruch_beginnt_mit_Stille()
    {
        var plans = Plans(1200, Zones).Where(plan => plan.Stage == OutbreakStage.Outbreak).ToList();
        Assert.All(plans, plan =>
        {
            Assert.InRange(plan.Silence, 180, 360);
            Assert.All(plan.Groups, group => Assert.InRange(group.Time, plan.Silence, 1200));
            Assert.Equal(3, plan.Groups.Count(group => group.Role == Outbreak.Screamer));
            Assert.True(plan.Blackout == 0 || plan.Blackout > plan.Silence);
            Assert.True(plan.Groups.Select(group => group.Zone).Distinct().Count() >= Zones.Length);
        });
        Assert.Equal(0.5, plans.Count(plan => plan.Blackout > 0) / (double)plans.Count, 0.04);
        Assert.Equal(0.1, plans.Count(plan => plan.Groups.Exists(group => group.Role == Outbreak.Tagilla)) / (double)plans.Count, 0.03);
    }

    [Fact]
    public void Ohne_Gebiete_und_ohne_Vorgaben_der_Karte_geht_es_trotzdem()
    {
        Assert.All(Enumerable.Range(0, 500).Select(_ => Outbreak.Plan([1, 1, 1], 1200, [new("infectedPmc", "hard", 5)], [], Random)), plan => Assert.All(plan.Groups, group => Assert.True(group.Zone == "" && group.Difficulty != "hard")));
    }

    [Fact]
    public void Die_Seuche_wandert_und_klingt_ab()
    {
        var trails = Plague.After([], "factory4_day", OutbreakStage.Outbreak);
        Assert.Equal([19, 12, 4, 0], [Plague.Chance(4, "factory4_night", trails, []), Plague.Chance(4, "bigmap", trails, ["factory4_day", "Shoreline"]), Plague.Chance(4, "lighthouse", trails, ["Shoreline"]), Plague.Chance(0, "factory4_day", trails, [])]);
        var chances = new List<int>();
        for (var i = 0; i < Plague.Raids; i++) { trails = Plague.After(trails, "woods", null); chances.Add(Plague.Chance(4, "factory4_day", trails, [])); }
        Assert.Equal([16, 13, 10, 7, 4], chances);
        Assert.Empty(trails);
        Assert.Empty(Plague.After([], "woods", OutbreakStage.Traces));
        Assert.Equal([new PlagueTrail("sandbox", Plague.Raids)], Plague.After([new("sandbox", 2)], "Sandbox_high", OutbreakStage.Nest));
        Assert.Equal(100, Plague.Chance(95, "woods", [new("woods", 5)], []));
    }

    [Fact]
    public void Alte_und_ungueltige_Einstellungen_fallen_auf_die_Vorgabe()
    {
        var old = JsonSerializer.Deserialize<ConditionSettings>("{}", JsonSerializerOptions.Web)!;
        Assert.Equal((4, true), (old.Zombies, old.ZombieSpread));
        Assert.Equal([50, 35, 15], ConditionSettings.Clean(new ConditionSettings { ZombieShares = [0, 0, 0] }).ZombieShares);
        Assert.Equal((0, 100), (ConditionSettings.Clean(new ConditionSettings { Zombies = -1 }).Zombies, ConditionSettings.Clean(new ConditionSettings { Zombies = 101 }).Zombies));
    }
}
