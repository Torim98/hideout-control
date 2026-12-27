using System.Reflection;
using Hideout.Shared;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators;
using SPTarkov.Server.Core.Helpers.Commerce;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Eft.Trade;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace Hideout.ServerMod;

/// <summary>
/// Würfelt bei jeder Lieferung Vorrat und Preise der Händler, gemeinsam für alle Spieler. SPT selbst füllt nie wieder auf und merkt sich nichts,
/// deshalb hält der Dienst die Originale im Speicher und den aktuellen Stand in data/traders.json. Ein Neustart ändert so weder Regale noch Preise.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class TraderDiceService(RoundService rounds, TradersTable traders, TemplateTable templates, TraderConfig config, TraderPurchasePersisterService purchases, Storage storage)
{
    private sealed record Saved(TraderDiceSettings Settings, Dictionary<string, TraderShelf> Traders);
    private sealed record Original(TraderOffer Offer, double? Stock, bool? Unlimited, List<double?> Prices);

    private static readonly HashSet<MongoId> BasicMedicine = ["544fb25a4bdc2dfb738b4567", "5755356824597772cb798962", "544fb3364bdc2d34748b456a"];

    private readonly Lock _gate = new();
    private Dictionary<MongoId, Dictionary<MongoId, Original>>? _originals;
    private List<UpdateTime>? _times;
    private Saved? _state;
    private string StatePath => Path.Combine(storage.Data, "traders.json");

    /// <summary>Bevor SPT die Händler lädt: Es braucht die Wechselzeit schon dort.</summary>
    public void Prepare()
    {
        lock (_gate) SetTimes(TraderDiceSettings.Clean(rounds.State.Settings.Traders));
    }

    /// <summary>Nachdem SPT die Händler geladen hat. SVM und der Preisfaktor von SPT stecken dann schon in den Originalen.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _originals ??= Remember();
            _state = storage.Read<Saved>(StatePath);
            Fill(true);
        }
    }

    public void Apply()
    {
        lock (_gate) if (_originals is not null) Fill(false);
    }

    private void Fill(bool starting)
    {
        var settings = TraderDiceSettings.Clean(rounds.State.Settings.Traders);
        SetTimes(settings);
        // Der gespeicherte Stand gilt nur für die Einstellungen, mit denen er gewürfelt wurde
        var fresh = _state?.Settings != settings;
        if (!fresh && !starting) return;
        if (fresh) _state = new Saved(settings, []);
        foreach (var id in _originals!.Keys)
        {
            if (!settings.Enabled) { if (!starting) Restore(id); }
            else if (_state!.Traders.TryGetValue(id.ToString(), out var shelf)) Show(id, Complete(id, shelf));
            else
            {
                Show(id, Deliver(id));
                purchases.ResetTraderPurchasesStoredInProfile(id);
            }
        }
        storage.Write(StatePath, _state!);
    }

    public void Restock(MongoId id)
    {
        lock (_gate)
        {
            if (_state is not { Settings.Enabled: true } || _originals?.ContainsKey(id) != true) return;
            Show(id, Deliver(id));
            storage.Write(StatePath, _state);
        }
    }

    /// <summary>Was von einem Angebot noch da ist, null wenn der Vorrat nicht gewürfelt ist.</summary>
    public int? Left(MongoId id, MongoId offer)
    {
        lock (_gate) return _state is { Settings.Enabled: true } && _originals?.GetValueOrDefault(id)?.ContainsKey(offer) == true ? (int)(Roots(id).FirstOrDefault(item => item.Id == offer)?.Upd?.StackObjectsCount ?? 0) : null;
    }

    /// <summary>Hält den Vorrat nach einem Kauf fest. SPT speichert beim Beenden nicht von selbst.</summary>
    public void Sold(MongoId id)
    {
        lock (_gate)
        {
            if (_state is not { Settings.Enabled: true } || !_state.Traders.TryGetValue(id.ToString(), out var shelf)) return;
            var changed = false;
            foreach (var item in Roots(id))
            {
                var (key, left) = (item.Id.ToString(), (int)(item.Upd?.StackObjectsCount ?? 0));
                if (!shelf.Stock.TryGetValue(key, out var known) || known == left) continue;
                shelf.Stock[key] = left;
                changed = true;
            }
            if (changed) storage.Write(StatePath, _state);
        }
    }

    private IEnumerable<Item> Roots(MongoId id) => traders[id].Assort.Items.Where(item => item.SlotId == "hideout");

    private IEnumerable<MongoId> Merchants => traders.Where(entry => entry.Key != Traders.FENCE && !Traders.NoAssortRefresh.Contains(entry.Key) && entry.Value.Assort?.Items is { Count: > 0 }).Select(entry => entry.Key);

    private void SetTimes(TraderDiceSettings settings)
    {
        _times ??= config.UpdateTime;
        var ours = settings.Enabled ? Merchants.ToDictionary(id => id, _ => (Min: settings.MinutesMin * 60, Max: settings.MinutesMax * 60)) : [];
        // Bei Fence ist das nur die angezeigte Zeit, sie muss zu seiner echten passen
        if (rounds.State.Settings.WeakFence) ours[Traders.FENCE] = (WeakFence.RefreshSeconds, WeakFence.RefreshSeconds);
        config.UpdateTime = [.. _times.Where(time => !ours.ContainsKey(time.TraderId)), .. ours.Select(entry => new UpdateTime { TraderId = entry.Key, Seconds = new MinMax<int>(entry.Value.Min, entry.Value.Max) })];
    }

    private Dictionary<MongoId, Dictionary<MongoId, Original>> Remember()
    {
        var all = Merchants.SelectMany(id => Roots(id).Select(item => (Trader: id, Item: item, Template: templates.Items.GetValueOrDefault(item.Template), Level: traders[id].Assort.LoyalLevelItems.GetValueOrDefault(item.Id, 1))))
            // Wer Dollar oder Euro verkauft, behält Menge und Kurs
            .Where(offer => offer.Template is not null && offer.Template.Parent != BaseClasses.MONEY).ToList();
        var quests = Merchants.SelectMany(id => traders[id].QuestAssort?.Values.SelectMany(list => list.Keys) ?? []).ToHashSet();
        var simplest = all.Where(offer => offer.Template!.Parent == BaseClasses.AMMO && !quests.Contains(offer.Item.Id)).GroupBy(offer => offer.Template!.Properties?.Caliber)
            .Select(group => group.OrderBy(offer => offer.Level).ThenBy(offer => offer.Template!.Properties?.PenetrationPower ?? 0).First().Item.Id).ToHashSet();
        return all.GroupBy(offer => offer.Trader).ToDictionary(group => group.Key, group => group.ToDictionary(offer => offer.Item.Id, offer =>
        {
            var (item, template) = (offer.Item, offer.Template!);
            var scheme = traders[offer.Trader].Assort.BarterScheme.GetValueOrDefault(item.Id)?.FirstOrDefault() ?? [];
            var basic = quests.Contains(item.Id) || simplest.Contains(item.Id) || BasicMedicine.Contains(item.Template) || template.Parent == BaseClasses.MAGAZINE && offer.Level == 1;
            var money = scheme.Count > 0 && scheme.TrueForAll(part => Money.GetMoneyTpls().Contains(part.Template));
            return new Original(new TraderOffer(item.Id.ToString(), item.Upd?.BuyRestrictionMax, (int)Math.Min(item.Upd?.StackObjectsCount ?? 1, int.MaxValue), Penetration(template), money, basic),
                item.Upd?.StackObjectsCount, item.Upd?.UnlimitedCount, scheme.Select(part => part.Count).ToList());
        }));
    }

    private int? Penetration(TemplateItem template)
    {
        if (template.Parent == BaseClasses.AMMO) return (int)(template.Properties?.PenetrationPower ?? 0);
        if (template.Parent != BaseClasses.AMMO_BOX) return null;
        var round = template.Properties?.StackSlots?.FirstOrDefault()?.Properties?.Filters?.FirstOrDefault()?.Filter?.FirstOrDefault();
        return round is { } id && templates.Items.TryGetValue(id, out var ammo) ? (int)(ammo.Properties?.PenetrationPower ?? 0) : null;
    }

    private TraderShelf Deliver(MongoId id)
    {
        var settings = _state!.Settings;
        var next = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Random.Shared.Next(settings.MinutesMin * 60, settings.MinutesMax * 60 + 1);
        return _state.Traders[id.ToString()] = TraderDice.Fill(settings, _originals![id].Values.Select(original => original.Offer).ToList(), next, Random.Shared);
    }

    /// <summary>Angebote, die eine Mod seit dem letzten Start neu mitbringt, kommen zur laufenden Lieferung dazu.</summary>
    private TraderShelf Complete(MongoId id, TraderShelf shelf)
    {
        var added = TraderDice.Fill(_state!.Settings, _originals![id].Values.Select(original => original.Offer).ToList(), shelf.Next, Random.Shared);
        foreach (var (offer, stock) in added.Stock) shelf.Stock.TryAdd(offer, stock);
        foreach (var (offer, price) in added.Prices) shelf.Prices.TryAdd(offer, price);
        return shelf;
    }

    private void Show(MongoId id, TraderShelf shelf)
    {
        Write(id, (item, original) =>
        {
            (item.Upd ??= new Upd()).StackObjectsCount = shelf.Stock[original.Offer.Id];
            item.Upd.UnlimitedCount = false;
            return shelf.Prices.GetValueOrDefault(original.Offer.Id, 1);
        });
        traders[id].Base.NextResupply = (int)shelf.Next;
    }

    private void Restore(MongoId id) => Write(id, (item, original) =>
    {
        if (item.Upd is { } upd) (upd.StackObjectsCount, upd.UnlimitedCount) = (original.Stock, original.Unlimited);
        return 1;
    });

    /// <summary>Ändert nur Werte, nie Listen oder Kennungen: Quest-Freischaltungen und Kaufzähler hängen daran, und Spieler lesen gleichzeitig mit.</summary>
    private void Write(MongoId id, Func<Item, Original, double> change)
    {
        foreach (var item in Roots(id))
        {
            if (!_originals![id].TryGetValue(item.Id, out var original)) continue;
            var factor = change(item, original);
            if (!original.Offer.ForMoney || traders[id].Assort.BarterScheme.GetValueOrDefault(item.Id)?.FirstOrDefault() is not { } scheme) continue;
            foreach (var (part, price) in scheme.Zip(original.Prices)) part.Count = price is { } known && factor != 1 ? TraderDice.Price(known, factor) : price;
        }
        // Der Flohmarkt zeigt dieselben Angebote
        traders[id].Base.RefreshTraderRagfairOffers = true;
    }
}

