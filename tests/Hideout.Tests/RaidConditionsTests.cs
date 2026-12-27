using System.Text.Json;
using Hideout.Shared;

namespace Hideout.Tests;

public class RaidConditionsTests
{
    private static readonly Random Random = new(11);

    [Theory, InlineData(1200), InlineData(1800), InlineData(2700)]
    public void Airdrops_treffen_die_Anteile_und_passen_in_den_Raid(int raid)
    {
        var rolls = Enumerable.Range(0, 20000).Select(_ => RaidConditions.Airdrops(new ConditionSettings(), raid, Random)).ToList();
        foreach (var (share, count) in new[] { 0.65, 0.27, 0.07, 0.01 }.Select((share, count) => (share, count))) Assert.Equal(share, rolls.Count(roll => roll.Count == count) / 20000.0, 0.015);
        Assert.All(rolls.Where(roll => roll.Count > 0), roll => Assert.True(roll.Start >= 180 && roll.Gap >= 180 && roll.Start + (roll.Count - 1) * roll.Gap <= raid * 0.7 + 1));
    }

    [Theory, InlineData(5), InlineData(35), InlineData(100)]
    public void Wetter_bleibt_glaubwuerdig_und_es_regnet_nur_aus_Wolken(int fog)
    {
        var plans = Enumerable.Range(0, 20000).Select(_ => RaidConditions.Weather(new ConditionSettings { Fog = fog }, Random)).ToList();
        double Share(Func<WeatherPlan, bool> test) => plans.Count(test) / 20000.0;
        Assert.Equal(0.5, Share(plan => plan.Start.Rain > 1), 0.02);
        Assert.Equal(0.5, Share(plan => plan.Start.Fog >= 0.005), 0.02);
        Assert.Equal(1 / 3.0, Share(plan => plan.Later is not null), 0.02);
        Assert.Contains(plans, plan => plan.Start is { Rain: 1, Fog: < 0.005, Cloud: < -0.7 });
        if (fog > 5) Assert.Contains(plans, plan => plan.Start is { Rain: 3, RainIntensity: > 0.8 } sky && sky.Fog > fog * 0.0009);
        Assert.All(plans.SelectMany(plan => new[] { plan.Start, plan.Later }).OfType<WeatherRoll>(), sky =>
        {
            Assert.InRange(sky.Cloud, sky.Rain > 1 ? RaidConditions.RainCloud : -0.9, 0.9);
            Assert.True(sky.Rain is >= 1 and <= 3 && sky.Rain > 1 == sky.RainIntensity > 0 && sky.RainIntensity <= 1);
            Assert.True(sky.Fog >= 0.001 && sky.Fog <= fog / 1000.0 && sky.Wind is >= 1 and <= 3 && sky.WindDirection is >= 1 and <= 8 && sky.Gusts is >= 0 and <= 0.87);
        });
        Assert.All(plans.Where(plan => plan.Later is not null), plan => Assert.InRange(plan.ChangeAfter, 300, 1500));
    }

    /// <summary>Ausgänge aus den Kartendaten von SPT 5.0.0: Name | Startseiten | frei (f), mit Bedingung oder unsicher (b), nie offen (z).</summary>
    private static readonly Dictionary<string, string> Exits = new()
    {
        ["bigmap"] = "crossroads|B|f;trailerpark|B|f;zb1011|C|f;rail_milbase|C|f;gasstation|C|b;auto|C,B|b;pmc_flare|C,B|f;zb1013|C,B|b;coop|C,B|b",
        ["interchange"] = "railway|SE|f;emercom|NW|f;auto|SE,NW|b;saferoom|SE,NW|b;coop|SE,NW|b;pmc_sniper|SE,NW|f",
        ["lighthouse"] = "Train|T,N|b;Alpinist|T,N|b;shared|T,N|b;Nothern|T|f;Coastal|N|f;Shorl_free|T,N|f;V-Ex|T,N|b",
        ["shoreline"] = "Tunnel|R|f;Rock|R,V|z;Pier|R,V|b;CCP|V|b;Customs|V|f;Lighthouse|R,V|f;railbridge|V|f;V-Ex|R,V|b;alp|R,V|b;coop|R,V|b",
        ["tarkovstreets"] = "E1|61,12|f;E2|23,12|f;E3|23,34|f;E4|45,34|f;E5|45,56|f;E6|61,56|z;E7_car|12,61,23,34,45,56,61|b;E8_yard|12,61,23,34,45,56,61|b;E9_sniper|12,61,23,34,45,56,61|f;coop|12,61,23,34,45,56,61|b;E7|61,56|f;E8|61,56|f",
        ["woods"] = "ZB-016|H|b;Outskirts|O|f;UN|H|f;RUAF|H|b;ZB-014|O|b;V-Ex|H,O|b;Factory|H,O|b;un-sec|H|f;wood_sniper_exit|H,O|f",
        ["sandbox"] = "Unity|e|f;V-Exit|w,e|b;Sniper_exit|w,e|f;coop|w,e|b;Nakatani|w|f",
    };

