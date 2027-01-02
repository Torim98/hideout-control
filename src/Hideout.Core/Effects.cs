using System.Text.Json;
using System.Text.Json.Nodes;
using Hideout.Shared;

namespace Hideout.Core;

public enum EffectState { Fine, Overrules, Together, Conflict }

/// <summary>Eine Einstellung, die gerade nichts bewirkt.</summary>
/// <param name="Entries">Kennungen der Werte in der Einstellungsdatei der Mod.</param>
public sealed record Overruled(string Source, string What, IReadOnlyList<string> Entries);

/// <summary>Wer in einem Bereich das Sagen hat.</summary>
public sealed record Effect(string Key, string Group, string Topic, string Winner, string Detail)
{
    public EffectState State { get; init; }
    public List<Overruled> Overruled { get; init; } = [];
    public string? Note { get; init; }
}

public sealed record EffectReport(List<Effect> Effects, IReadOnlyDictionary<string, string> SvmRows, string Status, string? Pending)
{
    public Effect? this[string key] => Effects.Find(effect => effect.Key == key);
}

/// <summary>
/// Stellt fest, welche Einstellung wirklich greift, wenn mehrere Mods dasselbe ändern. Grundlage ist die Reihenfolge, in der SPT sie anwendet:
/// zuerst SVM beim Serverstart, danach Hideout Control, der Raid-Würfel zuletzt für jeden einzelnen Raid und der Händler-Würfel bei jeder Lieferung.
/// </summary>
public static class Effects
{
    private const string Own = "Hideout Control", Dice = "Raid-Würfel (Hideout Control)", Apbs = "APBS", Original = "Original von Tarkov";
    private const string Enemies = "Gegner", Conditions = "Raid", Progress = "Fortschritt", Market = "Händler", Rest = "Alles andere";

    private static readonly string[] BossChances = [.. new[] { "Kaban", "KolontayGZ", "KolontayStreets", "Reshala", "Sanitar", "Killa", "Tagilla", "TagillaNight", "TagillaInterchange", "Glukhar", "Shturman", "Trio", "TrioShoreline", "TrioLighthouse", "TrioWoods", "ForceGoons", "DisableWeeklyBoss" }.Select(name => "Bots/AIChance/" + name)];
    private static readonly (string Key, string Name, string[] More)[] BossEvents =
    [
        ("BossesOnCustoms", "Alle Bosse auf Customs", []), ("BossesOnReserve", "Alle Bosse auf Reserve", []), ("BossesOnHealthResort", "Alle Bosse im Health Resort", ["HealthResortIncludeGuards"]),
        ("KillaFactory", "Killa auf Factory", ["KillaFactoryChance"]), ("GoonsFactory", "Goons auf Factory", ["GoonsFactoryChance"]), ("GlukharLabs", "Glukhar im Labs", []),
    ];
    private static readonly string[] AirdropChances = [.. new[] { "Bigmap_air", "Shoreline_air", "Reserve_air", "Lighthouse_air", "Interchange_air", "Streets_air", "Sandbox_air", "Woods_air", "AirtimeMin", "AirtimeMax" }.Select(name => "Loot/Airdrops/" + name)];
    private static readonly (string Section, string Master, string Name)[] SvmSections =
    [
        ("Items", "EnableItems", "Gegenstände"), ("Hideout", "EnableHideout", "Versteck"), ("Traders", "EnableTraders", "Händler"), ("Services", "EnableServices", "Dienste"), ("Loot", "EnableLoot", "Beute"),
        ("Fleamarket", "EnableFleamarket", "Flohmarkt"), ("Player", "EnablePlayer", "Spieler"), ("Raids", "EnableRaids", "Raids"), ("Quests", "EnableQuests", "Quests"), ("Bots", "EnableBots", "Bots und Bosse"),
        ("CSM", "EnableCSM", "Behälter und Taschen"), ("Scav", "EnableScav", "Scav"), ("PMC", "EnablePMC", "KI-PMCs"), ("Prestige", "EnablePrestige", "Prestige"), ("Custom", "EnableCustom", "Eigene Eingriffe"),
    ];
    private static readonly (int Id, string Name, string Does)[] BotBrains =
    [
        (791, "SAIN", "Kampfverhalten"), (2706, "ORBIT", "eigene Ziele, Looten und Rückzug"), (1109, "Questing Bots", "eigene Ziele"), (812, "Looting Bots", "Looten"), (827, "Waypoints", "Wege"), (1055, "That's Lit", "Sicht bei Dunkelheit"), (3450, "That's Lit", "Sicht bei Dunkelheit"),
    ];

