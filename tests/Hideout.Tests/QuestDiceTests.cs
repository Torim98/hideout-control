using Hideout.Shared;

namespace Hideout.Tests;

public class QuestDiceTests
{
    private static readonly QuestPool Pool = new(
        [new("smg", "mit Maschinenpistolen", "with submachine guns", ["a", "b"], true), new("bolt", "mit Repetiergewehren", "with bolt-action rifles", ["c", "d"], false)],
        [new("c", "mit folgender Waffe: C", "with this weapon: C", ["c"], false)],
        [.. Enumerable.Range(1, 40).Select(i => new LootItem($"i{i}", $"Ding {i}", $"Thing {i}", i * 5000))]);
    private static readonly QuestDiceSettings All = new() { Weapon = 100, Location = 100, Special = 100, AddKills = 100, Items = 100 };
    private static QuestInfo Fight(string id, bool early = false, QuestTarget target = QuestTarget.Any) => new(id, early, false, [new("k", ObjectiveKind.Kill, 15) { Target = target }]);

    [Fact]
    public void Text_nennt_jede_Bedingung()
    {
        var random = new Random(1);
        for (var i = 0; i < 500; i++)
        {
            var change = Assert.Single(QuestDice.Roll(Fight("q"), All, Pool, random));
            Assert.Contains($"mindestens {change.Distance} m", change.De);
            Assert.Contains("zwischen 22:00 und 5:00 Uhr", change.De);
            Assert.Contains("Treffer", change.De, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(change.Target switch { QuestTarget.Scav => "Scavs", QuestTarget.Pmc => "PMCs", _ => "beliebige Gegner" }, change.De);
            Assert.NotEmpty(change.Weapons); Assert.NotEmpty(change.Maps);
            Assert.InRange(change.Count, 1, 15);
        }
    }

    [Fact]
    public void Anfaengerquests_bleiben_machbar()
    {
        var random = new Random(2);
        for (var i = 0; i < 500; i++)
        {
            var change = QuestDice.Roll(Fight("q", early: true), All, Pool, random)[0];
            Assert.Equal(["a", "b"], change.Weapons);
            Assert.True(change is { BodyPart: null, Distance: 0, Night: false } && change.Target != QuestTarget.Pmc);
            Assert.DoesNotContain("RezervBase", change.Maps);
        }
    }

    [Fact]
    public void Abgaben_behalten_ungefaehr_ihren_Wert()
    {
        var random = new Random(3);
        var goal = new QuestGoal("h", ObjectiveKind.Handover, 4) { Price = 40000, FoundInRaid = true, Partner = "f" };
        for (var i = 0; i < 500; i++)
        {
            var change = QuestDice.Roll(new("q", false, false, [goal, goal with { Id = "h2" }]), All, Pool, random);
            Assert.NotEqual(change[0].Item, change[1].Item);
            Assert.InRange(change[0].Count * Pool.Items.Single(item => item.Id == change[0].Item).Price, 0.5 * 160000, 1.8 * 160000);
            Assert.Equal(("f", true), (change[0].Partner, change[0].De.EndsWith("(im Raid gefunden)")));
        }
        // Große Mengen werden zu wenigen wertvollen Items
        for (var i = 0; i < 200; i++) Assert.InRange(QuestDice.Roll(new("q", false, false, [goal with { Count = 50, Price = 30000 }]), All, Pool, random)[0].Count, 1, 12);
        Assert.Empty(QuestDice.Roll(new("q", false, false, [goal with { Price = 0 }]), All, Pool, random));
    }

    [Fact]
    public void Nahkampfwaffen_ohne_Mindestentfernung()
    {
        var close = Pool with { Groups = [Pool.Groups[0] with { Close = true }], Single = [] };
        Assert.Equal(0, QuestDice.Roll(Fight("q"), All, close, new Random(8))[0].Distance);
    }

    [Fact]
    public void Begonnene_Quests_aendern_sich_nie()
    {
        QuestInfo[] quests = [Fight("alt"), Fight("läuft"), Fight("neu")];
        var first = QuestDice.Update(null, All, quests.Take(2), new HashSet<string> { "läuft" }, () => Pool, new Random(4));
        Assert.Empty(first.Quests["läuft"]);
        Assert.NotEmpty(first.Quests["alt"]);

        var grown = QuestDice.Update(first, All, quests, new HashSet<string>(), () => Pool, new Random(5));
        Assert.Same(first.Quests["alt"], grown.Quests["alt"]);
        Assert.NotEmpty(grown.Quests["neu"]);
        Assert.False(QuestDice.IsComplete(first, All, quests.Select(quest => quest.Id)));

        var again = QuestDice.Update(grown, All with { Draw = 2 }, quests, new HashSet<string> { "neu" }, () => Pool, new Random(6));
        Assert.Same(grown.Quests["neu"], again.Quests["neu"]);
        Assert.NotSame(grown.Quests["alt"], again.Quests["alt"]);
        Assert.True(QuestDice.IsComplete(again, All with { Draw = 2 }, quests.Select(quest => quest.Id)));
    }

    [Fact]
    public void Zusaetzliches_Kampfziel_nur_wo_es_passt()
    {
        var none = new QuestDiceSettings { AddKills = 0, Items = 0 };
        Assert.Equal(ObjectiveKind.AddedKill, Assert.Single(QuestDice.Roll(new("q", false, true, []), All, Pool, new Random(7))).Kind);
        Assert.Empty(QuestDice.Roll(new("q", false, false, []), All, Pool, new Random(7)));
        Assert.Empty(QuestDice.Roll(new("q", false, true, []), none, Pool, new Random(7)));
    }
}
