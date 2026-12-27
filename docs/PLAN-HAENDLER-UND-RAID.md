# Plan: Händler-Würfel (G3) und Raid-Würfel Teil 2 (V3)

Freigegeben am 27.12.2026. Grundlage ist das Zielbild in [SPIELERLEBNIS.md](SPIELERLEBNIS.md). Aussagen mit **(V)** sind Vermutungen und nur im echten Spiel prüfbar.

## Entscheidungen des Gastgebers
- Händler: gemeinsamer Vorrat für alle, alles darf ausverkauft sein, Preise meist ±15 % und selten bis ±30 %, neue Ware alle 60 bis 90 Minuten.
- Uhrzeit springt nach jedem Raid. Das Menü zeigt weiter zwei ehrliche Zeiten, die Spieler wählen selbst.
- Wetter völlig zufällig.
- Ereignisse: gesperrte Ausgänge, geplünderte Karte, Stromausfall, Artillerie, Zombies. Alle nur selten.
- Zombies: Hordengröße wie im Original, Scavs und PMCs werden dafür nicht weniger. Rücksicht auf schwächere Rechner vorerst nicht nötig.
- Kein Hinweis auf das Ergebnis vor dem Raid, auch nicht im Server-Log. Nachmessen über `data/rolls.jsonl`.

## Schritte
Jeder Schritt enthält Einstellungen unter „Regeln“, Zeilen in „Was gilt?“ (`Effects`), Tests und Doku, ist einzeln abschaltbar und wird einzeln committet.