    public static async Task<EffectReport> Read(SptInstall install, RoundControl control)
    {
        var settings = (await control.Load()).Settings;
        var (world, old) = ((WorldReport?)null, false);
        try { world = await control.World(); } catch (HideoutException) { old = true; }
        var folder = Directory.Exists(install.ServerMods) ? Directory.GetDirectories(install.ServerMods) : [];
        var svm = folder.FirstOrDefault(Svm.IsSvm) is { } path ? Preset(path) : null;
        var mods = new ModManager(install).List().Where(mod => mod.Enabled).ToList();
        var report = Build(settings, svm?.Values, svm?.Name, mods, folder.Select(Path.GetFileName).OfType<string>().ToList(), ApbsLevels(folder), world, AbpsWaves(folder));
        var changed = world is null ? [] : new[] { svm?.Path, svm?.Loader, install.FikaConfig }.OfType<string>().Where(File.Exists).Where(file => File.GetLastWriteTimeUtc(file) > world.Started.UtcDateTime)
            .Select(file => file == install.FikaConfig ? "Fika" : "SVM").Distinct().ToList();
        return report with
        {
            Status = world is not null ? $"Der Server läuft seit {world.Started.ToLocalTime():HH:mm} Uhr. Stash-Größen sind direkt bei ihm nachgemessen." : old ? "Der Server läuft noch mit einer älteren Fassung der Hideout-Control-Mod. Bitte neu starten." : "Der Server ist aus. So gilt es ab dem nächsten Start.",
            Pending = changed.Count > 0 ? $"Seit dem Serverstart geändert: {string.Join(" und ", changed)}. Das wirkt erst nach einem Neustart des Servers." : null,
        };
    }

