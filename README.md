<img src="src/Hideout.App/Assets/icon.png" width="96" alt="Logo">

# Hideout Control

Ein Programm für den ganzen SPT-Abend mit Freunden: Server und Client einrichten, Mods verwalten und abgleichen, Teams und Karte auslosen, Rangliste führen. Für **SPT 5.0** mit **Fika 3.0**, unter Windows und Linux (CachyOS).

> Jeder Spieler braucht ein eigenes, gekauftes und installiertes Escape from Tarkov. Hideout Control kopiert nur daraus und verteilt keine Spieldateien. Kein offizielles Projekt von Battlestate Games, SPT oder Fika.

## Mitspielen
1. `HideoutControl` aus den [Releases](../../releases/latest) laden und starten (Linux: vorher `chmod +x`).
2. „Mitspielen“ wählen und den Einladungscode vom Host einfügen.
3. „Alles einrichten“ klicken, später nur noch „Spielen“. Fehlt der BSG-Launcher, wird er installiert. Ist dein EFT zu alt, startet das Update über Steam oder den BSG-Launcher von selbst (beim BSG-Launcher nur anmelden und „Update“ klicken), danach läuft die Einrichtung allein weiter. Mods gleichen sich vor jedem Start ab, eigene Tasten- und Grafikeinstellungen bleiben.

### Ohne lokale EFT-Installation spielen (Windows, optional)
Der SPT-Launcher prüft vor jedem Spielstart nur die Existenz eines lokalen EFT-Clients (Registry-Eintrag `EscapeFromTarkov` plus fünf Dateien, Inhalt wird nie gelesen). Unter „Spielen“ kann deshalb ein **Client-Marker** aktiviert werden: Hideout Control legt leere Platzhalterdateien in `%ProgramData%\HideoutControl\ClientMarker` an (kein Spielinhalt, mit Manifest zur Nachprüfung) und zeigt die Registry darauf. Die Installation wird wie gehabt aus dem Original kopiert – danach ist das Original nicht mehr nötig, der Schritt läuft in beiden Modi (Host-Installation und Mitspielen) und lässt sich jederzeit wieder entfernen. Voraussetzungen: ein gekaufter EFT-Account (der Marker ersetzt keine Lizenz) und Adminrechte für die Registry. Ein echter, registrierter Client wird nie umgeschrieben, und der Marker-Ordner darf nie mit dem SPT-Ordner überlappen, weil der Launcher sonst SPT-Dateien dort löschen würde. Unter „System“ zeigt ein eigener Check den aktuellen Zustand.

## Hosten
1. „Server hosten“ wählen, SPT-Version prüfen (vorgewählt ist die neueste, die mit Fika läuft) und installieren. SPT, Fika, fehlende Laufzeiten und die Firewall-Freigabe kommen automatisch.
2. Unter „Server“ die Runde einstellen, starten und den Einladungscode verschicken.
3. Wer selbst mitspielt, kann beim Installieren den Client-Marker aktivieren (siehe oben) – danach genügt für den Launcher-Start der Platzhalter, kein lokales EFT mehr.

