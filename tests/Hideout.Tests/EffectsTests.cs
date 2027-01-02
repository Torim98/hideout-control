using System.Text.Json.Nodes;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.Tests;

public class EffectsTests
{
    private static readonly JsonNode Svm = JsonNode.Parse("""
        { "Bots": { "EnableBots": true }, "Hideout": { "EnableHideout": true, "EnableStash": true }, "PMC": { "EnablePMC": true },
          "Raids": { "EnableRaids": true, "RaidEvents": { "BossesOnReserve": true, "KillaFactory": false } } }
        """)!;

    private static EffectReport Build(RoundSettings settings, JsonNode? svm, bool apbs = true, params int[] mods) =>
        Effects.Build(settings, svm, "Hideout", mods.Select(id => new InstalledMod { ForgeId = id }).ToList(), [], apbs, null);

    [Fact]
    public void Wuerfel_Stash_und_APBS_ueberstimmen_SVM()
    {
        var report = Build(new RoundSettings(), Svm);
        Assert.Equal(["Boss-Chancen je Karte", "Alle Bosse auf Reserve"], report["bosses"]!.Overruled.Select(entry => entry.What));
        Assert.Equal((EffectState.Overrules, EffectState.Overrules, EffectState.Overrules), (report["bosses"]!.State, report["stash"]!.State, report["levels"]!.State));
        Assert.Equal(EffectState.Together, report["groups"]!.State);
        Assert.Contains("128 Zeilen", report["stash"]!.Detail);
        foreach (var id in new[] { "Bots/AIChance/Reshala", "Raids/RaidEvents/BossesOnReserve", "Hideout/Stash/StashLvl1", "PMC/LevelUpMargin" }) Assert.Contains(id, report.SvmRows.Keys);
        Assert.DoesNotContain("Bots/AIChance/Rogue", report.SvmRows.Keys);
    }

    [Fact]
    public void Ohne_Eingriff_von_Hideout_Control_gilt_SVM()
    {
        var report = Build(new RoundSettings { Dice = new DiceSettings { Enabled = false }, Conditions = new ConditionSettings { Airdrops = false, Weather = false }, Traders = new TraderDiceSettings { Enabled = false }, WeakFence = false, CustomStash = false }, Svm, apbs: false);
        Assert.All(new[] { "bosses", "stash", "levels", "groups" }, key => Assert.StartsWith("SVM", report[key]!.Winner));
        Assert.Empty(report.SvmRows);
        Assert.All(report.Effects, effect => Assert.Empty(effect.Overruled));
    }

    [Fact]
    public void Ausgeschaltete_SVM_Bereiche_gelten_nicht_als_ueberstimmt()
    {
        var off = JsonNode.Parse("""{ "Bots": { "EnableBots": false }, "Raids": { "EnableRaids": false, "RaidEvents": { "BossesOnReserve": true } }, "Hideout": { "EnableHideout": false, "EnableStash": true } }""");
        Assert.All(Build(new RoundSettings(), off).Effects, effect => Assert.Empty(effect.Overruled));
        Assert.Null(Build(new RoundSettings(), null)["svm"]);
    }

    [Fact]
    public void Mit_ABPS_arbeitet_der_Wuerfel_zusammen()
    {
        EffectReport With(bool dice, bool? waves) => Effects.Build(new RoundSettings { Dice = new DiceSettings { Enabled = dice } }, null, null, [new InstalledMod { ForgeId = 2097 }], [], true, null, waves);
        Assert.Equal((EffectState.Fine, EffectState.Together, EffectState.Together), (With(true, true)["bosses"]!.State, With(true, true)["pmcs"]!.State, With(true, true)["scavs"]!.State));
        Assert.Null(With(true, true)["pmcs"]!.Note);
        Assert.Equal((EffectState.Overrules, EffectState.Fine), (With(true, true)["skills"]!.State, With(false, true)["skills"]!.State));
        Assert.Contains("PMC-Wellen", With(true, false)["pmcs"]!.Note);
        Assert.Equal(("Hideout Control", "ABPS"), (With(true, true)["squads"]!.Winner, With(false, true)["squads"]!.Winner));

        using var temp = new TempFolder();
        var mod = Path.Combine(temp.Path, "acidphantasm-botplacementsystem");
        Assert.Null(Effects.AbpsWaves([temp.Path]));
        Assert.False(Effects.AbpsWaves([mod]));
        temp.File("acidphantasm-botplacementsystem/config.json", $$"""{ "PmcConfig": { "WavesByMap": { {{string.Join(',', RaidDice.Maps.Select(map => $"\"{map}\": {{ \"Enable\": true }}"))}} } } }""");
        Assert.True(Effects.AbpsWaves([mod]));
    }

