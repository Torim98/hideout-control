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
