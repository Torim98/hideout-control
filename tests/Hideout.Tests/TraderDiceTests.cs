using Hideout.Shared;

namespace Hideout.Tests;

public class TraderDiceTests
{
    private static readonly TraderDiceSettings Standard = new();
    private static TraderOffer Offer(string id = "a", int? limit = 100, int? penetration = null, bool money = true, bool basic = false) => new(id, limit, 999_999, penetration, money, basic);
    private static List<T> Many<T>(Func<Random, T> roll) { var random = new Random(1); return Enumerable.Range(0, 100_000).Select(_ => roll(random)).ToList(); }

    [Theory, InlineData(null, 0.35), InlineData(5, 0.25), InlineData(20, 0.25), InlineData(40, 0.425), InlineData(60, 0.6), InlineData(110, 0.6)]
    public void Ausverkauft_haengt_bei_Munition_am_Durchschlag(int? penetration, double share)
    {
        Assert.Equal(share, TraderDice.SoldOutChance(Standard, Offer(penetration: penetration)), 6);
        Assert.InRange(Many(random => TraderDice.Stock(Standard, Offer(penetration: penetration), random)).Count(stock => stock == 0) / 100_000.0, share - 0.01, share + 0.01);
    }

    [Fact]
    public void Menge_bleibt_in_den_Grenzen()
    {
        var stocks = Many(random => TraderDice.Stock(Standard, Offer(), random)).Where(stock => stock > 0).ToList();
        Assert.Equal((30, 150), (stocks.Min(), stocks.Max()));
        Assert.InRange(stocks.Average(), 89, 91);
        Assert.Equal([0, 1], Many(random => TraderDice.Stock(Standard, Offer(limit: 1), random)).Distinct().Order().Where(stock => stock < 2));
        Assert.Equal([0, 999_999], Many(random => TraderDice.Stock(Standard, Offer(limit: null), random)).Distinct().Order());
    }

    [Fact]
    public void Preise_schwanken_meist_wenig_und_bleiben_im_Schnitt_gleich()
    {
        var factors = Many(random => TraderDice.PriceFactor(Standard, random));
        Assert.InRange(factors.Average(), 0.998, 1.002);
        Assert.InRange(factors.Min(), 0.7, 0.71);
        Assert.InRange(factors.Max(), 1.29, 1.3);
        Assert.InRange(factors.Count(factor => Math.Abs(factor - 1) > 0.15005) / 100_000.0, 0.09, 0.11);
        Assert.All(Many(random => TraderDice.PriceFactor(Standard with { Price = 0, PriceRare = 0 }, random)).Distinct(), factor => Assert.Equal(1, factor));
    }

    [Theory, InlineData(1000, 1.1234, 1123), InlineData(0.59, 1.1, 0.65), InlineData(2, 0.7, 1.4), InlineData(0.01, 0.7, 0.01), InlineData(0, 1.3, 0)]
    public void Preise_werden_nie_null_und_nicht_krummer_als_im_Original(double original, double factor, double price) => Assert.Equal(price, TraderDice.Price(original, factor), 6);

    [Fact]
    public void Grundversorgung_ist_nur_mit_Schutz_immer_da()
    {
        var always = Standard with { SoldOut = 100, Protect = true };
        Assert.All(Many(random => TraderDice.Stock(always, Offer(basic: true), random)), stock => Assert.True(stock > 0));
        Assert.All(Many(random => TraderDice.Stock(always, Offer(), random)), stock => Assert.Equal(0, stock));
        Assert.Equal(1, TraderDice.SoldOutChance(always with { Protect = false }, Offer(basic: true)));
    }

    [Fact]
    public void Lieferung_enthaelt_jedes_Angebot_aber_nur_Preise_gegen_Geld()
    {
        var shelf = TraderDice.Fill(Standard, [Offer(), Offer("b", money: false)], 42, new Random(3));
        Assert.Equal(["a", "b"], shelf.Stock.Keys);
        Assert.Equal(["a"], shelf.Prices.Keys);
        Assert.Equal(42, shelf.Next);
    }

    [Fact]
    public void Ungueltige_Werte_werden_begradigt()
    {
        Assert.Equal(Standard, TraderDiceSettings.Clean(null));
        Assert.Equal(Standard, TraderDiceSettings.Clean(Standard));
        var clean = RoundLogic.Configure(new RoundState(), new RoundSettings { Traders = new() { SoldOut = 400, StockMin = -5, StockMax = -9, Price = 90, PriceRare = 10, MinutesMin = 0, MinutesMax = 99_999, Draw = -1 } }).Settings.Traders;
        Assert.Equal(new TraderDiceSettings { SoldOut = 100, StockMin = 1, StockMax = 1, Price = 35, PriceRare = 35, MinutesMin = 5, MinutesMax = 1440, Draw = 1 }, clean);
    }
}
