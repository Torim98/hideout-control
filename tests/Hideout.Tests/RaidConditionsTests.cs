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

    [Fact]
    public void Ungueltige_und_alte_Einstellungen_fallen_auf_die_Vorgabe()
    {
        var standard = new ConditionSettings();
        Assert.Equal(standard.AirdropShares, ConditionSettings.Clean(new ConditionSettings { AirdropShares = [0, 0] }).AirdropShares);
        Assert.Equal([0, 100, 0, 0], ConditionSettings.Clean(new ConditionSettings { AirdropShares = [-5, 900] }).AirdropShares);
        Assert.Equal(standard.AirdropShares, RoundLogic.Configure(new RoundState(), new RoundSettings { Conditions = null! }).Settings.Conditions.AirdropShares);
        Assert.True(JsonSerializer.Deserialize<RoundSettings>("""{ "ranked": true }""", JsonSerializerOptions.Web)!.Conditions.Airdrops);
    }
}