| Nr. | Schritt | Stand |
|---|---|---|
| 1 | Händler: Bestände, Preise, Wechselzeit (`TraderDice`, `TraderDiceService`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 2 | Fence abgeschwächt (`WeakFence`, `FenceTweaks`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 3 | Airdrops (`RaidConditions`, `RaidConditionsService`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 4 | Wetter (`RaidConditions`, `RaidWeatherPatch`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 5 | Uhrzeit (`RaidClock`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 6 | Gesperrte Ausgänge, geplünderte Karte (`RaidConditions`, `RaidConditionsService`) | **gebaut**, am Server geprüft, im Spiel noch nicht |
| 7a | Stromausfall (`RaidEventRunner`, `Blackout` in der Client-Mod) | **gebaut**, Verteilung am Server geprüft, im Spiel noch nicht |
| 7b | Artillerie (`RaidEventRunner`, `Shelling` in der Client-Mod) | **gebaut**, Verteilung am Server geprüft, im Spiel noch nicht |
| 8 | Zombies (`Outbreak`, `Plague`, `OutbreakService`, `OutbreakPatch` in der Client-Mod) | **gebaut**, am Server geprüft, im Spiel noch nicht |

## A) Händler

### Verhalten und Startwerte
- **Ausverkauft:** im Schnitt 35 % der Angebote, bei Munition je nach Durchschlag 25 bis 60 %. Schalter „Grundversorgung schützen“, Vorgabe aus: hält Verband, AI-2, Schiene, je Kaliber die einfachste Munition, einfache Magazine und per Quest freigeschaltete Angebote immer vorrätig.
- **Menge:** 0,3 bis 1,5 mal `BuyRestrictionMax` des Angebots, mindestens 1. Der Vorrat gilt für alle zusammen, das Kauflimit pro Person bleibt.
- **Preise:** 90 % der Angebote gleichverteilt bei ±15 %, 10 % zwischen 15 und 30 % Abweichung in eine Richtung. Der Durchschnitt bleibt gleich. Nur Angebote gegen Geld, Tauschangebote behalten ihren Preis.
- **Ausnahme:** Angebote, die Geld verkaufen (Dollar, Euro), bleiben ganz unverändert.
- **Wechsel:** je Händler zufällig alle 60 bis 90 Minuten. Dazu ein Knopf „Neue Ware jetzt“.
- **Händlerstufen bleiben unverändert.** Realism senkte sie bei 20 % der Angebote, das kürzt den Aufstieg ab.

### Was der Code vorgibt
- `TraderAssortHelper.ResetExpiredTrader` stellt nichts wieder her: `GetPristineTraderAssorts` klont den aktuellen Stand aus `TradersTable`. Bestand, Preis (`BarterScheme`) und Grenzen müssen deshalb aus eigenen Originalen kommen.
- Reihenfolge beim Start: SVM bei 100010 und 101000, `TraderCallbacks` bei 700000, der Flohmarkt bei 900000, unser `Startup` erst bei `PostLoad + 100` = 1000100. Für die Händler ist das zu spät. Eigene Ladeschritte setzen deshalb die Wechselzeit kurz vor `TraderCallbacks` und merken die Originale kurz danach. So bauen wir auf den SVM-Preisen auf, und der Flohmarkt startet mit den richtigen Angeboten.
- SVM hat einen Prefix auf `ResetExpiredTrader` (`RandomizeAssort`), der Bestände würfelt. Ein eigener Postfix überstimmt ihn.
- Der Flohmarkt zeigt Händlerangebote. Nach jeder Änderung `trader.Base.RefreshTraderRagfairOffers = true` setzen.
- `TradeHelper.BuyItem` läuft unter einer Sperre, zieht `StackObjectsCount` ab und meldet zu große Käufe als Fehler, ohne Geld zu nehmen. Bei Teilen, die sich nicht stapeln, liegen die ersten dann aber schon **kostenlos** im Lager. `TraderPurchasePatch` lehnt solche Käufe deshalb vorher ab. `UnlimitedCount` muss `false` sein.
- `TraderController.Load` setzt `NextResupply` bei jedem Serverstart neu. Vorrat, Preise und Nachschubzeit gehören deshalb nach `data/traders.json`, auch direkt nach jedem Kauf, denn beim Beenden speichert SPT nicht von selbst. Ein Neustart darf die Regale nicht füllen.
- Angebots-IDs müssen gleich bleiben: Quest-Freischaltungen und Kaufzähler im Profil hängen daran.
- `TraderConfig.UpdateTime` steuert die Wechselzeit. `RemoveStalePurchasesFromProfiles` nutzt dieselben Werte.
- Nachgerechnet mit den Originaldaten: Erst unter etwa 60 % des Preises lohnt sich der Weiterverkauf an andere Händler. 30 % Rabatt ist sicher, mehr als 35 % lässt sich nicht einstellen.

- Der gespeicherte Stand gilt nur für die Einstellungen, mit denen er gewürfelt wurde. Geänderte Händler-Werte bringen deshalb sofort neue Ware, alle anderen Regeln nicht. „Neue Ware jetzt“ erhöht die Nummer `Draw`, das geht auch bei ausgeschaltetem Server.
- Die GP-Münzen bei Ref zählen als Geld, ihre Preise schwanken also mit.

### Fence
| | Original | neu |
|---|---|---|
| Einzelteile (`AssortSize`) | 106 | 40 |
| Waffen | 31 bis 41 | 0 bis 5 |
| Rüstungen | 6 bis 11 | 0 bis 2 |
| Preisfaktor Teile und Presets | 1,62 | 2,0 |
| Zustand (`current.min`) | 50 bis 55 | 30 |
| Neue Ware (`PartialRefreshTimeSeconds`) | 240 s | 3600 s |

- Der Rabattbereich ab Ruf 6 (`DiscountOptions`) wird mitverkleinert, bleibt aber günstiger als der normale.
- `RegenerateAssortsOnRefresh` bleibt **aus**: Damit würfelt `GetFenceAssorts` bei jedem Öffnen durch irgendeinen Spieler für alle neu.
- `ItemPriceMult` steckt schon im Grundsortiment (`FenceBaseAssortGenerator`). Nach einer Änderung muss es neu aufgebaut werden. `GenerateFenceBaseAssorts` hängt nur an, vorher also `Items`, `BarterScheme` und `LoyalLevelItems` von Fence leeren. Danach `FenceService.GenerateFenceAssorts`.
- Abschalten stellt die vorherigen Werte (samt SVM) wieder her.
- Rabattbereich neu: 8 Einzelteile (vorher 20), 0 bis 1 Waffe und 0 bis 1 Rüstung.
- `TraderController.Update` ersetzt nach Ablauf das ganze Sortiment, nicht nur 15 %. Die angezeigte Zeit kommt aus `UpdateTime` und wird deshalb ebenfalls auf 3600 s gesetzt.
- Fences Ware wird wie im Original nicht gespeichert, ein Neustart des Servers bringt ihm also neue.

## B) Raid-Würfel

### Airdrops
- Vorgabe je Raid: 65 % keiner, 27 % einer, 7 % zwei, 1 % drei, zu zufälliger Zeit. Mehr wäre eine Abkürzung zu guter Ausrüstung.
- `AirdropParameters` in der Kartenkopie ändern (`RaidDiceService.Apply`). Fikas Host liest genau diese Kopie (`CoopGame`, `ServerAirdropManager`). Factory und Labs haben keine.
- Zeiten: frühestens nach 3 Minuten, spätestens nach 70 % des Raids, mindestens 3 Minuten Abstand. Ground Zero verlangt im Original 6 Spieler (`MinPlayersCountToSpawnAirdrop`), mit dem Würfel genügt einer.
- Ohne Abwurf wird nur die Chance 0, die Höchstzahl bleibt. Sonst könnte auch die rote Leuchtrakete keinen mehr rufen **(V)**.
- Ob `PlaneAirdropChance = 1` mit `PlaneAirdropMax = n` genau n Abwürfe ergibt, ist **(V)**.

### Wetter
- Wolken, Regen, Nebel und Wind werden unabhängig gewürfelt. Regen und Nebel kommen je in der Hälfte der Raids vor, in beliebiger Stärke. In jedem dritten Raid schlägt das Wetter um.
- Eingriff: Postfix auf `WeatherController.GenerateLocal`. Den Abruf macht nur Fikas Host (`HostGameController.GenerateWeathers`), er verteilt das Ergebnis an alle.
- Grenzen aus `weather.json`: Wolken -0,9 bis 0,9 (bei Regen ab 0,1), Regenstufe 1 bis 3, Regenstärke 0,05 bis 1, Wind 1 bis 3. Regenstufe und Wind bleiben ganze Zahlen wie in den Originaldaten.
- Nebel: Tarkov würfelt bis 0,017, ein Event nutzt 0,05. Vorgabe ist höchstens 0,035. Das sind rechnerisch 50 bis 90 m Sicht, je nachdem, wie der Client den Wert verrechnet **(V)**. Einstellbar von 0,005 bis 0,1.
- Der Umschwung beginnt nach 5 bis 25 Minuten und dauert 5 Minuten. Dass der Client zwischen den Einträgen gleitet, ist **(V)**.
- Gemerkt wird je Host-Sitzung. Jede neue Kartenkopie dieses Hosts (`GenerateLocationAndLoot`) beginnt neues Wetter, also auch der zweite Raid im selben Match und ein Transit.
- Festes Wetter (`FixedWeatherLocationConfig`) hat nur Icebreaker, dort gilt der Würfel nicht.
- Einmal pro Raid würfeln und merken, mehrfache Abrufe liefern dasselbe. `client/weather` (Menü) bleibt unverändert und verrät nichts.
- Labs fragt kein Wetter ab. Jahreszeiten bleiben außen vor: Der Client von SPT 5 ist auf Herbst festgelegt.

### Uhrzeit
- Versatz auf `WeatherHelper.GetInRaidTime(long)`. Damit stimmen Menü, Raid und Nachtausrüstung der Bots (`IsNightTime`) überein **(V für den Client)**.
- Neuer Versatz erst, wenn alle aus dem Raid sind. Er darf nie springen, solange noch jemand spielt, weil Bots auch während des Raids erzeugt werden. Versatz speichern, damit ein Neustart nichts ändert.
- Die Uhr springt nur in dem Moment, in dem ein Menü die Zeit abfragt (`client/weather`), nicht schon beim Raid-Ende. Sonst zeigte ein Menü die alte Zeit, während der Server schon mit der neuen rechnet. Wann der Client genau fragt, ist **(V)**.
- „Im Raid“ heißt: Fika führt noch ein Match (`MatchService.Matches`, über den Namen gelesen, weil Fika keine Pflicht ist). Das endet erst, wenn der Host geht, auch wenn er schon tot ist. Bricht seine Verbindung ab, räumt Fika nach 5 Minuten selbst auf (`SessionTimeout`).
- Ohne Fika und nach einem Serverneustart mitten im Raid zählen Start und Ende jedes Spielers. Wer das Spiel neu startet, sich 10 Minuten nicht meldet oder nach 3 Stunden noch eingetragen ist, gilt als draußen. Ein Transit zählt 10 Minuten lang weiter als Raid.
- Versatz und laufende Raids stehen in `data/clock.json`. Auch Ein- und Ausschalten wirkt erst, wenn niemand spielt.
- Die Vorhersage von SPT ist für einen Tag im Voraus berechnet, ihre Uhrzeiten werden deshalb bei jedem Abruf angepasst.

### Ereignisse
Unabhängig gewürfelt, zusammen in gut jedem fünften Raid. Auf Karten, die keine Sperrung zulassen, entsprechend seltener.

| Ereignis | Chance | Regel |
|---|---|---|
| Gesperrte Ausgänge | 6 % | Ein oder zwei Ausgänge zu (`Chance`, `ChancePVE` = 0). Je `EntryPoints` bleiben mindestens zwei Ausgänge mit 100 % und ohne Bedingung. Nicht auf Factory, Labs und Reserve |
| Geplündert | 6 % | 40 % der losen Beute entfernen. Container, `IsAlwaysSpawn` und Quest-Items bleiben |
| Stromausfall | 5 % | Client-Mod, nur Lampen, nicht auf Woods |
| Artillerie | 3 % | Client-Mod des Hosts, nutzt die vorhandene Mechanik samt Vorwarnung. Nur Customs, Reserve, Shoreline und Woods |
| Zombies | 4 % | Drei Stufen, siehe Schritt 8. Client-Mod des Hosts |

- **Korrektur:** Fünf Ausgänge stehen in den Kartendaten ohne Bedingung, brauchen aber eine grüne Leuchtrakete (im Spiel „(Flare)“): `ex_customs_pmc_flare`, `ex_interchange_pmc_sniper`, `E9_sniper`, `Sniper_exit`, `wood_sniper_exit`. Sie zählen deshalb nicht als frei. Damit haben Interchange und Ground Zero je Startseite nur einen freien Ausgang, dort wird nie gesperrt. Auf Woods gilt das für die Seite „Old Station“.
- Gesperrt wird auch, was nur manchmal offen ist oder eine Bedingung hat. Hat eine Startseite schon von sich aus weniger als zwei freie Ausgänge, bleibt dort alles offen.
- Bei der Beute bleiben zusätzlich alle vorgeschriebenen Fundorte (`spawnpointsForced`): Dort liegen auch Quest-Schlüssel, die nicht als Quest-Gegenstand markiert sind.
- Fika erzeugt die Kartenkopie in `MatchService.CreateMatch` und ab dem zweiten Raid desselben Matches in `StartLocalRaidOverride`.
- `EscapeTimeLimit` aus der Kopie wird vom Client überschrieben, die Raidlänge ist so nicht würfelbar.
- Die Artillerie-Gebiete stehen in `globals.json` (`ArtilleryShelling`), der Client lädt sie beim Anmelden. Fika startet und verteilt den Beschuss (`InitShellingController`).

### Stromausfall und Artillerie (Schritt 7)
Wo unten „nachgelesen“ steht, wurde der Maschinencode von `GameAssembly.dll` (Stand Dezember 2026) geprüft. Im Spiel lief es noch nicht.

**Weg zum Client**
- `RaidConditionsService.Apply` würfelt einmal je Raid und merkt das Ergebnis beim Host. `GET /hideout/client/event` liefert es über die Spielsitzung, für Mitspieler das ihres Hosts (`FikaMatches.HostOf` ruft Fikas `GetMatchIdByProfile` auf, mit PMC oder Scav). Wer in keinem Match ist, bekommt nichts.
- Gefragt wird in `BaseGameController.InitShellingController`. Mitspieler warten davor auf den Host, der Server hat also schon gewürfelt, auch beim zweiten Raid im selben Match. Die Abfrage läuft im Hintergrund und wird bei einem Fehler zweimal wiederholt. Ohne Antwort bleibt der Raid normal.
- Alle Zeiten sind Sekunden der Raid-Uhr (`GameTimer.PastTime`). Fika gibt jedem dieselbe Startzeit, auch Nachzüglern.
- Meldungen im BepInEx-Log nennen nur „Raid-Bedingungen“. Was Tarkov selbst in seine eigenen Logs schreibt, haben wir nicht in der Hand.

**Stromausfall**
- In jedem dritten Fall der ganze Raid, sonst Beginn nach 10 bis 60 % und Dauer 20 bis 50 % des Raids. Überall außer auf Woods.
- Geschaltet wird `LampController.Enabled`. Nachgelesen: Eine gesperrte Lampe geht aus, merkt sich, was Schalter inzwischen von ihr wollen, und holt es bei der Freigabe nach. Türen, Schalter und Ausgänge laufen nicht über diese Klasse. Wer auf Interchange im Dunkeln den Strom einschaltet, bekommt also alles außer Licht.
- Lampen mit Zeitschaltung (`isTimeOfDayDependant`) gehen trotz Sperre an, der Schalter wird deshalb solange ausgesetzt.
- Die Lampen werden einmal beim Laden gesucht. Danach prüft jedes Bild 100 davon reihum.
- Wer sich im Dunkeln neu verbindet, übernimmt von Fika die Lampen des Hosts als „aus“. Dann gilt für danach der Zustand vom Laden der Karte.
- **(V)** Wie dunkel es wird: Lichter ohne `LampController` bleiben an, ebenso Gaslampen und Kerzen. Tagsüber fällt es draußen kaum auf. Ob die Bots im Dunkeln schlechter sehen, ist offen.

**Artillerie**
- Beginn frühestens nach 3 Minuten, spätestens nach 40 % des Raids. Alles andere (3 Beschüsse, 3 bis 5 Minuten Pause, Gebiete) bleibt wie in `globals.json`.
- Der Client des Hosts, auch ein Headless-Host, setzt für diese Karte `PlanedShellingOn` und `InitShellingTimer`. Nachgelesen: `ArtilleryShellingControllerServer.Init` wartet, bis der Raid läuft, kopiert erst dann die Einstellung und startet `StartPlanedShelling`. Sie darf also nicht gleich nach dem Anlegen des Reglers zurückgesetzt werden, und eine Antwort nach dem Start käme zu spät.
- Zurückgestellt wird beim Raid-Ende, beim Abräumen der Karte und zur Sicherheit vor jedem neuen Raid. Nach einem Absturz ist nichts zu tun, die Einstellung lebt nur im Arbeitsspeicher.
- Fika unterstützt den Regler: Es hängt ihn ans Host-Update und verschickt die Geschosse (`WorldPacket.ArtilleryPackets`).
- Nachgelesen: Den Alarmton bekommt nur, wer das Warngerät des Spiels dabeihat (`HasDetector`). Alle anderen hören nur die Geschosse.
- **(V)** Ob der Alarmton auch bei Mitspielern ankommt, Schaden bei Mitspielern, und ob Gebiete mit `IsActive = false` ebenfalls beschossen werden.

### Zombies (Schritt 8)
Tarkov bringt alles für sein Halloween-Event mit: sechs Arten Infizierter, ihre KI, Horden, Ansteckung und Klänge. Fika 3.0 überträgt die Zombies samt eigener Bewegung. „Nachgelesen“ meint wieder den Maschinencode.

| Stufe | Anteil | Inhalt |
|---|---|---|
| Spuren | 50 % | 2 bis 3 Gruppen mit 1 bis 2 Infizierten, keine Horde |
| Herd | 35 % | Ein Gebiet mit 3 bis 4 Gruppen zu 2 bis 4 und 2 Kreischern. Jeder Verfolgte löst höchstens eine Horde aus |
| Ausbruch | 15 % | 3 bis 6 Minuten ohne neue Scavs, dann 3 Kreischer und 5 bis 7 Gruppen auf der ganzen Karte. Bis zu zwei Horden zugleich, je Verfolgtem alle 5 Minuten. In jedem zweiten Fall Stromausfall bis zum Ende (nicht auf Woods), in jedem zehnten der infizierte Tagilla |

- **Schalter:** Der Client liest `ACTIVE_HALLOWEEN_ZOMBIES_EVENT` nur in `BotsEventsController` (`Activate`, `ManualUpdate`, `SpawnAction`) und in Tarkovs eigenem `LocalGame`. `OutbreakPatch` setzt ihn beim Host vor `Activate`, sobald die Kartenkopie `InfectionPercentage` über 0 hat. Eine Abfrage beim Server ist dafür nicht nötig.
- **Horden, nachgelesen:** Sieht ein Infizierter einen Spieler oder KI-PMC oder wird er getroffen, beginnt eine Verfolgung. Ihr Rufradius wächst, bei `ZombieCallRadiusLimit` kommt die Horde. Größe = Infektionsgrad × `MaxCrowdAttackSpawnLimit`, abgerundet (18, auf Factory und Labs 13). Bei 5 % ist das 0, deshalb haben Spuren keine Horde.
- **Gang:** `easy` schlurft, `normal` rennt, `hard` schießt. `hard` bekommt Gewicht 0.
- **Scavs:** Die Stille verschiebt nur Wellen und `BotStart`, die Zahl der Wellen bleibt.
- **Ansteckung, nachgelesen:** Jeder Nahkampftreffer eines Infizierten löst `BuffsZombieInfection` aus. Im Original kostet das bis zum Raidende 1 Leben pro Sekunde und leert den Wasservorrat in gut 3 Minuten. Bei uns kein Lebensverlust, Durst -0,05 je Sekunde (etwa doppelt so schnell wie normal), das dumpfe Gehör bleibt. Der Client lädt das beim Anmelden, eine Änderung gilt also erst nach einem Neustart des Spiels.
- **Wandern:** Nach Herd oder Ausbruch gilt dort +15 und auf den Karten mit Transit dorthin +8 Prozentpunkte, abklingend über 5 Raids des ganzen Servers (`data/plague.json`).
- **Halloween:** Vom 29.10. bis 24.11. schaltet SPT selbst Zombies samt Anzeige ein. Das Event bleibt vollständig erhalten (A). Trifft in dieser Zeit unser Würfel, ersetzt er für diesen einen Raid die Infizierten des Events. Die Anzeige nennt nur die Werte von SPT und verrät unseren Wurf nicht. Die milde Ansteckung gilt auch dann.
- APBS lässt Infizierte in Ruhe. Für SAIN widersprechen sich die Angaben anderer Mods, beim Einbau prüfen.
- **(V)** Ob die Zombies flüssig laufen und treffen, wie groß die Horden wirklich werden, die Bildrate, und ob Mitspieler alles sehen.

## „Was gilt?“
Neue Zeilen für Bestände, Preise, Fence, Airdrops, Wetter, Uhrzeit und Ereignisse. SVM überschneidet sich in `Traders` (`EnableTraders`, `RandomizeAssort`, `Fence.EnableFence`, Mengen- und Preisfaktoren), `Loot` (`EnableLoot` mit `EnableAirdrops`) und `Raids` (`EnableRaids`: `Timeacceleration`, `ForceSeason`). TraderScarcity (Forge 3248), Realism und Forecaster (Forge 3241) sind Konflikte.

## Nur im echten Spiel prüfbar
- Wie „ausverkauft“ aussieht und wann Mitspieler neue Bestände sehen
- Nebeldichte, Bildrate bei Regen
- Ob die Uhr im Menü sofort nachzieht, Anzahl der Airdrops
- Wirkung von Stromausfall und Artillerie, siehe Schritt 7
- Verhalten der Zombies, siehe Schritt 8

## Testraid
Zwei Raids zu zweit (Host und ein Mitspieler), dazu ein Blick zu den Händlern, zusammen etwa eine Stunde. Ihr müsst nicht überleben, nehmt nichts Wertvolles mit.

**Vorbereiten**
1. Werte unter „Regeln“ vorher abfotografieren, falls du sie geändert hast.
2. Neue Server- und Client-Mod einspielen, Server neu starten. Beide Spieler starten über Hideout Control, damit alle dieselbe Client-Mod haben.
3. Unter „Regeln“ einstellen und speichern: Airdrops `0 / 100 / 0 / 0`, Ausgänge gesperrt `100`, geplündert `100`, Stromausfall `100`, Artillerie `100`, Zombies `0`. Bosse `0 / 0 / 100 / 0 / 0`. Alles andere bleibt.

**Händler (5 Minuten, beide im Menü)**
- [ ] Bei Prapor und Therapist ist manches ausverkauft. Bei beiden Spielern dasselbe.
- [ ] Einer kauft etwas. Der andere öffnet den Händler neu und sieht weniger davon.
- [ ] Fence hat nur wenige, teure Sachen.
- [ ] „Neue Ware jetzt“ unter „Regeln“ bringt neue Bestände und Preise.

**Raid 1: Customs, Nachtzeit wählen**
- [ ] Uhrzeit im Raid passt zu der im Menü.
- [ ] Wetter ist bei beiden gleich. Im Nebel seht ihr noch mindestens etwa 50 m weit.
- [ ] In der Ausgangsliste fehlen ein oder zwei Ausgänge oder sind zu. Ein freier Ausgang funktioniert.
- [ ] Wohnheime: Die Lampen gehen aus, bei beiden gleichzeitig. Das kann von Anfang an so sein oder erst nach einem guten Stück des Raids. Taschenlampen gehen weiter, Türen auch.
- [ ] Artillerie schlägt ein, frühestens nach 3, spätestens nach etwa 16 Minuten. Beide sehen und hören sie.
- [ ] Ein Airdrop kommt.
- [ ] Das Bild ruckelt nicht, wenn das Licht ausgeht.
- [ ] Einer beendet unterwegs das Spiel und verbindet sich neu, am besten im Dunkeln. Danach ist es auch bei ihm dunkel.

**Raid 2: Interchange, gleich danach**
- [ ] Das Menü zeigt eine andere Uhrzeit als vor Raid 1.
- [ ] Kein Beschuss: Hier gibt es keine Artillerie, und vom ersten Raid darf nichts übrig sein.
- [ ] Strom einschalten, während es dunkel ist: Die Ausgänge und Türen mit Strom gehen, das Licht bleibt aus. Endet der Ausfall, geht es an.

**Raid 3: Factory, Zombies** (vorher einstellen: Zombies `100`, Stufen `0 / 0 / 100`, dann das Spiel bei beiden neu starten)
- [ ] Die ersten 3 bis 6 Minuten kommen keine Scavs.
- [ ] Danach tauchen Infizierte auf. Sie laufen auf euch zu und schlagen, keiner schießt.
- [ ] Wer etwa 10 Sekunden lang verfolgt wird, bekommt eine Horde.
- [ ] Beide Spieler sehen dieselben Zombies an derselben Stelle, auch ihre Schläge.
- [ ] Nach einem Treffer: Durst und dumpfes Gehör, aber das Leben sinkt nicht von selbst weiter.
- [ ] Das Bild bleibt flüssig, wenn die Horde da ist.
- [ ] Ein Raid danach mit Zombies `0`: keine Infizierten.

**Nachsehen**
- [ ] `user/mods/HideoutControl/data/rolls.jsonl` öffnen. Je Raid steht dort, was gewürfelt wurde: `enemies`, `airdrops`, `weather`, `exits`, `looted`, `blackout`, `zombies` und `artillery` mit Beginn und Ende in Sekunden, dazu `time`. `end` 2147483647 heißt „bis zum Schluss“.
- [ ] Hat etwas nicht geklappt: `BepInEx/LogOutput.log` beider Spieler aufheben und nach „Hideout“ und „Raid-Bedingungen“ suchen.

**Werte zurückstellen**
- [ ] Unter „Regeln“ beim Raid-Würfel **beide** Knöpfe „Vorgabe wiederherstellen“ drücken, dann speichern. Danach stehen dort Bosse `25 / 40 / 22 / 10 / 3`, Airdrops `65 / 27 / 7 / 1`, gesperrt `6`, geplündert `6`, Stromausfall `5`, Artillerie `3`, Zombies `4` mit `50 / 35 / 15`. Eigene Werte vom Foto wieder eintragen.