    private static (string Name, JsonNode Values, string Path, string Loader)? Preset(string folder)
    {
        if (new Svm(folder).Active is not { } name || Path.Combine(folder, "Presets", name + ".json") is var path && !File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path)) is { } values ? (name, values, path, Path.Combine(folder, "Loader", "loader.json")) : null; }
        catch (JsonException) { return null; }
    }

    private static bool ApbsLevels(string[] folders)
    {
        if (folders.FirstOrDefault(folder => Path.GetFileName(folder).Contains("progressivebotsystem", StringComparison.OrdinalIgnoreCase)) is not { } folder) return false;
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "config.json")), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["pmcBots"]?["enable"]?.GetValue<bool>() != false; }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { return true; }
    }

    /// <summary>Ob ABPS auf allen normalen Karten KI-PMCs nachschickt. Ab Werk tut es das nicht. Null ohne ABPS.</summary>
    internal static bool? AbpsWaves(string[] folders)
    {
        if (folders.FirstOrDefault(folder => Path.GetFileName(folder).Contains("botplacement", StringComparison.OrdinalIgnoreCase)) is not { } folder) return null;
        try
        {
            var maps = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "config.json")), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["PmcConfig"]?["WavesByMap"];
            return RaidDice.Maps.All(map => maps?[map]?["Enable"]?.GetValue<bool>() == true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { return false; }
    }

    public static EffectReport Build(RoundSettings settings, JsonNode? svm, string? preset, IReadOnlyList<InstalledMod> mods, IReadOnlyList<string> folders, bool apbs, WorldReport? world, bool? abpsWaves = null)
    {
        bool Flag(params string[] path) => path.Aggregate(svm, (node, key) => (node as JsonObject)?[key]) is JsonValue value && value.TryGetValue(out bool on) && on;
        double Number(params string[] path) => path.Aggregate(svm, (node, key) => (node as JsonObject)?[key]) is JsonValue value && double.TryParse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 1;
        bool Has(int id) => mods.Any(mod => mod.ForgeId == id);
        bool Folder(string part) => folders.Any(name => name.Contains(part, StringComparison.OrdinalIgnoreCase));
        var svmName = $"SVM (Preset „{preset}“)";
        var dice = DiceSettings.Clean(settings.Dice);
        var rows = new Dictionary<string, string>();
        void Mark(IEnumerable<string> ids, string reason) { foreach (var id in ids) rows[id] = reason; }
        var effects = new List<Effect>();

        // Bosse
        var svmChances = Flag("Bots", "EnableBots");
        var svmEvents = Flag("Raids", "EnableRaids") ? BossEvents.Where(boss => Flag("Raids", "RaidEvents", boss.Key)).ToList() : [];
        var losers = new List<Overruled>();
        if (svmChances) losers.Add(new("SVM", "Boss-Chancen je Karte", BossChances));
        losers.AddRange(svmEvents.Select(boss => new Overruled("SVM", boss.Name, ["Raids/RaidEvents/" + boss.Key])));
        var spawner = Has(2097) || Folder("botplacement") ? "ABPS" : Has(644) || Folder("SWAG") || Folder("donuts") ? "SWAG + Donuts" : null;
        // ABPS liefert Plätze und Zeiten, der Würfel die Mengen. Jede andere Spawn-Mod arbeitet gegen ihn
        var abps = spawner == "ABPS";
        var rivals = spawner is not null && !abps;
        var spawns = rivals ? EffectState.Conflict : abps ? EffectState.Together : EffectState.Fine;
        var count = abps ? $"ABPS und {Dice}" : Dice;
        if (dice.Enabled)
        {
            Mark(BossChances.Concat(BossEvents.SelectMany(boss => boss.More.Append(boss.Key)).Append("IncludeStreetBosses").Select(key => key.Contains('/') ? key : "Raids/RaidEvents/" + key)), "Wirkt nicht: Der Raid-Würfel bestimmt die Bosse.");
            effects.Add(new("bosses", Enemies, "Bosse", Dice, $"Alle Bosse auf allen Karten. Je Raid: {Shares(dice.Bosses, ["keiner", "einer", "zwei", "drei", "vier"])}")
            {
                State = rivals ? EffectState.Conflict : losers.Count > 0 ? EffectState.Overrules : EffectState.Fine, Overruled = losers,
                Note = rivals ? $"{spawner} verteilt ebenfalls Gegner. Lass nur eins von beiden an, sonst mischen sich beide unvorhersehbar." : "Zryachiy und Partisan behalten ihre eigenen Regeln.",
            });
        }
        else effects.Add(new("bosses", Enemies, "Bosse", spawner ?? (svmChances || svmEvents.Count > 0 ? svmName : Original), "Der Raid-Würfel ist aus." + (svmEvents.Count > 0 ? $" Aktiv in SVM: {string.Join(", ", svmEvents.Select(boss => boss.Name))}." : "")));

        // Menge
        effects.Add(dice.Enabled
            ? new("pmcs", Enemies, "Anzahl KI-PMCs", count, $"Je Raid: {Shares(dice.Pmcs, ["ruhig", "normal", "voll", "eskaliert"])}. {(abps ? "ABPS sucht die Startplätze mit Abstand zu euch und schickt Trupps über den Raid verteilt nach." : dice.FreePmcs ? "Jeder Trupp startet an einem zufälligen Ort." : "Die Startgebiete kommen von Tarkov.")}") { State = spawns, Note = abps && abpsWaves == false ? "In ABPS sind die PMC-Wellen nicht auf allen Karten an. Dort starten fast alle KI-PMCs gleich zu Beginn, und es sind deutlich weniger." : null }
            : new("pmcs", Enemies, "Anzahl KI-PMCs", spawner ?? Original, "Jeder Raid einer Karte ist ähnlich voll."));
        effects.Add(dice.Enabled
            ? new("scavs", Enemies, "Anzahl Scavs", count, $"Je Raid: {Shares(dice.Scavs, ["ruhig", "normal", "voll", "eskaliert"])}. Zusammen höchstens etwa {dice.MaxBots} Bots gleichzeitig.") { State = spawns }
            : new("scavs", Enemies, "Anzahl Scavs", spawner ?? Original, "Grenzen der jeweiligen Karte."));
        effects.Add(new("skills", Enemies, "Können der KI-PMCs", dice.Enabled ? Dice : spawner ?? Original, dice.Enabled ? $"Tagesform je Raid: {Shares(dice.Skills, [.. RaidDice.FormNames])}." : "In jedem Raid gleich gemischt.")
            { State = dice.Enabled && abps ? EffectState.Overrules : EffectState.Fine, Overruled = dice.Enabled && abps ? [new("ABPS", "Anteile der Schwierigkeit von KI-PMCs", [])] : [], Note = dice.Enabled && Has(791) ? "Wie stark eine Stufe wirkt, bestimmt das Preset in SAIN. Leicht und normal sind dort für KI-PMCs gleich." : null });
        effects.Add(new("groups", Enemies, "Raider, Rogues, Kultisten", dice.Enabled ? svmChances ? $"SVM und {Dice}" : Dice : svmChances ? svmName : Original,
            dice.Enabled ? $"{(svmChances ? "Die Chancen auf den Heimatkarten kommen aus SVM" : "Auf ihren Heimatkarten leben sie wie im Original")}. Dazu würfelt Hideout Control: {Shares(dice.Groups, ["keine", "eine", "zwei", "drei"])} zusätzliche Gruppen." : "Nur auf ihren Heimatkarten.")
            { State = dice.Enabled && svmChances ? EffectState.Together : EffectState.Fine });
        effects.Add(new("squads", Enemies, "Gruppengröße der KI-PMCs", abps && !(dice.Enabled && settings.ScaleBotGroups) ? "ABPS" : settings.ScaleBotGroups ? Own : Original, abps && !dice.Enabled ? "Ohne den Raid-Würfel gelten die Gruppen aus ABPS." : settings.ScaleBotGroups ? "Richtet sich nach eurer Teamgröße, Tabelle unter „Regeln“." : "Anpassung ist unter „Regeln“ ausgeschaltet."));

        // Airdrops, Wetter, Uhrzeit und Ereignisse
        var conditions = ConditionSettings.Clean(settings.Conditions);
        var svmDrops = Flag("Loot", "EnableLoot") && Flag("Loot", "EnableAirdrops");
        if (conditions.Airdrops) Mark(AirdropChances, "Wirkt nicht: Anzahl und Zeit der Airdrops bestimmt der Raid-Würfel.");
        effects.Add(conditions.Airdrops
            ? new("airdrops", Conditions, "Airdrops", Dice, $"Je Raid: {Shares(conditions.AirdropShares, ["keiner", "einer", "zwei", "drei"])}, zu zufälliger Zeit. Factory und Labs haben keine.")
            {
                State = svmDrops ? EffectState.Overrules : EffectState.Fine, Overruled = svmDrops ? [new("SVM", "Chance und Zeit der Airdrops", AirdropChances)] : [],
                Note = svmDrops ? "Den Inhalt der Kisten bestimmt weiter SVM." : null,
            }
            : new("airdrops", Conditions, "Airdrops", svmDrops ? svmName : Original, "Der Würfel für Airdrops ist aus."));
        var forecaster = Has(3241) || Folder("Forecaster");
        var season = Flag("Raids", "EnableRaids") && Flag("Raids", "ForceSeason");
        effects.Add(conditions.Weather
            ? new("weather", Conditions, "Wetter", Dice, $"Wolken, Regen, Nebel und Wind sind in jedem Raid anders. Nebel höchstens {conditions.Fog} (Tarkov selbst: 17). Im Labs gibt es kein Wetter.")
            {
                State = forecaster ? EffectState.Conflict : season ? EffectState.Together : EffectState.Fine,
                Note = forecaster ? "Forecaster bestimmt das Wetter ebenfalls. Lass nur eins von beiden an, sonst überschreiben sie sich gegenseitig." : season ? "Die Jahreszeit kommt aus SVM." : null,
            }
            : new("weather", Conditions, "Wetter", forecaster ? "Forecaster" : Original, "Der Würfel für das Wetter ist aus."));
        var pace = Flag("Raids", "EnableRaids") ? Number("Raids", "Timeacceleration") : 7;
        effects.Add(new("time", Conditions, "Uhrzeit", conditions.Time ? pace != 7 ? $"SVM und {Dice}" : Dice : pace != 7 ? svmName : Original,
            $"{(conditions.Time ? "Nach jedem Raid eine neue Uhrzeit für alle, sobald niemand mehr spielt. Das Menü zeigt beide Zeiten ehrlich an." : "Die Uhr läuft ohne Sprünge durch.")}{(pace != 7 ? $" Die Zeit vergeht dank SVM {pace:0.#}-mal so schnell wie in Wirklichkeit." : "")}")
            { State = conditions.Time && pace != 7 ? EffectState.Together : EffectState.Fine });
        var rare = new[] { (Chance: conditions.ClosedExits, Name: "ein oder zwei gesperrte Ausgänge"), (Chance: conditions.Looted, Name: "eine geplünderte Karte"), (Chance: conditions.Blackout, Name: "ein Stromausfall"), (Chance: conditions.Artillery, Name: "Artilleriebeschuss"), (Chance: conditions.Zombies, Name: "Zombies") }
            .Where(entry => entry.Chance > 0).Select(entry => $"{entry.Chance} % {entry.Name}").ToArray();
        effects.Add(new("events", Conditions, "Seltene Ereignisse", rare.Length == 0 ? Original : Dice, rare.Length == 0 ? "Alle Ereignisse sind aus."
            : $"Je Raid: {string.Join(", ", rare)}.")
            { Note = string.Join(" ", new[]
            {
                conditions.ClosedExits > 0 ? "Zwei freie Ausgänge bleiben je Startseite immer offen. Auf Factory, Labs, Reserve, Interchange und Ground Zero wird deshalb nichts gesperrt." : null,
                conditions.Blackout > 0 ? "Einen Stromausfall gibt es überall außer auf Woods. Er braucht die aktuelle Client-Mod, Türen, Schalter und Ausgänge funktionieren weiter." : null,
                conditions.Artillery > 0 ? "Artillerie gibt es nur auf Customs, Reserve, Shoreline und Woods. Dafür braucht der Host die aktuelle Client-Mod." : null,
                conditions.Zombies > 0 ? $"Zombies: {Shares(conditions.ZombieShares, ["Spuren", "Herd", "Ausbruch"])}.{(conditions.ZombieSpread ? " Danach sind sie dort und nebenan einige Raids lang wahrscheinlicher." : "")} Auch dafür braucht der Host die aktuelle Client-Mod. Das Halloween-Event von SPT läuft zusätzlich wie gewohnt." : null,
            }.OfType<string>()) is { Length: > 0 } note ? note : null });

        // Wie die Bots sind
        var svmPmc = Flag("PMC", "EnablePMC");
        string[] margins = ["PMC/LevelUpMargin", "PMC/LevelDownMargin"];
        if (apbs) Mark(margins, "Wirkt nicht: APBS bestimmt die Level der KI-PMCs.");
        effects.Add(new("levels", Enemies, "Level der KI-PMCs", apbs ? Apbs : svmPmc ? svmName : Original, apbs ? "Richtet sich nach eurem Level, einstellbar in APBS." : svmPmc ? "Abstand zu eurem Level aus SVM." : "Abstand zu eurem Level wie im Original.")
            { State = apbs && svmPmc ? EffectState.Overrules : EffectState.Fine, Overruled = apbs && svmPmc ? [new("SVM", "Abstand zu eurem Level", margins)] : [] });
        effects.Add(new("gear", Enemies, "Ausrüstung der Bots", apbs ? Apbs : Original, apbs ? "Waffen, Rüstung und Munition steigen in Stufen mit dem Level." : "Zufällig wie im Original.")
            { Note = apbs ? "Nicht verwechseln: APBS rüstet Bots aus. ABPS ist eine andere Mod und bestimmt, wo und wann sie spawnen." : null });
        var brains = BotBrains.Where(brain => Has(brain.Id)).ToList();
        effects.Add(new("brains", Enemies, "Verhalten der Bots", brains.Count > 0 ? string.Join(", ", brains.Select(brain => brain.Name)) : Original,
            (brains.Count > 0 ? $"Geändert: {string.Join(", ", brains.Select(brain => brain.Does))}. " : "") + (Has(791) ? "Das Kampfverhalten kommt von SAIN." : "Das Kampfverhalten ist noch das von Tarkov, SAIN ist nicht installiert.")));

        // Fortschritt
        var svmStash = Flag("Hideout", "EnableHideout") && Flag("Hideout", "EnableStash");
        string[] sizes = ["Hideout/EnableStash", "Hideout/Stash/StashLvl1", "Hideout/Stash/StashLvl2", "Hideout/Stash/StashLvl3", "Hideout/Stash/StashLvl4"];
        if (settings.CustomStash) Mark(sizes, "Wirkt nicht: Die Stash-Größe stellt Hideout Control unter „Regeln“ ein.");
        var measured = world is { StashRows.Length: > 0 } ? $" Gemessen im laufenden Server: {string.Join(", ", world.StashRows)} Zeilen." : "";
        effects.Add(new("stash", Progress, "Stash", settings.CustomStash ? Own : svmStash ? svmName : Original,
            (settings.CustomStash ? $"Ausbaustufen mit {string.Join(", ", settings.StashRows)} Zeilen, dazu {settings.StashRowsPerLevel} je Level bis Level {settings.StashMaxLevel}. Am Ende {StashGrowth.Largest(settings)} Zeilen." : "Eigene Stash-Größe ist unter „Regeln“ aus.") + measured)
            { State = settings.CustomStash && svmStash ? EffectState.Overrules : EffectState.Fine, Overruled = settings.CustomStash && svmStash ? [new("SVM", "Lagergröße", sizes)] : [] });
        effects.Add(new("edition", Progress, "Start neuer Profile", settings is { CustomStash: true, ZeroToHeroOnly: true } ? Own : Original, settings is { CustomStash: true, ZeroToHeroOnly: true } ? "Nur „Zero to hero“." : "Alle Editionen wählbar."));

        var quests = QuestDiceSettings.Clean(settings.Quests);
        var svmQuests = Flag("Quests", "EnableQuests");
        effects.Add(new("quests", Progress, "Quests", quests.Enabled ? svmQuests ? $"{Own} und SVM" : Own : svmQuests ? svmName : Original,
            quests.Enabled ? $"Zufällige Aufgaben bei den sieben alten Händlern, für alle gleich. {quests.Experience} % der Quest-Erfahrung. Auslosung Nr. {quests.Draw}.{(svmQuests ? " SVM ändert vorher seine Werte, Hideout Control baut darauf auf." : "")}" : "Aufgaben wie im Original.")
            { State = quests.Enabled && svmQuests ? EffectState.Together : EffectState.Fine, Note = quests.Enabled ? "Story-Quests, Boss-Jagden und bereits begonnene Quests bleiben unverändert." : null });

        // Händler
        var traders = TraderDiceSettings.Clean(settings.Traders);
        var svmTraders = Flag("Traders", "EnableTraders");
        var rival = Has(3248) || Folder("TraderScarcity") ? "TraderScarcity" : Has(416) || folders.Contains("SPT-Realism", StringComparer.OrdinalIgnoreCase) ? "Realism" : null;
        var clash = rival is null ? null : $"{rival} ändert die Händler ebenfalls. Lass nur eins von beiden an, sonst überschreiben sie sich gegenseitig.";
        if (traders.Enabled)
        {
            Mark(["Traders/RandomizeAssort", "Traders/CurrencyOffers", "Traders/BarterOffers"], "Wirkt nicht: Die Bestände würfelt Hideout Control unter „Regeln“.");
            var beaten = new List<Overruled>();
            if (svmTraders && Flag("Traders", "RandomizeAssort")) beaten.Add(new("SVM", "Zufälliges Sortiment", ["Traders/RandomizeAssort"]));
            if (svmTraders && (Number("Traders", "CurrencyOffers") != 1 || Number("Traders", "BarterOffers") != 1)) beaten.Add(new("SVM", "Vorrat bei Geld- und Tauschangeboten", ["Traders/CurrencyOffers", "Traders/BarterOffers"]));
            effects.Add(new("stock", Market, "Bestände", Own, $"Etwa {traders.SoldOut} % der Angebote sind ausverkauft. Gemeinsamer Vorrat für alle: {traders.StockMin} bis {traders.StockMax} % des Kauflimits pro Person. Neue Ware alle {traders.MinutesMin} bis {traders.MinutesMax} Minuten.")
            {
                State = clash is not null ? EffectState.Conflict : beaten.Count > 0 ? EffectState.Overrules : EffectState.Fine, Overruled = beaten,
                Note = clash ?? $"{(traders.Protect ? "Grundversorgung und Quest-Freischaltungen bringt jede Lieferung mit. " : "")}Dollar und Euro gibt es immer. Kauflimits und Händlerstufen bleiben unverändert.",
            });
            effects.Add(new("prices", Market, "Preise", svmTraders ? $"SVM und {Own}" : Own, $"Meist bis ±{traders.Price} %, selten bis ±{traders.PriceRare} %. Tauschangebote behalten ihren Preis.{(svmTraders ? " Ausgangspunkt sind die Preise aus SVM." : "")}")
                { State = clash is not null ? EffectState.Conflict : svmTraders ? EffectState.Together : EffectState.Fine });
        }
        else
        {
            effects.Add(new("stock", Market, "Bestände", rival ?? (svmTraders ? svmName : Original), "Der Händler-Würfel ist aus."));
            effects.Add(new("prices", Market, "Preise", rival ?? (svmTraders ? svmName : Original), "Der Händler-Würfel ist aus."));
        }

        var svmFence = svmTraders && Flag("Traders", "Fence", "EnableFence");
        // Nur die Obergrenze der Haltbarkeit aus SVM gilt weiter
        string[] fence = [.. new[] { "AmountOnSale", "PremiumAmountOnSale", "PresetCount", "PresetMult", "PriceMult", "GunDurability_Min", "ArmorDurability_Min", "StockTime_Min", "StockTime_Max" }.Select(name => "Traders/Fence/" + name)];
        if (settings.WeakFence) Mark(fence, "Wirkt nicht: Fence schwächt Hideout Control unter „Regeln“ ab.");
        effects.Add(settings.WeakFence
            ? new("fence", Market, "Fence", Own, $"Höchstens {WeakFence.Items} Einzelteile, {WeakFence.Weapons} fertige Waffen und {WeakFence.Armor} Rüstungen zum doppelten Handbuchwert, Zustand ab {WeakFence.Condition} %. Neue Ware einmal pro Stunde.")
            {
                State = clash is not null ? EffectState.Conflict : svmFence ? EffectState.Overrules : EffectState.Fine, Overruled = svmFence ? [new("SVM", "Menge, Preise und Zustand bei Fence", fence)] : [],
                Note = clash ?? "Ab Ansehen 6 kommen bis zu 10 günstigere Angebote dazu. Was ihr Fence verkauft, liegt ebenfalls bei ihm.",
            }
            : new("fence", Market, "Fence", rival ?? (svmFence ? svmName : Original), "Abschwächung ist unter „Regeln“ ausgeschaltet."));

        // Der Rest von SVM greift ungestört
        if (svm is not null)
        {
            var on = SvmSections.Where(section => Flag(section.Section, section.Master)).Select(section => section.Name).ToList();
            var off = SvmSections.Where(section => !Flag(section.Section, section.Master)).Select(section => section.Name).ToList();
            effects.Add(new("svm", Rest, "SVM-Bereiche", on.Count > 0 ? svmName : "SVM ändert nichts", $"{(on.Count > 0 ? $"An: {string.Join(", ", on)}. " : "")}{(off.Count > 0 ? $"Aus: {string.Join(", ", off)}." : "")}")
                { Note = "Alles aus den eingeschalteten Bereichen gilt, soweit es oben nicht als überstimmt steht." });
        }
        else if (folders.Count > 0 && mods.Any(mod => mod.ForgeId == 236)) effects.Add(new("svm", Rest, "SVM-Bereiche", "SVM ändert nichts", "Es ist kein Preset aktiv."));
        return new EffectReport(effects, rows, "", null);
    }

    private static string Shares(int[] shares, string[] names)
    {
        double sum = shares.Sum();
        return string.Join(", ", shares.Zip(names).Where(pair => pair.First > 0).Select(pair => $"{pair.First * 100 / sum:0.#} % {pair.Second}"));
    }
}