    [Fact]
    public void An_jeder_gesperrten_Startseite_bleiben_zwei_freie_Ausgaenge()
    {
        foreach (var map in RaidConditions.ClosableMaps)
        {
            var exits = Exits[map == "sandbox_high" ? "sandbox" : map].Split(';').Select(line => line.Split('|')).Select(part => new RaidExitInfo(part[0], part[1].Split(','), part[2] != "z", part[2] == "f" && !RaidConditions.NeedsFlare(part[0]))).ToList();
            var results = Enumerable.Range(0, 5000).Select(_ => RaidConditions.CloseExits(exits, Random)).ToList();
            foreach (var closed in results)
            {
                Assert.InRange(closed.Count, 0, 2);
                foreach (var entry in exits.Where(exit => closed.Contains(exit.Name)).SelectMany(exit => exit.Entries).Distinct())
                    Assert.True(exits.Count(exit => exit.Free && !closed.Contains(exit.Name) && exit.Entries.Contains(entry)) >= 2, $"{map}, Seite {entry}: {string.Join(", ", closed)}");
                Assert.DoesNotContain(closed, name => exits.Find(exit => exit.Name == name)!.Open == false);
            }
            // Interchange und Ground Zero haben je Seite nur einen wirklich freien Ausgang
            if (map is "interchange" or "sandbox" or "sandbox_high") Assert.All(results, Assert.Empty);
            else Assert.True(results.All(closed => closed.Count > 0) && results.Any(closed => closed.Count == 2) && results.SelectMany(closed => closed).Distinct().Count() > 1, map);
        }
    }

    [Fact]
    public void Ereignisse_treffen_ihre_Chance()
    {
        Assert.Equal(0.06, Enumerable.Range(0, 50000).Count(_ => RaidConditions.Happens(6, Random)) / 50000.0, 0.005);
        Assert.DoesNotContain(Enumerable.Range(0, 2000), _ => RaidConditions.Happens(0, Random) || !RaidConditions.Happens(100, Random));
        Assert.Equal((0, 100), ConditionSettings.Clean(new ConditionSettings { ClosedExits = -4, Looted = 400 }) is var clean ? (clean.ClosedExits, clean.Looted) : default);
    }

    [Fact]
    public void Stromausfall_liegt_im_Raid_oder_dauert_ihn_ganz()
    {
        const int raid = 2400;
        var rolls = Enumerable.Range(0, 20000).Select(_ => RaidConditions.Blackout(raid, Random)).ToList();
        Assert.Equal(1 / 3.0, rolls.Count(roll => roll == new RaidEvents(0, int.MaxValue)) / 20000.0, 0.02);
        Assert.All(rolls.Where(roll => roll.BlackoutStart > 0), roll =>
        {
            Assert.InRange(roll.BlackoutStart, raid * 0.1, raid * 0.6);
            Assert.InRange(roll.BlackoutEnd - roll.BlackoutStart, raid * 0.2 - 1, raid * 0.5);
        });
        Assert.DoesNotContain("woods", RaidConditions.LampMaps);
        Assert.Equal(RaidDice.Maps.Count - 1, RaidConditions.LampMaps.Count);
        Assert.Equal((0, 100, 5), (ConditionSettings.Clean(new ConditionSettings { Blackout = -1 }).Blackout, ConditionSettings.Clean(new ConditionSettings { Blackout = 101 }).Blackout, JsonSerializer.Deserialize<ConditionSettings>("{}", JsonSerializerOptions.Web)!.Blackout));
    }

    [Fact]
    public void Beschuss_beginnt_in_der_ersten_Raidhaelfte()
    {
        var rolls = Enumerable.Range(0, 5000).Select(_ => RaidConditions.Shelling(2400, Random)).ToList();
        Assert.All(rolls, start => Assert.InRange(start, 180, 960));
        Assert.True(rolls.Min() < 220 && rolls.Max() > 920);
        Assert.Equal(180, RaidConditions.Shelling(60, Random));
        Assert.Subset(RaidDice.Maps.ToHashSet(), RaidConditions.ShelledMaps.ToHashSet());
        Assert.Equal((0, 100, 3), (ConditionSettings.Clean(new ConditionSettings { Artillery = -1 }).Artillery, ConditionSettings.Clean(new ConditionSettings { Artillery = 101 }).Artillery, JsonSerializer.Deserialize<ConditionSettings>("{}", JsonSerializerOptions.Web)!.Artillery));
    }

    [Fact]
    public void Ungueltige_und_alte_Einstellungen_fallen_auf_die_Vorgabe()
    {
        var standard = new ConditionSettings();
        Assert.Equal(standard.AirdropShares, ConditionSettings.Clean(new ConditionSettings { AirdropShares = [0, 0] }).AirdropShares);
        Assert.Equal((5, 100), (ConditionSettings.Clean(new ConditionSettings { Fog = -3 }).Fog, ConditionSettings.Clean(new ConditionSettings { Fog = 999 }).Fog));
        Assert.Equal([0, 100, 0, 0], ConditionSettings.Clean(new ConditionSettings { AirdropShares = [-5, 900] }).AirdropShares);
        Assert.Equal(standard.AirdropShares, RoundLogic.Configure(new RoundState(), new RoundSettings { Conditions = null! }).Settings.Conditions.AirdropShares);
        Assert.True(JsonSerializer.Deserialize<RoundSettings>("""{ "ranked": true }""", JsonSerializerOptions.Web)!.Conditions.Airdrops);
    }
}