/// <summary>
/// Macht Fence kleiner, schlechter und teurer. Er bekommt dafür eine eigene Fassung seiner Einstellungen, die Originale samt SVM bleiben unberührt.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class FenceTweaks(RoundService rounds, TradersTable traders, TraderConfig config, FenceBaseAssortGenerator generator, FenceService fence)
{
    private readonly Lock _gate = new();
    private FenceConfig? _original;
    private (bool Weak, int Draw)? _applied;

    /// <summary>Vor dem Laden genügen die Einstellungen, danach baut SPT das Sortiment selbst damit auf.</summary>
    public void Prepare() => Apply(false);
    public void Apply() => Apply(true);

    private void Apply(bool loaded)
    {
        lock (_gate)
        {
            var wanted = (Weak: rounds.State.Settings.WeakFence, TraderDiceSettings.Clean(rounds.State.Settings.Traders).Draw);
            if (wanted == _applied || loaded && _applied is null) return;
            var rebuild = loaded && wanted.Weak != _applied?.Weak;
            _original ??= config.Fence;
            config.Fence = wanted.Weak ? Weaken(_original) : _original;
            _applied = wanted;
            if (rebuild)
            {
                // Der Preisfaktor steckt schon im Grundsortiment, und SPT hängt beim Aufbauen nur an
                var assort = traders[Traders.FENCE].Assort;
                (assort.Items, assort.BarterScheme, assort.LoyalLevelItems) = ([], [], []);
                generator.GenerateFenceBaseAssorts();
            }
            if (loaded) fence.GenerateFenceAssorts();
        }
    }

    private static FenceConfig Weaken(FenceConfig original) => original with
    {
        AssortSize = WeakFence.Items, WeaponPresetMinMax = new(0, WeakFence.Weapons), EquipmentPresetMinMax = new(0, WeakFence.Armor),
        ItemPriceMult = WeakFence.Price, PresetPriceMult = WeakFence.Price, PartialRefreshTimeSeconds = WeakFence.RefreshSeconds, RegenerateAssortsOnRefresh = false,
        WeaponDurabilityPercentMinMax = Worse(original.WeaponDurabilityPercentMinMax), ArmorMaxDurabilityPercentMinMax = Worse(original.ArmorMaxDurabilityPercentMinMax),
        DiscountOptions = original.DiscountOptions with
        {
            AssortSize = WeakFence.DiscountItems, WeaponPresetMinMax = new(0, WeakFence.DiscountWeapons), EquipmentPresetMinMax = new(0, WeakFence.DiscountArmor),
            // Einzelteile tragen den Aufschlag schon in sich, fertige Waffen noch nicht
            PresetPriceMult = WeakFence.Price * original.DiscountOptions.ItemPriceMult,
        },
    };

    private static ItemDurabilityCurrentMax Worse(ItemDurabilityCurrentMax original) => original with { Current = new(WeakFence.Condition, Math.Max(WeakFence.Condition, original.Current.Max)) };

    /// <summary>Was von einem Angebot noch da ist, null wenn es keins mehr ist oder Fence original bleibt.</summary>
    public int? Left(MongoId offer) => _applied is not { Weak: true } ? null
        : (int?)new[] { fence.GetMainFenceAssort(), fence.GetDiscountFenceAssort() }.SelectMany(assort => assort?.Items ?? []).FirstOrDefault(item => item.Id == offer)?.Upd?.StackObjectsCount;
}