| Seite | Wofür |
|---|---|
| Server | Start, Stopp, Log-Auswertung, Wertung, Teams, Karte, Einladung, Kennwort der SPT-Weboberfläche |
| Spielen | Mods abgleichen und starten, eigenes Profil mit einem Kennwort schützen |
| Mods | Installieren samt Abhängigkeiten und Addons (etwa für Fika), aktualisieren (auch Hotfixes ohne neue Versionsnummer), deaktivieren, aus Datei hinzufügen. Die eigene Mod von Hideout Control steht oben und zeigt, was sie ändert |
| Karte | Alle Maps im Browser für den zweiten Bildschirm, mit umschaltbaren Etagen, Ortsnamen, Ausgängen und eigenen Markierungen, ohne Daten aus dem Raid. Braucht die Mod Satellite ([Kartenbilder von Fums](https://sp-mod.com/mod/3373), CC BY-NC 4.0), die Ortsnamen stammen von [tarkov.dev](https://github.com/the-hideout/tarkov-dev) (MIT) |
| Mod-Ampel | Welche Mods eurer Liste gibt es für eine SPT-Version schon? Liste anpassbar, Mods einzeln installierbar und aktualisierbar |
| Mod-Einstellungen | Werte von Server- und Client-Mods nach Bereichen geordnet ändern, für SVM, Fika und weitere mit deutschen Beschriftungen. SVM-Presets anlegen, eigene Oberflächen der Mods öffnen, alte Dateien übernehmen, als Vorgabe verteilen |
| Was gilt? | Welche Einstellung greift, wenn mehrere Mods dasselbe ändern, und welche dadurch wirkungslos ist |
| Spieleinstellungen | Maus, FOV, Leistung, Grafik, Ton und Sprachchat (auch ohne Sprechtaste) von Tarkov, samt Übernahme alter Einstellungen und Tasten |
| Tasten | Alle Tasten der Mods und die unbekannteren von Tarkov auf einen Blick, mit Warnung bei Doppelbelegung. Im Spiel zeigt F1 dieselbe Liste, im Raid nur beim Halten |
| Profile | Spielerprofile ansehen, zurücksetzen (Wipe) und löschen, immer mit Backup. Vergessene Profil-Kennwörter aufheben |
| Netzwerk | ZeroTier installieren, starten, beenden, beitreten, Geräte freigeben, Verbindung testen |
| Rangliste | Leistungswert oder Elo, Punkte, Kampf- und Teamstatistiken, beste Duos, letzte Raids |
| Regeln | Punktetabelle, Art der Rangliste, Raid-Würfel (Gegnerdichte, Tagesform der KI-PMCs, Bosse, Airdrops, Wetter, Uhrzeit, seltene Ereignisse), zufällige Quests, wechselnde Händlerbestände und Preise, schwächerer Fence, Bot-Gruppen, eigene Namen für KI-PMCs, Stash-Größe, Fika-Optionen |
| Updates | Prüft einen Versionswechsel vorab und führt ihn mit Backup durch. Erkennt auch, wenn SPT dieselbe Version neu veröffentlicht hat. Mitspieler bekommen die neue Ausgabe beim nächsten „Spielen“ |
| Mod-Archiv | Was schon gesichert ist: Vollsicherungen, SPT-Pakete, Patches, Quellcode, NuGet-Pakete und Mods. Dazu alle Mods für SPT 5.0.1 nach Beliebtheit und jene für 4.1.7, die es für 5.0.1 noch nicht gibt, einzeln oder gesammelt ins Archiv ladbar. Vorabversionen, die es nur auf GitHub gibt (SAIN, ORBIT, ABPS, ODT's Item Info), sind dabei. Erscheint die Mod auf der Mod-Seite, wechselt Hideout Control dorthin und bietet das Update an. Es darf auf mehrere Ordner und Platten verteilt sein und prüft auf Wunsch, ob es Neueres gibt. Sind die SPT-Seiten nicht erreichbar, installiert Hideout Control SPT, Patches und Mods samt Abhängigkeiten von dort |
| Backups | Profile und Einstellungen sichern und zurückspielen. Die Vollsicherung packt den ganzen Spielordner als ZIP in Teile zu 4 GB, auch mit `full-backup <ordner> <ziel>` |

### Scav-Runs und gemischte Raids
Wer als Scav hineingeht, startet ab Werk allein. Unter „Server“ lassen sich auch Teams oder ein gemeinsamer Start einstellen, getrennt von den PMCs. Scavs und PMCs können in denselben Raid: Jeder wählt im Spiel seine Seite, dieselbe Karte und dieselbe Tageszeit und tritt dem Raid des Hosts bei. Beide Seiten sind dabei nie im selben Team.

### Profile schützen
Der SPT-Launcher fragt nie nach einem Kennwort. Unter „Spielen“ kann deshalb jeder eins für sein Profil festlegen. Der Server nimmt dann Anfragen für dieses Profil nur noch von angemeldeten PCs an, auch Löschen und Zurücksetzen im Launcher sind gesperrt. Auf dem eigenen PC ist die Anmeldung nur einmal nötig, das Spiel muss aber über Hideout Control gestartet werden. Der Host kann den Schutz unter „Profile“ aufheben und hat ohnehin Zugriff auf alle Dateien des Servers.

### Punkte
| Scav | Rogue, Raider, Wache | KI-PMC | Echter Spieler | Boss | Extract | Run Through | Teamkill |
|---|---|---|---|---|---|---|---|
| 1 | 2 | 3 | 5 | 10 | 5 | 1 | 0 |

Über den Platz in der Rangliste entscheidet nicht die Punktesumme, sondern der Vergleich mit den anderen im selben Raid. Unter „Regeln“ stehen zwei Wertungen zur Wahl:

- **Leistungswert** (Vorgabe): eigene Punkte im Verhältnis zum Schnitt der anderen, über die letzten 20 Raids. 100 ist genauso gut, 120 ist 20 % besser.
- **Elo:** Start bei 1000, berücksichtigt zusätzlich, wie stark die anderen sind.

Einen Platz gibt es ab 5 Raids. Raids allein oder als Scav zählen dafür nicht. Ein Wechsel wertet alle bisherigen Raids neu aus.

Scav-Kills als Scav zählen nicht. Ist die Kartenauslosung an, zählt ein Raid nur auf der ausgelosten Karte.

### Server ohne Oberfläche (Linux)
```bash
./HideoutControl-linux-x64 install ~/spt
./HideoutControl-linux-x64 round ~/spt teams 2 --scavs=ffa
./HideoutControl-linux-x64 run ~/spt
./HideoutControl-linux-x64 invite ~/spt 10.147.0.5
```
Eine vollständige Liste zeigt `--help`. Offen sein müssen TCP 6969 (Server) und beim Raid-Host UDP 25565. Der Server gehört in ein VPN, nicht offen ins Internet. ZeroTier ist eingebaut: Die Netzwerk-ID steckt im Einladungscode, Mitspieler treten automatisch bei und müssen vom Besitzer des Netzwerks nur einmal freigegeben werden.

## Wie es funktioniert
- **`mods/Hideout.ServerMod`** läuft im SPT-Server: lost Teams, wertet das Raid-Ende aus, verteilt Client-Mods, würfelt Gegner, Airdrops, Wetter und Ereignisse jedes Raids (Stromausfall, Artillerie und die Horden der Zombies löst die Client-Mod aus), stellt danach die Uhr neu, lost Quests aus, beliefert die Händler und passt Bot-Gruppen und Stash an.
- **`mods/Hideout.ClientMod`** läuft im Spiel: setzt Team-Spawns und zeigt Namen und Pings nur vom eigenen Team.
- **`src/Hideout.App`** ist das Programm, **`src/Hideout.Core`** die Logik, **`src/Hideout.Shared`** Wertung und Auslosung.
- Der Einladungscode enthält den Fingerabdruck des Serverzertifikats. Mods nimmt ein Client nur von genau diesem Server an, und nur in den BepInEx-Ordner.

## Unser Zielbild
Welche Spielerfahrung das Setup schaffen soll, steht in [docs/SPIELERLEBNIS.md](docs/SPIELERLEBNIS.md).

## Bauen
.NET 10 SDK, dann `SPT_NUGET=<Ordner mit den NuGet-Paketen> bash tools/build.sh`, ohne die Variable kommen die SPT-Pakete vom NuGet-Server des Projekts (mit `publish` für fertige Programme). Der Servertest `tests/integration/server-test.mjs` braucht einen Wegwerf-SPT-Ordner, er löscht dort die Profile. Mit einem Suchwort dahinter (etwa `Händler`) laufen nur die passenden Prüfungen.

## Lizenz
MIT. Fika steht unter CC BY-NC-SA 4.0 und wird beim Bauen nur geladen, nicht mitgeliefert. Die Schrift Chakra Petch steht unter der SIL Open Font License (`src/Hideout.App/Assets/Fonts/OFL.txt`). Logo und Hintergrundbilder sind eigene, teils KI-erzeugte Motive, keine Spielinhalte.