    [Theory, InlineData(644)]
    public void Zwei_Spawnsysteme_sind_ein_Konflikt(int mod)
    {
        Assert.Equal(EffectState.Conflict, Build(new RoundSettings(), null, true, mod)["bosses"]!.State);
        Assert.Equal(EffectState.Fine, Build(new RoundSettings { Dice = new DiceSettings { Enabled = false } }, null, true, mod)["bosses"]!.State);
    }

    [Fact]
    public void Haendler_bauen_auf_SVM_auf_und_ueberstimmen_nur_die_Bestaende()
    {
        static JsonNode With(string random, string offers) => JsonNode.Parse($$"""{ "Traders": { "EnableTraders": true, "RandomizeAssort": {{random}}, "CurrencyOffers": {{offers}}, "BarterOffers": 1 } }""")!;
        var report = Build(new RoundSettings(), With("true", "0.5"));
        Assert.Equal((EffectState.Overrules, 2, EffectState.Together), (report["stock"]!.State, report["stock"]!.Overruled.Count, report["prices"]!.State));
        Assert.Contains("Traders/RandomizeAssort", report.SvmRows.Keys);
        Assert.Empty(Build(new RoundSettings(), With("false", "1.0"))["stock"]!.Overruled);
        var off = Build(new RoundSettings { Traders = new TraderDiceSettings { Enabled = false } }, With("true", "1"));
        Assert.StartsWith("SVM", off["stock"]!.Winner);
        Assert.DoesNotContain("Traders/RandomizeAssort", off.SvmRows.Keys);
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true)]
    public void Fence_ueberstimmt_SVM_nur_wenn_beide_an_sind(bool weak, bool svm)
    {
        var values = JsonNode.Parse($$"""{ "Traders": { "EnableTraders": true, "Fence": { "EnableFence": {{(svm ? "true" : "false")}} } } }""");
        var report = Build(new RoundSettings { WeakFence = weak }, values);
        Assert.Equal(weak && svm ? EffectState.Overrules : EffectState.Fine, report["fence"]!.State);
        Assert.StartsWith(weak ? "Hideout" : "SVM", report["fence"]!.Winner);
        Assert.Equal(weak, report.SvmRows.ContainsKey("Traders/Fence/AmountOnSale"));
        Assert.DoesNotContain("Traders/Fence/GunDurability_Max", report.SvmRows.Keys);
    }

    [Theory, InlineData(3248), InlineData(416)]
    public void Fremde_Haendler_Mods_sind_ein_Konflikt(int mod)
    {
        Assert.Equal(EffectState.Conflict, Build(new RoundSettings(), null, true, mod)["stock"]!.State);
        Assert.Equal(EffectState.Fine, Build(new RoundSettings { Traders = new TraderDiceSettings { Enabled = false } }, null, true, mod)["stock"]!.State);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Airdrops_laufen_auch_ohne_Gegner_Wuerfel_und_ueberstimmen_SVM(bool enemies)
    {
        var svm = JsonNode.Parse("""{ "Loot": { "EnableLoot": true, "EnableAirdrops": true } }""");
        var settings = new RoundSettings { Dice = new DiceSettings { Enabled = enemies } };
        Assert.Equal(EffectState.Overrules, Build(settings, svm)["airdrops"]!.State);
        Assert.Contains("Loot/Airdrops/Woods_air", Build(settings, svm).SvmRows.Keys);
        var off = Build(settings with { Conditions = new ConditionSettings { Airdrops = false } }, svm);
        Assert.StartsWith("SVM", off["airdrops"]!.Winner);
        Assert.DoesNotContain("Loot/Airdrops/Woods_air", off.SvmRows.Keys);
    }

    [Fact]
    public void Forecaster_ist_beim_Wetter_ein_Konflikt()
    {
        Assert.Equal(EffectState.Conflict, Build(new RoundSettings(), null, true, 3241)["weather"]!.State);
        Assert.Equal(EffectState.Fine, Build(new RoundSettings { Conditions = new ConditionSettings { Weather = false } }, null, true, 3241)["weather"]!.State);
        Assert.Equal(EffectState.Together, Build(new RoundSettings(), JsonNode.Parse("""{ "Raids": { "EnableRaids": true, "ForceSeason": true } }"""))["weather"]!.State);
    }

    [Theory, InlineData(true, 7, "Raid-Würfel", EffectState.Fine), InlineData(true, 3, "SVM und", EffectState.Together), InlineData(false, 3, "SVM (", EffectState.Fine), InlineData(false, 7, "Original", EffectState.Fine)]
    public void Uhrzeit_springt_und_SVM_bestimmt_das_Tempo(bool random, int pace, string winner, EffectState state)
    {
        var time = Build(new RoundSettings { Conditions = new ConditionSettings { Time = random } }, JsonNode.Parse($$"""{ "Raids": { "EnableRaids": true, "Timeacceleration": {{pace}} } }"""))["time"]!;
        Assert.StartsWith(winner, time.Winner);
        Assert.Equal(state, time.State);
    }

    [Fact]
    public void Ereignisse_nennen_nur_was_an_ist()
    {
        EffectReport With(int exits, int looted, int blackout = 0, int artillery = 0, int zombies = 0) => Build(new RoundSettings { Conditions = new ConditionSettings { ClosedExits = exits, Looted = looted, Blackout = blackout, Artillery = artillery, Zombies = zombies } }, null);
        Assert.Contains("6 % ein oder zwei gesperrte Ausgänge, 4 % eine geplünderte Karte", With(6, 4)["events"]!.Detail);
        Assert.DoesNotContain("Ausgänge", With(0, 4)["events"]!.Detail);
        Assert.StartsWith("Original", With(0, 0)["events"]!.Winner);
        Assert.Null(With(0, 4)["events"]!.Note);
        Assert.Contains("4 % Zombies", With(0, 0, zombies: 4)["events"]!.Detail);
        Assert.Contains("15 % Ausbruch", With(0, 0, zombies: 4)["events"]!.Note);
        Assert.Contains("5 % ein Stromausfall", With(0, 0, 5)["events"]!.Detail);
        Assert.Contains("Client-Mod", With(0, 0, 5)["events"]!.Note);
        Assert.Contains("3 % Artilleriebeschuss", With(0, 0, 0, 3)["events"]!.Detail);
        Assert.Contains("nur auf Customs", With(0, 0, 0, 3)["events"]!.Note);
    }

    [Fact]
    public void Stash_waechst_je_Level_bis_zur_Grenze()
    {
        var settings = new RoundSettings();
        Assert.Equal([0, 2, 88, 88], new[] { 1, 2, 45, 70 }.Select(level => StashGrowth.Rows(settings, level)));
        Assert.Equal(128, StashGrowth.Largest(settings));
        Assert.Equal(0, StashGrowth.Rows(settings with { CustomStash = false }, 40));
        Assert.Equal((10, 2), RoundLogic.Configure(new RoundState(), settings with { StashRowsPerLevel = 99, StashMaxLevel = 0 }).Settings is var clean ? (clean.StashRowsPerLevel, clean.StashMaxLevel) : default);
    }
}