/// <summary>Kurz bevor SPT die Händler lädt, also nach SVM (100010 und 101000).</summary>
[Injectable(TypePriority = OnLoadOrder.TraderCallbacks - 100)]
public sealed class TraderPrepare(TraderDiceService dice, FenceTweaks fence, TraderRestockPatch restock, TraderPurchasePatch purchase) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        restock.Enable();
        purchase.Enable();
        dice.Prepare();
        fence.Prepare();
        return Task.CompletedTask;
    }
}

/// <summary>Zwischen Händlern und Flohmarkt, damit der gleich die richtigen Angebote zeigt.</summary>
[Injectable(TypePriority = OnLoadOrder.TraderCallbacks + 100)]
public sealed class TraderStart(TraderDiceService dice, ISptLogger<TraderStart> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try { dice.Start(); }
        catch (Exception ex) { logger.Error($"[Hideout] Händler nicht gewürfelt, es gelten die Originale: {ex.Message}", ex); }
        return Task.CompletedTask;
    }
}

/// <summary>Läuft nach SPT und nach dem Eingriff von SVM, der an derselben Stelle Bestände würfelt.</summary>
[Injectable(InjectionType.Singleton)]
public sealed class TraderRestockPatch : AbstractPatch
{
    private static TraderDiceService _dice = null!;
    private static ISptLogger<TraderRestockPatch> _logger = null!;

    public TraderRestockPatch(TraderDiceService dice, ISptLogger<TraderRestockPatch> logger) => (_dice, _logger) = (dice, logger);

    protected override MethodBase GetTargetMethod() => typeof(TraderAssortHelper).GetMethod(nameof(TraderAssortHelper.ResetExpiredTrader))!;

    [PatchPostfix]
    public static void Postfix(Trader trader)
    {
        try { _dice.Restock(trader.Base.Id); }
        catch (Exception ex) { _logger.Error($"[Hideout] Händler nicht neu beliefert: {ex.Message}", ex); }
    }
}

/// <summary>
/// Lehnt zu große Käufe ab, bevor etwas geschieht. SPT merkt es sonst erst mittendrin: Die ersten Teile liegen dann schon im Lager, bezahlt wird nichts.
/// Mit gemeinsamem Vorrat genügt dafür ein Mitspieler, der schneller war. Die Sperre lässt Prüfung und Kauf nicht auseinanderfallen.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class TraderPurchasePatch : AbstractPatch
{
    private static readonly Lock Till = new();
    private static TraderDiceService _dice = null!;
    private static FenceTweaks _fence = null!;
    private static HttpResponseUtil _responses = null!;
    private static ISptLogger<TraderPurchasePatch> _logger = null!;

    public TraderPurchasePatch(TraderDiceService dice, FenceTweaks fence, HttpResponseUtil responses, ISptLogger<TraderPurchasePatch> logger) => (_dice, _fence, _responses, _logger) = (dice, fence, responses, logger);

    protected override MethodBase GetTargetMethod() => typeof(TradeHelper).GetMethod(nameof(TradeHelper.BuyItem))!;

    [PatchPrefix]
    public static bool Prefix(ProcessBuyTradeRequestData buyRequestData, ItemEventRouterResponse output, out bool __state)
    {
        Till.Enter();
        __state = true;
        var stock = buyRequestData.TransactionId == Traders.FENCE ? _fence.Left(buyRequestData.ItemId) : _dice.Left(buyRequestData.TransactionId, buyRequestData.ItemId);
        if (stock is not { } left || buyRequestData.Count <= left) return true;
        _responses.AppendErrorToOutput(output, left == 0 ? "Ausverkauft" : $"Davon sind nur noch {left} da", BackendErrorCodes.OfferOutOfStock);
        return false;
    }

    [PatchFinalizer]
    public static void Finalizer(ProcessBuyTradeRequestData buyRequestData, bool __state)
    {
        if (!__state) return;
        try { _dice.Sold(buyRequestData.TransactionId); }
        catch (Exception ex) { _logger.Error($"[Hideout] Händlervorrat nicht gespeichert: {ex.Message}", ex); }
        finally { Till.Exit(); }
    }
}
