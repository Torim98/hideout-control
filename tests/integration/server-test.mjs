// Prüft die Server-Mod gegen einen echten, lokal laufenden SPT-Server.
// Aufruf: node server-test.mjs <SPT_Runtime-Ordner> [Suchwort]   (nur gegen Wegwerf-Installationen, löscht Profile)
// Für den Profilschutz zusätzlich tests/integration/DeviceMod bauen und die DLL nach user/mods/HideoutTestDevice legen.
// Mit Suchwort laufen nur die passenden Prüfungen und das Anlegen der Profile, etwa „Händler“.
import { spawn } from "node:child_process";
import { readFileSync, writeFileSync, mkdirSync, rmSync, existsSync } from "node:fs";
import { deflateSync, inflateSync } from "node:zlib";
import { join } from "node:path";
import assert from "node:assert/strict";
process.env.NODE_TLS_REJECT_UNAUTHORIZED = "0"; // selbstsigniertes Zertifikat auf 127.0.0.1
process.removeAllListeners("warning"); process.on("warning", () => {});

const runtime = process.argv[2];
const mod = join(runtime, "user/mods/HideoutControl");
const port = process.env.HIDEOUT_PORT ?? "6969", base = `https://127.0.0.1:${port}`; // anderer Port, wenn nebenan ein echter Server läuft
{ const file = join(runtime, "SPT_Data/configs/http.json"), http = JSON.parse(readFileSync(file)); if (http.port !== +port) { http.port = http.backendPort = +port; writeFileSync(file, JSON.stringify(http, null, 2)); } }
for (const dir of ["user/profiles"]) rmSync(join(runtime, dir), { recursive: true, force: true });
rmSync(join(mod, "data"), { recursive: true, force: true });
mkdirSync(join(mod, "sync/BepInEx/plugins/Demo"), { recursive: true });
writeFileSync(join(mod, "sync/BepInEx/plugins/Demo/demo.dll"), "demo");

let log = "", server, exited;
const launch = () => { server = spawn(join(runtime, process.platform === "win32" ? "SPT.Server.exe" : "SPT.Server.Linux"), { cwd: runtime, stdio: ["ignore", "pipe", "pipe"] });
  server.stdout.on("data", d => log += d); server.stderr.on("data", d => log += d);
  exited = new Promise(r => server.on("exit", r)); };
launch();
const sleep = ms => new Promise(r => setTimeout(r, ms));

const entry = i => Number(((1624453n * (0x65F6Dn + BigInt(i))) + 1023920427n) % 0x8ED7A18Dn);
function pack(body) {
  const data = deflateSync(Buffer.from(JSON.stringify(body)));
  const frame = Buffer.concat([Buffer.alloc(4), data, Buffer.alloc(8)]);
  frame.writeInt32LE(data.length);
  const start = frame.length % 0xAAB;
  for (let o = frame.length - 1; o > 0; o--) { const s = entry(o + start) % o; [frame[o], frame[s]] = [frame[s], frame[o]]; }
  return frame;
}
const game = async (path, body, session) => {
  const plain = path.startsWith("/launcher");
  const r = await fetch(base + path, { method: "POST", headers: session ? { Cookie: `PHPSESSID=${session}` } : {}, body: plain ? deflateSync(Buffer.from(JSON.stringify(body))) : pack(body) });
  const raw = Buffer.from(await r.arrayBuffer());
  if (!plain) return r.status;
  const j = JSON.parse((raw[0] === 0x78 ? inflateSync(raw) : raw).toString()); return { response: j.response ?? j.Response, profiles: j.profiles ?? j.Profiles };
};
function unpack(raw) {
  const frame = Buffer.from(raw), start = frame.length % 0xAAB;
  for (let o = 1; o < frame.length; o++) { const s = entry(o + start) % o; [frame[o], frame[s]] = [frame[s], frame[o]]; }
  // Erst als Paket versuchen: Auch ein verwürfeltes kann zufällig wie zlib oder JSON beginnen. Hinten hängt eine zufällige Füllung
  const size = frame.length > 5 ? frame.readInt32LE(0) : -1;
  if (size > 0 && size <= frame.length - 4 && frame[4] === 0x78) return JSON.parse(inflateSync(frame.subarray(4, 4 + size)));
  return JSON.parse(raw[0] === 0x78 ? inflateSync(raw) : raw);
}
const load = async (path, body, session) => { const r = await fetch(base + path, { method: "POST", headers: { Cookie: `PHPSESSID=${session}` }, body: pack(body) }), raw = Buffer.from(await r.arrayBuffer()); try { return unpack(raw); } catch (e) { throw new Error(`${path}: ${r.status}, ${raw.length} Bytes, ${e.message}, ${raw.subarray(0, 80).toString("latin1")}`); } };
let keys;
const api = async (method, path, body, key = keys.admin) => {
  const r = await fetch(`${base}/hideout/api/${path}`, { method, headers: { "X-Hideout-Key": key }, body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: r.status, body: path.startsWith("file") ? await r.text() : await r.json() };
};
const plan = async (session, raid, map, scav = 0) => (await fetch(`${base}/hideout/client/plan?raid=${raid}&map=${map}&scav=${scav}`, { headers: { Cookie: `PHPSESSID=${session}` } })).json();

const online = async () => { for (let i = 0; i < 360; i++) { try { await fetch(base + "/launcher/v2/ping"); return; } catch { await sleep(250); } } throw new Error("Server startet nicht"); };
const stop = async () => { await api("POST", "shutdown"); assert.notEqual(await Promise.race([exited, sleep(20000).then(() => "timeout")]), "timeout"); };

let failed = false;
const only = process.argv[3];
const check = async (name, fn) => { if (only && !name.includes(only) && !/Profile entstehen|fährt sauber/.test(name)) return; const start = Date.now(); try { await fn(); console.log("ok   ", name, `(${((Date.now() - start) / 1000).toFixed(1)} s)`); } catch (e) { failed = true; console.log("FEHLER", name, "\n      ", e.message.split("\n").slice(0, 12).join("\n       ")); } };

try {
  for (let i = 0; i < 90 && !existsSync(join(mod, "data/keys.json")); i++) await sleep(500);
  await online();
  keys = JSON.parse(readFileSync(join(mod, "data/keys.json")));

  await check("Ohne Schlüssel kein Zugriff, Mitspieler dürfen nur lesen", async () => {
    assert.equal((await api("GET", "status", undefined, "falsch")).status, 401);
    assert.equal((await api("GET", "status", undefined, keys.join)).body.isAdmin, false);
    assert.equal((await api("POST", "map", undefined, keys.join)).status, 401);
    assert.equal((await api("GET", "status")).body.sptVersion, process.env.HIDEOUT_SPT ?? "5.0.0");
  });
  await check("Sync liefert nur Dateien aus dem Sync-Ordner", async () => {
    const m = (await api("GET", "manifest")).body;
    assert.deepEqual(m.files.map(f => f.path), ["BepInEx/plugins/Demo/demo.dll"]);
    assert.equal((await api("GET", "file?path=" + encodeURIComponent(m.files[0].path))).body, "demo");
    for (const p of ["../data/keys.json", "..\\data\\keys.json", "C:/Windows/win.ini", "/etc/passwd"]) assert.equal((await api("GET", "file?path=" + encodeURIComponent(p))).status, 404, p);
  });

  const names = ["Anna", "Bert", "Cleo", "Dora", "Emil"], ids = [];
  await check("Kleiner Stash bietet nur Zero to hero an, Profile entstehen", async () => {
    const types = (await game("/launcher/v2/types", {})).response;
    assert.deepEqual(Object.keys(types), ["SPT Zero to hero"]);
    for (const name of names) {
      const r = await game("/launcher/v2/register", { username: name, edition: "SPT Zero to hero" });
      const p = r.profiles.find(p => p.username === name), id = p.profileId ?? p.profileID; ids.push(id);
      assert.equal(await game("/client/game/profile/create", { side: "Bear", nickname: name, headId: "6644d2da35d958070c02642c", voiceId: "5fc614da00efd824885865c2" }, id), 200);
    }
    assert.deepEqual((await api("GET", "players")).body.map(p => p.name), names);
  });

  await check("Kennwort der Weboberfläche lässt sich nur mit Admin-Schlüssel ändern", async () => {
    const file = join(runtime, "user/credentials/credentials.json"), read = () => JSON.parse(readFileSync(file)).find(u => u.username === "spt"), before = read();
    const start = JSON.parse(readFileSync(join(runtime, "SPT_Data/configs/http.json"))).webAuthenticationConfig?.defaultUser?.password;
    assert.equal((await api("POST", "password", { password: "geheim-genug" }, keys.join)).status, 401);
    assert.equal((await api("POST", "password", { password: "kurz" })).body, "Invalid");
    if (start.length >= 8) assert.equal((await api("POST", "password", { password: start })).body, "Starting");
    assert.deepEqual(read(), before);
    assert.equal((await api("POST", "password", { password: "geheim-genug" })).body, "Changed");
    assert.notEqual(read().password, before.password); assert.match(read().password, /^\$argon2id/); assert.equal(read().mustChangePassword, false);
    assert.ok(!log.includes("geheim-genug"), "Kennwort steht im Log");
  });
  await check("Eigene Namen für KI-PMCs kommen im Raid an", async () => {
    const { settings: s } = (await api("GET", "round")).body, long = "Ein ziemlich langer eigener Name", own = ["Thekenmäusschen", "<3Die<3", long, ...Array.from({ length: 600 }, (_, i) => `Eigen${i}`)];
    const seen = async () => { await stop(); launch(); await online(); return (await Promise.all(["pmcBEAR", "pmcUSEC"].map(Role => load("/client/game/bot/generate", { conditions: [{ Role, Limit: 30, Difficulty: "normal" }] }, ids[0])))).flatMap(r => r.data).map(b => b.Info.Nickname); };
    await api("POST", "round", { ...s, botNames: { names: [...own, " ", own[0]], onlyOwn: true } });
    assert.deepEqual((await api("GET", "round")).body.settings.botNames.names, own);
    const only = await seen(); assert.ok(only.length >= 40, `${only.length} Bots`); assert.deepEqual(only.filter(n => !own.some(o => n.includes(o))), []);
    await api("POST", "round", { ...s, botNames: { names: own, onlyOwn: false } });
    const mixed = await seen(); assert.ok(mixed.some(n => !own.some(o => n.includes(o))), "SPT-Namen fehlen");
    await api("POST", "round", s);
  });

  await check("Karte: alle Maps mit Ausgängen, kein Weg aus dem Kartenordner", async () => {
    const get = path => fetch(`${base}/hideout/map${path}`), json = async path => (await get(path)).json();
    const page = await get(""); assert.match(page.headers.get("content-type"), /text\/html/); assert.match(await page.text(), /Map scans by Fums/);
    if (!existsSync(join(runtime, "user/mods/Satellite/maps"))) { const r = await get("/list"); assert.equal(r.status, 404); assert.match((await r.json()).error, /Satellite/); return; }
    const list = await json("/list"); for (const id of ["bigmap", "labyrinth", "terminal", "icebreaker", "laboratory"]) assert.ok(list.maps.some(m => m.id === id), id);
    for (const { id } of list.maps) {
      const map = await json("/" + id); assert.ok(map.tiles.length > 0 && map.cols > 0, id);
      const tile = await get(`/${id}/${map.version}/${map.tiles[0]}_s.jpg`); assert.equal(tile.status, 200, id); const head = Buffer.from(await tile.arrayBuffer()).subarray(0, 12).toString("latin1"); assert.ok(tile.headers.get("content-type") === "image/webp" ? /^RIFF.{4}WEBP$/s.test(head) : head.startsWith("\xff\xd8"), id);
    }
    assert.ok((await json("/bigmap")).exits.some(e => e.text === "Crossroads" && !e.scav));
    for (const id of ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "laboratory_dark", "lighthouse", "rezervbase", "sandbox", "sandbox_high", "shoreline", "tarkovstreets", "woods"]) {
      const { labels, buildings, exits, min, tile, cols, rows } = await json("/" + id); assert.ok(labels.length > 10 && buildings.length > 0 && exits.every(e => Number.isFinite(e.height)), id);
      assert.ok(labels.every(l => l.text && l.at[0] > min[0] && l.at[0] < min[0] + cols * tile && l.at[1] > min[1] && l.at[1] < min[1] + rows * tile), `${id}: Ortsname außerhalb der Karte`);
    }
    for (const bad of ["/..%2f..", "/nix", "/bigmap/1/0_0.jpg", "/bigmap/..%2f..%2fx/0_0.jpg", "/bigmap/x/meta.json"]) assert.equal((await get(bad)).status, 404, bad);
  });

  const settings = (await api("GET", "round")).body.settings;
  let teams;
  await check("5 Spieler in 2er-Teams ergeben 2/2/1", async () => {
    await api("POST", "round", { ...settings, mode: "Teams", teamSize: 2, mapPool: ["bigmap"] });
    teams = (await api("POST", "draw", ids)).body.nextTeams;
    assert.deepEqual(teams.map(t => t.members.length).sort(), [1, 2, 2]);
  });
  const end = (id, victims, result, extra = {}) => game("/client/match/local/end", { serverId: "bigmap.Pmc.1", results: {
    profile: { ...JSON.parse(readFileSync(join(runtime, "user/profiles", id + ".json"))).characters.pmc, Stats: { Eft: { SessionCounters: { Items: [] }, OverallCounters: { Items: [] }, Victims: victims, CarriedQuestItems: [], DamageHistory: { BodyParts: {} } } } },
    result, exitName: "Crossroads", playTime: 900, ...extra } }, id);
  const victim = (role, over = {}) => ({ Name: role, Role: role, Side: "Savage", BodyPart: "Head", Distance: 42.4, Weapon: "5ac66d2e5acfc43b321d4b53 Name", ProfileId: "aaaaaaaaaaaaaaaaaaaaaaaa", Time: "00:01:00", Location: "bigmap", ...over });
  const human = id => victim("pmcBEAR", { ProfileId: id });

  await check("Clients bekommen ihr Team, der Raid zählt Punkte richtig", async () => {
    await sleep(500);
    const duo = teams.find(t => t.members.length === 2), other = teams.find(t => t !== duo && t.members.length === 2);
    const plans = await Promise.all(ids.map(id => plan(id, "raid1", "bigmap")));
    assert.equal(new Set(plans.map(p => p.seed)).size, 1);
    for (const [i, p] of plans.entries()) assert.ok(teams[p.team].members.includes(ids[i]));
    const [a, b] = duo.members;
    // 1 Scav + 2 Raider + 3 KI-PMC + 10 Boss + 5 Mensch + 0 Teamkill + 5 Extract = 26
    assert.equal(await end(a, [victim("assault"), victim("pmcBot"), victim("pmcUSEC"), victim("bossBully"), human(other.members[0]), human(b)], "Survived"), 200);
    await end(b, [], "Killed", { killerId: a });
    for (const id of ids.filter(x => x !== a && x !== b)) await end(id, [], "Runner");
    await fetch(`${base}/hideout/client/telemetry`, { method: "POST", headers: { Cookie: `PHPSESSID=${a}` }, body: JSON.stringify({ raidId: "raid1", averageTeamDistance: 31.5, secondsTogether: 600, secondsMeasured: 800 }) });
    const raids = (await api("GET", "raids")).body;
    assert.equal(raids.length, 1);
    assert.ok(raids[0].ended, "Raid ist abgeschlossen"); assert.equal(raids[0].ranked, true);
    const pa = raids[0].players.find(p => p.playerId === a), pb = raids[0].players.find(p => p.playerId === b);
    assert.deepEqual(pa.kills.map(k => k.kind), ["Scav", "Elite", "PmcBot", "Boss", "Human", "Teammate"]);
    assert.equal(pa.kills[0].weapon, "AK-103"); assert.equal(pa.averageTeamDistance, 31.5); assert.equal(pb.killedByPlayerId, a);
  });
  await check("Falsche Karte zählt nicht, die Auslosung bleibt stehen", async () => {
    await end(ids[0], [victim("assault")], "Survived").then(() => {});
    const r = (await fetch(`${base}/hideout/client/plan?raid=raid2&map=woods`, { headers: { Cookie: `PHPSESSID=${ids[0]}` } })).status;
    assert.equal(r, 200);
    assert.equal((await plan(ids[0], "raid2", "woods")).ranked, false);
    assert.equal((await api("GET", "round")).body.nextMap, "bigmap");
  });
  const rollFile = join(mod, "data/rolls.jsonl");
  // Zombies ändern Gegner, Ausgänge und Strom. Damit sie den übrigen Prüfungen nicht zufällig dazwischenkommen, sind sie nur in ihrer eigenen an
  { const { settings: s } = (await api("GET", "round")).body; assert.deepEqual([s.conditions.zombies, s.conditions.zombieSpread], [4, true]); await api("POST", "round", { ...s, conditions: { ...s.conditions, zombies: 0 } }); }
  const rolled = dice => existsSync(rollFile) ? readFileSync(rollFile, "utf8").trim().split("\n").map(JSON.parse).filter(r => r.dice === dice) : [];
  const abps = existsSync(join(runtime, "user/mods/acidphantasm-botplacementsystem"));
  if (abps) await check("Raid-Würfel und ABPS teilen sich die Arbeit", async () => {
    const maps = ["bigmap", "factory4_day", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox_high"], q = (a, p) => [...a].sort((x, y) => x - y)[Math.floor((a.length - 1) * p)];
    const forms = {}, { settings } = (await api("GET", "round")).body, count = +(process.env.HIDEOUT_RAIDS ?? 15), isPmc = s => /^pmc(BEAR|USEC)$/i.test(s.BossName);
    const start = async map => { const l = (await load("/client/match/local/start", { serverId: "x", location: map, timeVariant: "CURR", mode: "PVE_OFFLINE", playerSide: "Pmc", sptSkipLootGeneration: !existsSync(join(runtime, "user/mods/fika-server")), transitionType: 0 }, ids[0])).data.locationLoot;
      const caps = (await load("/botplacementsystem/raidLimits", {}, ids[0])).Limits.ClientSettings; return { l, caps: Object.entries(caps).filter(([k]) => /MapLimit$/.test(k)) }; };
    const own = (await api("POST", "round", { ...settings, dice: { ...settings.dice, enabled: false } }), await start("bigmap")).caps;
    await api("POST", "round", settings); rmSync(rollFile, { force: true });
    for (const map of maps) {
      const groups = [];
      for (let i = 0; i < count; i++) {
        const { l, caps } = await start(map), squads = l.BossLocationSpawn.filter(isPmc), form = rolled("enemies").at(-1).form;
        for (const d of squads.flatMap(s => [s.BossDifficult, s.BossEscortDifficult])) { ((forms[form] ??= {})[d] ??= 0); forms[form][d]++; }
        // Genau die Grenze dieser Karte ist ersetzt, die übrigen sind unberührt
        const changed = caps.filter(([k, v]) => v !== own.find(([o]) => o === k)[1]); assert.ok(changed.length <= 1 && (changed.length === 0 || changed[0][1] === l.BotMax), `${map}: ${JSON.stringify(changed)} statt ${l.BotMax}`);
        assert.ok(l.BotMax >= 5 && l.BotMax <= settings.dice.maxBots, `${map}: ${l.BotMax}`);
        for (const s of squads) { const first = /^abps-opening/.test(s.sptId ?? s.SptId ?? ""); assert.ok(!first || s.Time < 5, `${map}: Starttrupp bei ${s.Time}`); groups.push(1 + +s.BossEscortAmount); }
      }
      const r = rolled("enemies").filter(r => r.map === map), s = (k, p) => q(r.map(x => x[k]), p); assert.ok(r.every(x => x.abps));
      console.log(`      ${map.padEnd(14)} PMCs ${s("pmcs", .1)}/${s("pmcs", .5)}/${s("pmcs", .9)}, davon später ${s("late", .5)} | zugleich besonders ${s("special", .5)} | Bots max. ${s("botLimit", .1)}/${s("botLimit", .5)}/${s("botLimit", .9)} | Trupp Ø ${(groups.reduce((a, b) => a + b, 0) / Math.max(1, groups.length)).toFixed(2)} | Bosse ${r.map(x => x.bosses.length).join("")}`);
    }
    for (const [form, n] of Object.entries(forms)) { const sum = Object.values(n).reduce((a, b) => a + b, 0); console.log(`      ${form.padEnd(14)} ${["easy", "normal", "hard", "impossible"].map(d => `${d} ${Math.round(100 * (n[d] ?? 0) / sum)} %`).join(", ")} (${sum})`); }
    assert.equal(forms["Anfänger"]?.impossible ?? 0, 0); assert.equal(forms["Profis"]?.easy ?? 0, 0);
  });
  if (!abps) await check("Raid-Würfel besetzt jeden Raid neu, ohne die Datenbank zu verändern", async () => {
    const maps = ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high"];
    const fika = existsSync(join(runtime, "user/mods/fika-server")); // Fika versteht den Loot-Schalter umgekehrt
    const current = (await api("GET", "round")).body.settings;
    const start = map => game("/client/match/local/start", { serverId: "x", location: map, timeVariant: "CURR", mode: "PVE_OFFLINE", playerSide: "Pmc", sptSkipLootGeneration: !fika, transitionType: 0 }, ids[0]);
    const rolls = async count => { rmSync(rollFile, { force: true }); for (let i = 0; i < count; i++) for (const map of maps) assert.equal(await start(map), 200, map); return rolled("enemies"); };
    await api("POST", "round", { ...current, dice: { ...current.dice, bosses: [0, 0, 0, 0, 100], groups: [0, 0, 0, 100] } });
    const full = await rolls(5);
    assert.equal(full.length, 60);
    for (const r of full) {
      assert.equal(r.zones.length, 4, `${r.map}: ${r.zones}`);
      assert.ok(r.zones.every(z => z.split(":")[1]), `${r.map} ohne Gebiet: ${r.zones}`);
      assert.ok(r.special <= 40 || r.pmcs === 0, JSON.stringify(r));
      assert.ok(r.botLimit >= 5 && r.botLimit <= Math.max(5, 46 - r.special), JSON.stringify(r));
    }
    await api("POST", "round", { ...current, dice: { ...current.dice, bosses: [100, 0, 0, 0, 0], groups: [100, 0, 0, 0] } });
    for (const r of await rolls(1)) assert.equal(r.zones.length, 0, `${r.map}: ${r.zones}`);
    await api("POST", "round", current);
    const normal = await rolls(15), row = m => { const x = normal.filter(r => r.map === m), s = k => x.map(r => r[k]).sort((a, b) => a - b); return `${m.padEnd(15)} PMCs ${s("pmcs")[0]}-${s("pmcs").at(-1)}, Median ${s("pmcs")[7]} | Bots max. ${s("botLimit")[0]}-${s("botLimit").at(-1)} | Bosse ${x.map(r => r.bosses.length).join("")}`; };
    console.log(maps.map(m => "      " + row(m)).join("\n"));
    for (const map of ["bigmap", "rezervbase", "shoreline", "interchange", "lighthouse", "woods", "tarkovstreets", "laboratory"]) {
      const own = normal.filter(r => r.map === map), all = new Set(own.flatMap(r => r.pmcZones)); console.log(`      ${map.padEnd(15)} PMC-Gebiete ${all.size}`);
      assert.ok(!all.has("") && ![...all].some(z => /snip|,|Zone_Island/i.test(z)), [...all].join()); assert.ok(all.size >= 6, `${map}: ${[...all]}`);
      for (const r of own) { const counts = [...all].map(z => r.pmcZones.filter(x => x === z).length); if (r.pmcZones.length <= 6) assert.ok(Math.max(...counts) <= 1 || r.special > 30, `${map}: ${r.pmcZones}`); }
    }
    await api("POST", "round", { ...current, dice: { ...current.dice, freePmcs: false } });
    const fixed = await rolls(2); assert.ok(fixed.some(r => r.map === "bigmap" && r.pmcZones.some(z => z === "" || z.includes(","))), "Startgebiete von Tarkov fehlen");
    await api("POST", "round", { ...current, dice: { ...current.dice, enabled: false } });
    assert.equal((await rolls(1)).length, 0);
    await api("POST", "round", current);
  });
  // Startet einen Raid wie der Client und liefert die Karte, die er bekommt
  const raid = async (map, id = ids[0], loot = false) => (await load("/client/match/local/start", { serverId: "x", location: map, timeVariant: "CURR", mode: "PVE_OFFLINE", playerSide: "Pmc", sptSkipLootGeneration: loot === existsSync(join(runtime, "user/mods/fika-server")), transitionType: 0 }, id)).data.locationLoot;
  const conditions = async change => { const { settings: s } = (await api("GET", "round")).body; await api("POST", "round", { ...s, conditions: { ...s.conditions, ...change } }); return s; };
  const logged = text => log.split("\n").filter(l => l.includes("[Hideout]") && text.test(l));
  await check("Airdrops: gewürfelte Zahl und Zeit stehen in der Karte, auch ohne Gegner-Würfel", async () => {
    const maps = ["bigmap", "sandbox", "shoreline", "woods", "tarkovstreets", "interchange", "lighthouse", "rezervbase"], before = (await api("GET", "round")).body.settings;
    await api("POST", "round", { ...before, dice: { ...before.dice, enabled: false }, conditions: { ...before.conditions, airdrops: false } });
    const original = {}; for (const map of maps) original[map] = (await raid(map)).AirdropParameters;
    for (const shares of [[0, 100, 0, 0], [0, 0, 100, 0], [0, 0, 0, 100], [100, 0, 0, 0]]) {
      rmSync(rollFile, { force: true });
      await conditions({ airdrops: true, airdropShares: shares });
      for (const map of maps) {
        const served = await raid(map), [drop] = served.AirdropParameters, roll = rolled("airdrops").at(-1), n = shares.indexOf(100);
        assert.equal(roll.map, map); assert.equal(roll.count, n); assert.equal(served.AirdropParameters.length, 1);
        if (n === 0) assert.deepEqual(drop, { ...original[map][0], PlaneAirdropChance: 0 });
        else {
          assert.deepEqual([drop.PlaneAirdropChance, drop.PlaneAirdropMax, drop.PlaneAirdropStartMin, drop.PlaneAirdropStartMax, drop.PlaneAirdropCooldownMin, drop.PlaneAirdropCooldownMax], [1, n, roll.start, roll.start, roll.gap, roll.gap]);
          assert.ok(roll.start >= 180 && roll.start + (n - 1) * roll.gap < drop.PlaneAirdropEnd && drop.PlaneAirdropEnd <= served.EscapeTimeLimit * 60, JSON.stringify(roll));
        }
      }
      assert.ok(!(await raid("factory4_day")).AirdropParameters?.length); assert.equal(rolled("airdrops").length, maps.length);
    }
    await conditions({ airdrops: false });
    for (const map of maps) assert.deepEqual((await raid(map)).AirdropParameters, original[map], "Abschalten stellt das Original her");
    assert.equal(rolled("enemies").length, 0); assert.deepEqual(logged(/irdrop/), [], "steht im Log");
    await api("POST", "round", before);
  });
  await check("Wetter: je Raid und Host einmal gewürfelt, das Menü verrät nichts", async () => {
    const local = async id => (await load("/client/localGame/weather", {}, id)).data.weather, menu = async () => (await load("/client/weather", {}, ids[0])).data.weather;
    const values = w => [w.cloud, w.rain, w.rain_intensity, w.fog, w.wind_speed, w.wind_direction, w.wind_gustiness, w.pressure], logged1 = s => [s.cloud, s.rain, s.rainIntensity, s.fog, s.wind, s.windDirection, s.gusts, s.pressure];
    await conditions({ weather: false }); await raid("woods");
    const [original, shown] = [await local(ids[0]), await menu()]; assert.ok(original.length > 50);
    rmSync(rollFile, { force: true });
    await conditions({ weather: true });
    await raid("woods"); const first = await local(ids[0]), roll = rolled("weather")[0];
    assert.deepEqual(await local(ids[0]), first, "zweiter Abruf im selben Raid"); assert.equal(rolled("weather").length, 1);
    assert.deepEqual(values(first[0]), logged1(roll.start)); assert.deepEqual(values(first.at(-1)), logged1(roll.later ?? roll.start));
    await raid("shoreline", ids[1]); const other = await local(ids[1]);
    assert.notDeepEqual(values(other[0]), values(first[0]), "zweite Gruppe"); assert.deepEqual(await local(ids[0]), first, "die zweite Gruppe ändert das Wetter der ersten");
    for (let i = 0; i < 25; i++) {
      await raid("factory4_day"); const w = await local(ids[0]), now = Date.now() / 1000;
      assert.notDeepEqual(values(w[0]), values(first[0]));
      assert.ok(w[0].timestamp <= now && w.at(-1).timestamp > now + 80000 && w.every((e, k) => k === 0 || e.timestamp > w[k - 1].timestamp));
      for (const e of w) assert.ok((e.rain === 1 || e.cloud >= 0.1) && e.fog <= 0.035 && e.temp > 0 && e.temp < 30 && /^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d$/.test(e.time) && Object.keys(e).sort().join() === Object.keys(original[0]).sort().join(), JSON.stringify(e));
    }
    const all = rolled("weather"); assert.ok(all.some(r => r.later) && all.some(r => !r.later) && all.some(r => r.start.rain > 1) && all.some(r => r.start.rain === 1));
    assert.deepEqual(await menu(), shown, "client/weather verändert"); assert.deepEqual(logged(/etter/), [], "steht im Log");
    await conditions({ weather: false }); assert.deepEqual(await local(ids[0]), original, "Abschalten stellt das Original her");
    await conditions({ weather: true });
  });
  await check("Uhrzeit: springt erst, wenn niemand mehr im Raid ist, auch über Neustart, Transit und Absturz", async () => {
    const [anna, bert, cleo] = ids, clock = join(mod, "data/clock.json"), saved = () => JSON.parse(readFileSync(clock)).offset;
    const seconds = text => text.split(/[ :]/).slice(-3).reduce((sum, part) => sum * 60 + +part, 0), apart = (a, b) => Math.min((a - b + 86400) % 86400, (b - a + 86400) % 86400);
    // Abstand der Menüuhr zur Uhr, wie SPT sie ohne uns zeigen würde
    const menu = async () => { const w = (await load("/client/weather", {}, cleo)).data, now = Date.now() / 1000 % 86400; assert.ok(apart(seconds(w.weather.time), (seconds(w.time) - (Date.now() / 1000 - w.weather.timestamp) * w.acceleration % 86400 + 86400) % 86400) < 30, "Vorhersage passt nicht zur Uhr"); return (seconds(w.time) - 10800 - now * w.acceleration % 86400 + 2 * 86400) % 86400; };
    const same = async (offset, why) => assert.ok(apart(await menu(), offset) < 30, `${why}: ${await menu()} statt ${offset}`);
    const jumps = async (offset, why) => { const next = await menu(); assert.notEqual(saved(), offset, why); assert.ok(apart(next, saved()) < 30, why); await same(saved(), "zweiter Blick ins Menü"); return saved(); };
    const start = id => game("/client/game/start", {}, id), restart = async () => { await stop(); launch(); await online(); };
    for (const id of ids) await start(id);
    await conditions({ time: false }); await same(0, "ausgeschaltet");
    await conditions({ time: true });
    let now = await jumps(0, "erster Blick ins Menü");
    await raid("woods", anna); await raid("woods", bert); await same(now, "zwei im Raid");
    assert.ok(apart(seconds((await load("/client/localGame/weather", {}, anna)).data.weather[0].time), (seconds((await load("/client/weather", {}, cleo)).data.time) - 420 + 86400) % 86400) < 30, "Raid und Menü");
    await end(anna, [], "Killed"); await same(now, "einer ist tot, der andere spielt noch");
    await end(bert, [], "Survived"); now = await jumps(now, "alle draußen");
    await raid("bigmap", anna); await end(anna, [], "Transit"); await same(now, "unterwegs zur nächsten Karte");
    await raid("woods", anna); await end(anna, [], "Survived"); now = await jumps(now, "nach dem Transit");
    await raid("woods", anna); await restart(); await same(now, "Serverneustart mitten im Raid");
    await start(anna); now = await jumps(now, "nach Absturz neu gestartet");
    await restart(); await same(now, "Neustart ohne Raid");
    if (existsSync(join(runtime, "user/mods/fika-server"))) {
      const settings = { location: "Woods", timeVariant: "CURR", metabolismDisabled: false, side: "Pmc", raidMode: "Local", playersSpawnPlace: "SamePlace", timeAndWeatherSettings: { isRandomTime: false, isRandomWeather: false, cloudinessType: "Clear", rainType: "NoRain", fogType: "NoFog", windType: "Light", timeFlowType: "x1", hourOfDay: -1 }, botSettings: { isScavWars: false, botAmount: "AsOnline" }, wavesSettings: { botAmount: "AsOnline", botDifficulty: "AsOnline", isBosses: true, isTaggedAndCursed: false } };
      const created = await load("/fika/raid/create", { raidCode: "test", serverId: anna, serverGuid: "11111111-1111-1111-1111-111111111111", hostUsername: "Anna", timestamp: 1, settings, gameVersion: "x", crc32: 1, side: 0, time: 0, isSpectator: false }, anna);
      assert.equal(created.success, true, JSON.stringify(created)); await same(now, "Fika lädt den Raid");
      const first = await raid("woods", anna), drop = rolled("airdrops").at(-1); assert.equal(first.AirdropParameters[0].PlaneAirdropChance, drop.count ? 1 : 0);
      await end(anna, [], "Killed"); await same(now, "Fikas Host ist tot, das Match läuft weiter");
      await game("/fika/raid/leave", { serverId: anna, profileId: anna }, anna); now = await jumps(now, "Fikas Host ist weg");
    }
    // Dieser Boss kommt nachts mit eingeschaltetem Nachtsichtgerät, tagsüber nicht. Beide Male zeigt das Menü die passende Zeit
    const goggles = Object.entries(JSON.parse(readFileSync(join(runtime, "SPT_Data/database/templates/items.json")))).filter(([, i]) => i._parent === "5a2c3a9486f774688b05e574").map(([id]) => id), lit = {};
    for (const hour of [0, 12]) {
      await stop(); const t = Date.now() / 1000;
      writeFileSync(clock, JSON.stringify({ offset: Math.round((hour * 3600 - 10800 - (t % 86400) * 7 % 86400 + 3 * 86400) % 86400) || 1, played: false, raids: {} }));
      launch(); await online();
      const shown = Math.floor(seconds((await load("/client/weather", {}, anna)).data.time) / 3600); assert.ok([hour, hour + 1].includes(shown), `Menü zeigt ${shown} Uhr`);
      await load("/client/raid/configuration", { keyId: "", location: "Woods", timeVariant: "CURR", metabolismDisabled: false, side: "Pmc", raidMode: "Local", playersSpawnPlace: "SamePlace", botSettings: { isScavWars: false, botAmount: "AsOnline" }, wavesSettings: { botAmount: "AsOnline", botDifficulty: "AsOnline", isBosses: true, isTaggedAndCursed: false } }, anna);
      await raid("woods", anna);
      const bots = (await load("/client/game/bot/generate", { conditions: ["bossWedge"].map(Role => ({ Role, Limit: 60, Difficulty: "normal" })) }, anna)).data;
      const worn = bots.flatMap(b => b.Inventory.items).filter(i => goggles.includes(i._tpl) && i.upd?.Togglable); lit[hour] = worn.filter(i => i.upd.Togglable.On).length / bots.length;
      console.log(`      ${hour} Uhr: ${bots.length} Bosse, ${(lit[hour] * 100).toFixed(0)} % mit eingeschaltetem Nachtsichtgerät`); await start(anna);
    }
    assert.ok(lit[0] > lit[12] + 0.4, JSON.stringify(lit)); assert.deepEqual(logged(/Uhr/), [], "steht im Log");
    await conditions({ time: false }); await same(0, "Abschalten stellt das Original her");
    await conditions({ time: true });
  });
  await check("Ereignisse: gesperrte Ausgänge und geplünderte Karte, nur in der Kopie des Raids", async () => {
    const maps = ["bigmap", "lighthouse", "shoreline", "tarkovstreets", "woods"], untouched = ["interchange", "sandbox", "sandbox_high", "factory4_day", "laboratory", "rezervbase"], db = join(runtime, "SPT_Data/database");
    const items = JSON.parse(readFileSync(join(db, "templates/items.json"))), before = (await api("GET", "round")).body.settings.conditions, original = {}, free = e => e.Chance >= 100 && e.ChancePVE >= 100 && (e.PassageRequirement ?? "None") === "None" && !/flare|sniper/i.test(e.Name);
    const sides = e => e.EntryPoints.split(",").map(s => s.trim());
    await conditions({ closedExits: 0, looted: 0 });
    for (const map of [...maps, ...untouched]) original[map] = (await raid(map)).exits;
    rmSync(rollFile, { force: true });
    await conditions({ closedExits: 100, looted: 0 });
    const seen = new Set();
    for (let i = 0; i < 6; i++) for (const map of maps) {
      const { exits } = await raid(map), { closed } = rolled("exits").at(-1); closed.forEach(name => seen.add(name));
      assert.ok(closed.length >= 1 && closed.length <= 2);
      assert.deepEqual(exits, original[map].map(e => closed.includes(e.Name) ? { ...e, Chance: 0, ChancePVE: 0 } : e), map);
      for (const side of new Set(exits.filter(e => closed.includes(e.Name)).flatMap(sides))) assert.ok(exits.filter(e => free(e) && sides(e).includes(side)).length >= 2, `${map}, ${side}: ${closed}`);
    }
    assert.ok(seen.size > 8, [...seen].join()); assert.equal(rolled("exits").length, maps.length * 6);
    for (const map of untouched) assert.deepEqual((await raid(map)).exits, original[map], map);

    // Lose Beute schwankt auch ohne uns, deshalb zählt das Verhältnis aus rolls.jsonl
    const quest = l => l.Items.some(i => items[i._tpl]?._props.QuestItem), loose = l => l.filter(x => !x.IsContainer && !x.IsAlwaysSpawn);
    for (const map of ["bigmap", "woods", "factory4_day"]) {
      const raids = map === "factory4_day" ? 20 : 4; // Dort liegt so wenig, dass vier Raids zu stark streuen
      await conditions({ closedExits: 0, looted: 0 }); const full = []; for (let i = 0; i < raids; i++) full.push((await raid(map, ids[0], true)).Loot);
      await conditions({ looted: 100 }); const poor = []; for (let i = 0; i < raids; i++) { poor.push((await raid(map, ids[0], true)).Loot); const r = rolled("looted").at(-1); assert.equal(r.map, map); assert.ok(Math.abs(r.removed - r.loose * 0.4) <= 0.5 && r.loose > 20, JSON.stringify(r)); }
      const mean = (sets, f) => sets.reduce((sum, l) => sum + f(l), 0) / sets.length, ratio = mean(poor, l => loose(l).length) / mean(full, l => loose(l).length);
      const forced = new Set(JSON.parse(readFileSync(join(db, `locations/${map}/looseLoot.json`))).spawnpointsForced.filter(p => p.probability === 1).map(p => p.template.Id)), steady = l => l.filter(x => forced.has(x.Id)).length;
      console.log(`      ${map}: lose Beute ${mean(full, l => loose(l).length).toFixed(0)} auf ${mean(poor, l => loose(l).length).toFixed(0)}, Behälter ${mean(full, l => l.filter(x => x.IsContainer).length).toFixed(0)}/${mean(poor, l => l.filter(x => x.IsContainer).length).toFixed(0)}, Quest-Gegenstände ${mean(full, l => l.filter(quest).length)}/${mean(poor, l => l.filter(quest).length)}`);
      await conditions({ looted: 0 }); const back = []; for (let i = 0; i < raids; i++) back.push((await raid(map, ids[0], true)).Loot); assert.ok(mean(back, l => loose(l).length) > mean(poor, l => loose(l).length) * 1.2, "Abschalten bringt die Beute zurück");
      assert.ok(ratio > 0.5 && ratio < 0.72, `${map}: ${ratio}`);
      assert.equal(Math.min(...poor.map(steady)), Math.max(...full.map(steady)), "vorgeschriebene Fundorte");
      assert.ok(mean(poor, l => l.filter(quest).length) >= mean(full, l => l.filter(quest).length) * 0.85, "Quest-Gegenstände fehlen");
      assert.ok(mean(poor, l => l.filter(x => x.IsContainer).length) > mean(full, l => l.filter(x => x.IsContainer).length) * 0.93, "Behälter fehlen");
    }
    assert.deepEqual(logged(/usg|eute|plünder/), [], "steht im Log");
    await conditions({ closedExits: 0, looted: 0 }); const count = rolled("exits").length + rolled("looted").length;
    for (const map of [...maps, ...untouched]) assert.deepEqual((await raid(map)).exits, original[map], "Abschalten stellt das Original her");
    assert.equal(rolled("exits").length + rolled("looted").length, count); await conditions(before);
  });
  await check("Ereignisse der Client-Mod: Mitspieler bekommen das ihres Hosts, jede Gruppe und jeder Raid ein eigenes", async () => {
    const [anna, bert, cleo, dora, emil] = ids, before = (await api("GET", "round")).body.settings.conditions, nothing = { blackoutStart: 0, blackoutEnd: 0, shelling: 0 };
    const event = async id => { const r = await fetch(`${base}/hideout/client/event`, { headers: { Cookie: `PHPSESSID=${id}` } }); assert.equal(r.status, 200); return r.json(); };
    const same = (e, r) => assert.deepEqual([e.blackoutStart, e.blackoutEnd], [r.start, r.end]);
    assert.equal((await fetch(`${base}/hideout/client/event`)).status, 401);
    const known = log.length, roll = () => rolled("blackout").at(-1); rmSync(rollFile, { force: true });
    await conditions({ blackout: 100, artillery: 0 });
    if (existsSync(join(runtime, "user/mods/fika-server"))) {
      const settings = location => ({ location, timeVariant: "CURR", metabolismDisabled: false, side: "Pmc", raidMode: "Local", playersSpawnPlace: "SamePlace", timeAndWeatherSettings: { isRandomTime: false, isRandomWeather: false, cloudinessType: "Clear", rainType: "NoRain", fogType: "NoFog", windType: "Light", timeFlowType: "x1", hourOfDay: -1 }, botSettings: { isScavWars: false, botAmount: "AsOnline" }, wavesSettings: { botAmount: "AsOnline", botDifficulty: "AsOnline", isBosses: true, isTaggedAndCursed: false } });
      const host = async (id, location) => assert.equal((await load("/fika/raid/create", { raidCode: "test", serverId: id, serverGuid: "11111111-1111-1111-1111-111111111111", hostUsername: "Test", timestamp: 1, settings: settings(location), gameVersion: "x", crc32: 1, side: 0, time: 0, isSpectator: false }, id)).success, true);
      const enter = (id, serverId, profileId = id) => game("/fika/update/addplayer", { serverId, profileId, isSpectator: false }, id), leave = (id, serverId, profileId = id) => game("/fika/raid/leave", { serverId, profileId }, id);
      await raid("bigmap", bert); assert.deepEqual(await event(bert), nothing, "ohne Match kein Rest vom letzten Raid");
      await host(anna, "bigmap"); const first = roll(); await enter(bert, anna); await raid("bigmap", anna); await raid("bigmap", bert);
      same(await event(anna), first); assert.deepEqual(await event(bert), await event(anna)); assert.equal(rolled("blackout").length, 2, "Mitspieler würfeln nicht neu");
      await host(cleo, "interchange"); const second = roll(); await enter(dora, cleo); await raid("interchange", cleo); await raid("interchange", dora);
      assert.notDeepEqual([first.map, first.start, first.end], [second.map, second.start, second.end]); same(await event(cleo), second); same(await event(dora), second); same(await event(bert), first);
      const scav = JSON.parse(readFileSync(join(runtime, "user/profiles", emil + ".json"))).characters.scav._id;
      await enter(emil, anna, scav); same(await event(emil), first); await leave(emil, anna, scav); assert.deepEqual(await event(emil), nothing, "nach dem Verlassen");
      // Zweiter Raid im selben Match, dieselbe Karte
      let count = rolled("blackout").length, fresh = first;
      for (let i = 0; i < 8 && (fresh === first || fresh.start === first.start); i++) { await raid("bigmap", anna); fresh = roll(); assert.equal(rolled("blackout").length, ++count); same(await event(anna), fresh); same(await event(bert), fresh); same(await event(dora), second); }
      assert.notEqual(fresh.start, first.start, "neuer Raid würfelt nicht neu");
      await conditions({ blackout: 0 }); same(await event(bert), fresh); await raid("bigmap", anna); assert.deepEqual([await event(anna), await event(bert)], [nothing, nothing], "Chance 0"); same(await event(dora), second);
      await conditions({ blackout: 100 }); await raid("woods", anna); assert.deepEqual(await event(anna), nothing, "Woods"); await conditions({ artillery: 100 }); await raid("woods", anna); assert.deepEqual([await event(anna), await event(bert)], Array(2).fill({ ...nothing, shelling: rolled("artillery").at(-1).start })); same(await event(dora), second); await conditions({ artillery: 0 });
      for (const [id, server] of [[bert, anna], [anna, anna], [dora, cleo], [cleo, cleo]]) await leave(id, server);
      assert.deepEqual(await event(anna), nothing);
    } else { await raid("bigmap", anna); same(await event(anna), roll()); assert.deepEqual(await event(bert), nothing); }
    // Beschuss gibt es genau auf den Karten, für die Tarkov Gebiete mitbringt
    const globals = JSON.parse(readFileSync(join(runtime, "SPT_Data/database/globals.json"))), shells = (globals.config ?? globals).ArtilleryShelling.ArtilleryMapsConfigs, solo = !existsSync(join(runtime, "user/mods/fika-server"));
    await conditions({ blackout: 0, artillery: 100 }); rmSync(rollFile, { force: true }); const served = [];
    for (const map of ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high"]) {
      const before = rolled("artillery").length, zones = Object.entries(shells).find(([name]) => name.toLowerCase() === map)?.[1].ShellingZones.some(z => z.UsedInPlanedShelling) ?? false, { EscapeTimeLimit } = await raid(map, anna);
      assert.equal(rolled("artillery").length - before, zones ? 1 : 0, map); if (zones) { const r = rolled("artillery").at(-1); served.push(r.map); assert.ok(r.start >= 180 && r.start <= EscapeTimeLimit * 60 * 0.4, JSON.stringify(r)); if (solo) assert.equal((await event(anna)).shelling, r.start); }
    }
    assert.equal(served.length, 4); assert.equal(rolled("blackout").length, 0, "unabhängig voneinander");
    assert.doesNotMatch(log.slice(known), /blackout|stromausf|ereignis|artiller|shelling|beschuss/i, "steht im Log"); await conditions(before);
  });
  await check("Zombies: Stufen, Feindschaft und Ansteckung stimmen, die Seuche wandert, nichts bleibt hängen", async () => {
    const before = (await api("GET", "round")).body.settings.conditions, anna = ids[0], known = log.length, trail = join(mod, "data/plague.json"), db = join(runtime, "SPT_Data/database"), all = ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high"];
    const infected = l => l.BossLocationSpawn.filter(s => /^infected/.test(s.BossName)), roll = () => rolled("zombies").at(-1), off = { closedExits: 0, looted: 0, blackout: 0, artillery: 0 };
    rmSync(rollFile, { force: true }); rmSync(trail, { force: true });
    await conditions({ ...off, zombies: 100, zombieSpread: false, zombieShares: [100, 0, 0] });
    for (const map of all) {
      const l = await raid(map), spawns = infected(l), r = roll(), h = l.Events.Halloween2024; assert.equal(r.map, map); assert.equal(r.stage, "Traces");
      assert.ok(spawns.length >= 2 && spawns.length <= 3 && spawns.every(s => s.BossChance === 100 && s.BossEscortType === s.BossName && !s.TriggerId && s.BossDifficult !== "hard"), JSON.stringify(spawns)); assert.equal(h.InfectionPercentage, 5);
      const zones = new Set(l.SpawnPointParams.map(p => p.BotZoneName)); assert.ok(spawns.every(s => zones.has(s.BossZone)), map);
      assert.ok(h.CrowdAttackSpawnParams.every(p => p.Difficulty !== "hard" || p.Weight === 0) && h.CrowdAttackSpawnParams.some(p => p.Weight > 0), "Schützen");
    }
    await conditions({ zombieShares: [0, 100, 0] });
    for (const map of all) { const l = await raid(map), spawns = infected(l); assert.equal(new Set(spawns.map(s => s.BossZone)).size, 1, map); assert.equal(spawns.filter(s => s.BossName === "infectedScreamer").length, 2); assert.deepEqual([l.Events.Halloween2024.InfectionPercentage, l.Events.Halloween2024.CrowdsLimit], [100, 1]); }
    await conditions({ zombieShares: [0, 0, 100], closedExits: 100 }); rmSync(rollFile, { force: true });
    let dark = 0;
    for (let i = 0; i < 2; i++) for (const map of all) {
      const l = await raid(map), r = roll(), base = JSON.parse(readFileSync(join(db, `locations/${map}/base.json`))); assert.equal(r.stage, "Outbreak"); if (r.blackout) dark++;
      assert.ok(infected(l).every(s => s.Time >= r.silence) && l.BotStart >= r.silence, map);
      const scavs = l.waves.filter(w => w.WildSpawnType === "assault"); assert.ok(scavs.every(w => w.time_min >= r.silence && w.time_max >= w.time_min), map); if (!abps) assert.equal(l.waves.length, base.waves.length, "gleich viele Scav-Wellen");
      assert.equal(rolled("exits").length, 0, "Ausgänge bleiben offen"); assert.equal(rolled("blackout").filter(b => b.map === map).length > 0 || !r.blackout || map === "woods", true);
      for (const role of ["infectedAssault", "infectedPmc", "infectedCivil", "infectedLaborant", "infectedTagilla"]) assert.equal(l.BotLocationModifier.AdditionalHostilitySettings.filter(s => s.BotRole === role).length, 1, role);
      const pmc = l.BotLocationModifier.AdditionalHostilitySettings.find(s => s.BotRole === "pmcBEAR"); if (pmc) assert.ok(pmc.AlwaysEnemies.includes("infectedAssault") && !(pmc.Neutral ?? []).includes("infectedAssault"), map);
    }
    assert.ok(dark > 3 && dark < 21, `${dark} von 24 dunkel`);
    // Die Bots dazu kann der Server wirklich erzeugen
    for (const [Role, Difficulty] of [["infectedAssault", "easy"], ["infectedAssault", "normal"], ["infectedPmc", "normal"], ["infectedCivil", "normal"], ["infectedLaborant", "normal"], ["infectedScreamer", "normal"], ["infectedTagilla", "normal"]]) {
      const bots = (await load("/client/game/bot/generate", { conditions: [{ Role, Limit: 3, Difficulty }] }, anna)).data; assert.ok(bots.length >= 3, Role); assert.ok(bots.every(b => b.Info.Settings.Role === Role && b.Inventory.items.length > 0), Role);
    }
    // Ansteckung: Durst und Gehör, aber kein Lebensverlust und keine Vorteile für Spieler
    const effects = async () => { const g = (await load("/client/globals", {}, anna)).data.config; return { buffs: g.Health.Effects.Stimulator.Buffs.BuffsZombieInfection, thirst: g.Health.Effects.ZombieInfection.Dehydration }; };
    const mild = await effects(); assert.equal(mild.thirst, -0.05); assert.ok(!mild.buffs.some(b => b.BuffType === "HealthRate" && b.Value < 0)); assert.ok(mild.buffs.some(b => b.BuffType === "ZombieInfection" && !b.ApplyToRole?.length));
    assert.ok(mild.buffs.filter(b => b.BuffType !== "ZombieInfection").every(b => b.ApplyToRole.length && b.ApplyToRole.every(r => /^infected/.test(r))), JSON.stringify(mild.buffs));
    // Wandern: Factory steckt Customs an, Lighthouse nicht
    await conditions({ zombies: 1, zombieSpread: true, zombieShares: [0, 0, 100], closedExits: 0 });
    const chance = async (map, left) => { for (let i = 0; i < 400; i++) { writeFileSync(trail, JSON.stringify([{ place: "factory4", left }])); const n = rolled("zombies").length; await raid(map); if (rolled("zombies").length > n) return roll().chance; } return null; };
    assert.deepEqual([await chance("factory4_night", 5), await chance("bigmap", 5)], [16, 9]);
    writeFileSync(trail, JSON.stringify([{ place: "factory4", left: 2 }])); await conditions({ zombies: 100 }); await raid("woods"); assert.deepEqual(JSON.parse(readFileSync(trail)), [{ place: "factory4", left: 1 }, { place: "woods", left: 5 }]);
    // Aus heißt aus, auch nach einem Ausbruch
    await conditions({ zombies: 0 }); const count = rolled("zombies").length;
    for (const map of all) { const l = await raid(map), base = JSON.parse(readFileSync(join(db, `locations/${map}/base.json`))); assert.equal(infected(l).length, 0, map); assert.ok(!l.Events.Halloween2024.InfectionPercentage); assert.equal(l.BotStart, abps ? 100 : base.BotStart); assert.deepEqual(l.Events.Halloween2024.CrowdAttackSpawnParams, base.Events.Halloween2024.CrowdAttackSpawnParams); }
    assert.equal(rolled("zombies").length, count); const plain = await effects(); assert.equal(plain.thirst, -0.5); assert.ok(plain.buffs.some(b => b.BuffType === "HealthRate" && b.Value === -1));
    assert.doesNotMatch(log.slice(known).split("\n").filter(l => l.includes("[Hideout]")).join(), /zombie|infizier|ausbruch|seuche|ansteckung/i, "steht im Log"); rmSync(trail, { force: true }); await conditions(before);
  });
  await check("Zombies an Halloween: Das Event von SPT bleibt, nur ein Treffer des Würfels ersetzt seine Infizierten", async () => {
    const file = join(runtime, "SPT_Data/configs/seasonalevents.json"), original = readFileSync(file, "utf8"), config = JSON.parse(original.replace(/^\uFEFF/, "")), event = config.events.find(e => e.name === "halloween");
    const infected = l => l.BossLocationSpawn.filter(s => /^infected/.test(s.BossName)), before = (await api("GET", "round")).body.settings.conditions;
    await stop();
    try {
      Object.assign(event, { startDay: "1", startMonth: "1", endDay: "31", endMonth: "12" }); config.events = [event, ...config.events.filter(e => e !== event)]; writeFileSync(file, JSON.stringify(config)); launch(); await online();
      const ui = (await load("/client/globals", {}, ids[0])).data.config.SeasonActivity.InfectionHalloween; assert.deepEqual([ui.Enabled, ui.DisplayUIEnabled], [true, true], "Anzeige");
      await conditions({ zombies: 0 }); const plain = await raid("bigmap"); assert.equal(plain.Events.Halloween2024.InfectionPercentage, 6); assert.equal(infected(plain).length, 3);
      await conditions({ zombies: 1, zombieSpread: false }); let kept = 0;
      for (let i = 0; i < 10; i++) { const n = rolled("zombies").length, l = await raid("bigmap"); if (rolled("zombies").length > n) continue; kept++; assert.equal(l.Events.Halloween2024.InfectionPercentage, 6); assert.deepEqual(infected(l), infected(plain)); }
      assert.ok(kept > 5);
      await conditions({ zombies: 100, zombieShares: [0, 100, 0] }); const own = await raid("bigmap"); assert.equal(own.Events.Halloween2024.InfectionPercentage, 100); assert.equal(infected(own).filter(s => s.BossName === "infectedScreamer").length, 2, "nicht doppelt");
      await conditions(before);
    } finally { await stop(); writeFileSync(file, original); launch(); await online(); }
  });
  const grants = () => existsSync(join(mod, "data/stash.json")) ? JSON.parse(readFileSync(join(mod, "data/stash.json"))) : {};
  await check("Stash wächst mit dem Level, SVM kommt nicht dazwischen", async () => {
    const round = (await api("GET", "round")).body.settings, list = () => game("/client/game/profile/list", {}, ids[3]);
    assert.deepEqual((await api("GET", "world")).body.stashRows, [10, 20, 30, 40]);
    await list();
    assert.equal(grants()[ids[3]], undefined, "Level 1 bekommt nichts");
    const profile = JSON.parse(readFileSync(join(runtime, "user/profiles", ids[3] + ".json"))).characters.pmc;
    Object.assign(profile.Info, { Experience: 900000, Level: 20 });
    Object.assign(profile, { Stats: { Eft: { SessionCounters: { Items: [] }, OverallCounters: { Items: [] }, Victims: [], CarriedQuestItems: [], DamageHistory: { BodyParts: {} } } } });
    assert.equal(await game("/client/match/local/end", { serverId: "bigmap.Pmc.1", results: { profile, result: "Survived", exitName: "Crossroads", playTime: 900 } }, ids[3]), 200);
    await list();
    const level = (await api("GET", "players")).body.find(p => p.id === ids[3]).level, rows = grants()[ids[3]].rows;
    console.log(`      Level ${level} ergibt ${rows} Zeilen`);
    assert.ok(level > 5 && rows === (Math.min(level, 45) - 1) * 2);
    await list();
    assert.equal(grants()[ids[3]].rows, rows, "zählt nicht doppelt");
    await api("POST", "round", { ...round, stashRowsPerLevel: 1 });
    assert.equal(grants()[ids[3]].rows, rows / 2);
    await api("POST", "round", round);
    assert.equal(grants()[ids[3]].rows, rows);
  });
  await check("Zufällige Quests kommen beim Client an, Text und Bedingung passen zusammen", async () => {
    const round = (await api("GET", "round")).body.settings, original = JSON.parse(readFileSync(join(runtime, "SPT_Data/database/templates/quests.json")));
    const file = () => JSON.parse(readFileSync(join(mod, "data/quests.json")));
    const list = async () => Object.fromEntries((await load("/client/quest/list", { completed: true }, ids[0])).data.map(q => [q._id, q]));
    const plan = file(), served = await list();
    const changed = Object.entries(plan.quests).filter(([, c]) => c.length), all = changed.flatMap(([, c]) => c), kinds = k => all.filter(c => c.kind === k).length;
    console.log(`      ${changed.length} von ${Object.keys(plan.quests).length} Quests: ${kinds("Kill")} Kampfziele, ${kinds("AddedKill")} zusätzliche, ${kinds("Handover")} Abgaben. Anna sieht ${Object.keys(served).length} Quests`);
    assert.ok(changed.length > 250 && kinds("Kill") > 50 && kinds("Handover") > 80 && kinds("AddedKill") > 80);
    for (const c of all) assert.ok(c.count >= 1 && (c.kind !== "Handover" || c.count <= 12) && !/[0-9a-f]{24}/.test(c.de), JSON.stringify(c));
    let checked = 0;
    for (const [id, changes] of changed) for (const c of changes) {
      const q = served[id]; if (!q) continue;
      const goal = q.conditions.AvailableForFinish.find(g => c.kind === "AddedKill" ? !original[id].conditions.AvailableForFinish.some(o => o.id === g.id) : g.id === c.id);
      assert.ok(goal, id); assert.equal(goal.value, c.count);
      assert.equal(q.localization.ge[goal.id], c.de); assert.equal(q.localization.en[goal.id], c.en);
      if (c.kind === "Handover") { assert.deepEqual(goal.target, [c.item]); if (c.partner) assert.deepEqual(q.conditions.AvailableForFinish.find(g => g.id === c.partner).target, [c.item]); }
      else { const k = goal.counter.conditions.find(s => s.conditionType === "Kills"); assert.deepEqual([...k.weapon].sort(), [...c.weapons].sort()); assert.deepEqual(goal.counter.conditions.find(s => s.conditionType === "Location")?.target ?? [], c.maps); }
      if (checked++ < 8) console.log(`      ${q.localization.ge[id + " name"]}: ${c.de} (${c.count})`);
    }
    assert.ok(checked > 0, "keine geänderte Quest sichtbar");
    const xp = q => q.rewards.Success.find(r => r.type === "Experience")?.value, some = Object.keys(served).find(id => plan.quests[id] && xp(original[id]) > 0);
    assert.equal(xp(served[some]), xp(original[some]));
    await api("POST", "round", { ...round, quests: { ...round.quests, experience: 50 } });
    assert.equal(xp((await list())[some]), Math.round(xp(original[some]) / 2));
    await api("POST", "round", round);
    await api("POST", "round", { ...round, ranked: !round.ranked });
    assert.deepEqual(file(), plan, "bleibt bei anderen Änderungen gleich");
    await api("POST", "round", { ...round, quests: { ...round.quests, draw: 2 } });
    assert.notDeepEqual(file().quests, plan.quests);
    await api("POST", "round", { ...round, quests: { ...round.quests, enabled: false } });
    const back = (await list())[some];
    assert.deepEqual(back.conditions.AvailableForFinish.map(c => [c.id, c.value]), original[some].conditions.AvailableForFinish.map(c => [c.id, c.value])); assert.equal(xp(back), xp(original[some]));
    await api("POST", "round", round);
  });
  const traderFile = () => JSON.parse(readFileSync(join(mod, "data/traders.json")));
  const money = "5449016a4bdc2d6f028b456f", currencies = [money, "569668774bdc2da2298b4568", "5696686a4bdc2da3298b456a", "5d235b4d86f7742e017bc88a"];
  const assort = async (trader, id) => (await load("/client/trading/api/getTraderAssort/" + trader, {}, id)).data;
  const offers = a => Object.fromEntries(a.items.filter(i => i.slotId === "hideout").map(i => [i._id, { stock: i.upd.StackObjectsCount, limit: i.upd.BuyRestrictionMax, unlimited: i.upd.UnlimitedCount, price: a.barter_scheme[i._id] }]));
  const buy = async (id, trader, offer, count, price) => {
    const wallet = (await load("/client/game/profile/list", {}, id)).data.find(p => p._id && p.Info.Side !== "Savage").Inventory.items.filter(i => i._tpl === money).sort((a, b) => b.upd.StackObjectsCount - a.upd.StackObjectsCount)[0];
    const r = await load("/client/game/profile/items/moving", { data: [{ Action: "TradingConfirm", type: "buy_from_trader", tid: trader, item_id: offer, count, scheme_id: 0, scheme_items: [{ id: wallet._id, count: Math.ceil(price * count) }] }], tm: 2, reload: 0 }, id);
    return { warnings: r.data.warnings ?? [], left: wallet.upd.StackObjectsCount };
  };
  const therapist = "54cb57776803fa99248b456e"; let expired;
  await check("Händler: gemeinsamer Vorrat, Käufe zählen für alle und überstehen einen Absturz", async () => {
    const prapor = "54cb50c76803fa8b248b4571", [anna, bert] = ids;
    await stop();
    for (const id of ids.slice(0, 3)) {
      const path = join(runtime, "user/profiles", id + ".json"), profile = JSON.parse(readFileSync(path)), inventory = profile.characters.pmc.Inventory;
      inventory.items.push({ _id: id.slice(0, 20) + "beef", _tpl: money, parentId: inventory.stash, slotId: "hideout", location: { x: 9, y: 9, r: 0, isSearched: true }, upd: { StackObjectsCount: 5000000 } });
      if (id === ids[2]) (profile.characters.pmc.TradersInfo["579dc571d53a0658a154fbec"] ??= { loyaltyLevel: 1, salesSum: 0, unlocked: true, disabled: false }).standing = 6.5; // sieht den Rabattbereich von Fence
      writeFileSync(path, JSON.stringify(profile));
    }
    const before = traderFile();
    launch(); await online();
    assert.deepEqual(traderFile(), before, "Neustart ändert weder Vorrat noch Preise noch Zeit");

    const all = Object.values(before.traders), stocks = all.flatMap(t => Object.values(t.stock)), prices = all.flatMap(t => Object.values(t.prices));
    const empty = stocks.filter(s => s === 0).length / stocks.length, mean = prices.reduce((a, b) => a + b) / prices.length;
    console.log(`      ${all.length} Händler, ${stocks.length} Angebote, ${(empty * 100).toFixed(1)} % ausverkauft, Preise im Schnitt ${(mean * 100).toFixed(1)} %`);
    assert.ok(all.length === 8 && empty > 0.28 && empty < 0.44 && Math.abs(mean - 1) < 0.02 && prices.every(p => p >= 0.7 && p <= 1.3));
    const wait = all.map(t => t.next - Date.now() / 1000); assert.ok(wait.every(s => s > 45 * 60 && s <= 90 * 60), wait.join());

    const [a, b] = [await assort(prapor, anna), await assort(prapor, bert)];
    assert.deepEqual(offers(a), offers(b)); assert.equal(a.nextResupply, before.traders[prapor].next);
    const original = JSON.parse(readFileSync(join(runtime, `SPT_Data/database/traders/${prapor}/assort.json`)));
    for (const [id, o] of Object.entries(offers(a))) {
      const was = original.barter_scheme[id][0], factor = before.traders[prapor].prices[id] ?? 1;
      assert.equal(o.stock, before.traders[prapor].stock[id]); assert.equal(o.unlimited, false);
      assert.equal(factor !== 1 && !was.every(p => currencies.includes(p._tpl)), false, "Tauschangebot verändert");
      assert.ok(o.price[0].every((p, i) => Math.abs(p.count - was[i].count * factor) <= 0.51), JSON.stringify([o.price, was, factor]));
    }
    const [offer, { stock, price }] = Object.entries(offers(a)).find(([, o]) => o.price[0].length === 1 && o.price[0][0]._tpl === money && o.stock >= 3 && o.stock <= Math.min(10, o.limit)) ?? assert.fail("kein passendes Angebot");
    const cost = price[0][0].count, left = async () => [offers(await assort(prapor, anna))[offer].stock, offers(await assort(prapor, bert))[offer].stock];
    assert.deepEqual((await buy(anna, prapor, offer, 1, cost)).warnings, []);
    assert.deepEqual(await left(), [stock - 1, stock - 1]);
    const refused = await buy(bert, prapor, offer, stock, cost); assert.match(refused.warnings[0]?.errmsg ?? "zu viel gekauft", /nur noch/);
    assert.deepEqual(await left(), [stock - 1, stock - 1]);
    const paid = await buy(bert, prapor, offer, stock - 1, cost); assert.deepEqual(paid.warnings, []);
    assert.equal(paid.left, refused.left, "abgelehnter Kauf kostet nichts");
    assert.deepEqual(await left(), [0, 0]);
    assert.ok((await buy(anna, prapor, offer, 1, cost)).warnings.length > 0, "Ausverkauftes gekauft");

    server.kill(); await exited;
    expired = traderFile(); // Derselbe Neustart prüft gleich mit, was nach abgelaufener Zeit passiert
    writeFileSync(join(mod, "data/traders.json"), JSON.stringify({ ...expired, traders: { ...expired.traders, [therapist]: { ...expired.traders[therapist], next: 1000, stock: Object.fromEntries(Object.keys(expired.traders[therapist].stock).map(k => [k, 0])) } } }));
    launch(); await online();
    assert.deepEqual(await left(), [0, 0], "nach Absturz wieder aufgefüllt");
    assert.equal(offers(await assort(prapor, anna))[offer].price[0][0].count, cost);
    assert.equal((await assort(prapor, anna)).nextResupply, before.traders[prapor].next);
  });
  await check("Händler: Nachschub zur Zeit und auf Knopfdruck, Abschalten stellt das Original her", async () => {
    const round = (await api("GET", "round")).body.settings;
    for (let i = 0; i < 360 && traderFile().traders[therapist].next === 1000; i++) await sleep(250);
    const filled = traderFile(), seen = await assort(therapist, ids[0]);
    assert.ok(filled.traders[therapist].next > Date.now() / 1000 + 59 * 60, "kein Nachschub");
    assert.ok(Object.values(filled.traders[therapist].stock).filter(s => s > 0).length > 40); assert.equal(seen.nextResupply, filled.traders[therapist].next);
    for (const [id, o] of Object.entries(offers(seen))) assert.equal(o.stock, filled.traders[therapist].stock[id]);
    for (const t of Object.keys(filled.traders).filter(t => t !== therapist)) assert.deepEqual(filled.traders[t], expired.traders[t], "nur der abgelaufene Händler wechselt");

    await api("POST", "round", { ...round, ranked: !round.ranked });
    assert.deepEqual(traderFile(), filled, "andere Änderungen bringen keine neue Ware");
    await api("POST", "round", { ...round, traders: { ...round.traders, draw: round.traders.draw + 1 } });
    const fresh = traderFile(); for (const t of Object.keys(fresh.traders)) assert.notDeepEqual(fresh.traders[t].stock, filled.traders[t].stock);
    await api("POST", "round", { ...round, traders: { ...round.traders, soldOut: 100, protect: true } });
    const basic = Object.values(traderFile().traders).flatMap(t => Object.values(t.stock)), kept = basic.filter(s => s > 0).length;
    console.log(`      Grundversorgung: ${kept} von ${basic.length} Angeboten`); assert.ok(kept > 150 && kept < 500);

    await api("POST", "round", { ...round, traders: { ...round.traders, enabled: false } });
    for (const t of Object.keys(fresh.traders)) {
      const original = offers(JSON.parse(readFileSync(join(runtime, `SPT_Data/database/traders/${t}/assort.json`))));
      for (const [id, o] of Object.entries(offers(await assort(t, ids[0])))) assert.deepEqual([o.stock, o.unlimited, o.price[0].map(p => p.count)], [original[id].stock, original[id].unlimited, original[id].price[0].map(p => p.count)]);
    }
    await api("POST", "round", round);
    assert.ok(Object.values(offers(await assort(therapist, ids[0]))).some(o => o.stock === 0));
  });
  await check("Händler Fence: weniger, teurer, für alle gleich, Abschalten stellt das Original her", async () => {
    const id = "579dc571d53a0658a154fbec", round = (await api("GET", "round")).body.settings, templates = JSON.parse(readFileSync(join(runtime, "SPT_Data/database/templates/items.json")));
    const prices = Object.fromEntries(JSON.parse(readFileSync(join(runtime, "SPT_Data/database/templates/handbook.json"))).Items.map(i => [i.Id, i.Price]));
    const is = (tpl, base) => { for (; tpl; tpl = templates[tpl]?._parent) if (tpl === base) return true; return false; };
    const look = async who => {
      const a = await assort(id, who), roots = a.items.filter(i => i.slotId === "hideout"), presets = roots.filter(i => i.upd.sptPresetId), weapons = presets.filter(i => is(i._tpl, "5422acb9af1c889c16000029"));
      // Unbeschädigte Einzelteile kosten genau Faktor mal Handbuchwert
      const factor = roots.filter(i => !i.upd.sptPresetId && prices[i._tpl] > 100 && !is(i._tpl, "543be5cb4bdc2deb348b4568")).map(i => a.barter_scheme[i._id][0][0].count / prices[i._tpl]);
      return { a, single: roots.length - presets.length, weapons: weapons.length, armor: presets.length - weapons.length, bare: roots.filter(i => !i.upd.sptPresetId && is(i._tpl, "5422acb9af1c889c16000029")).length, factor: Math.max(...factor), worst: Math.min(...a.items.filter(i => i.upd?.Repairable).map(i => 100 * i.upd.Repairable.Durability / templates[i._tpl]._props.MaxDurability)) };
    };
    const show = f => `${f.single} Einzelteile (${f.bare} Waffen ohne Anbauteile), ${f.weapons} fertige Waffen, ${f.armor} Rüstungen, Preisfaktor ${f.factor.toFixed(2)}, schlechtester Zustand ${f.worst.toFixed(0)} %`;
    const draw = n => api("POST", "round", { ...round, traders: { ...round.traders, draw: n } });
    const first = await look(ids[0]);
    console.log("      " + show(first));
    assert.deepEqual((await look(ids[1])).a, first.a); assert.deepEqual((await look(ids[0])).a, first.a, "zweites Öffnen zeigt andere Ware");
    assert.ok(Math.abs(first.a.nextResupply - Date.now() / 1000 - 3600) < 180, "angezeigte Zeit");
    const seen = [first];
    for (let i = 2; i < 12; i++) { await draw(i); seen.push(await look(ids[0])); }
    assert.notDeepEqual(seen[1].a.items, first.a.items);
    for (const f of seen) assert.ok(f.single <= 40 && f.single > 25 && f.weapons <= 5 && f.armor <= 2 && Math.abs(f.factor - 2) < 0.02 && f.worst >= 20, show(f));
    assert.ok(new Set(seen.map(f => f.weapons)).size > 2, "Waffenzahl schwankt nicht"); assert.ok(Math.min(...seen.map(f => f.worst)) < 50, "alles in gutem Zustand");
    const friend = await look(ids[2]), last = seen.at(-1), extra = friend.single + friend.weapons + friend.armor - last.single - last.weapons - last.armor;
    assert.ok(extra > 0 && extra <= 10, `Rabattbereich mit ${extra} Angeboten`);

    const now = seen.at(-1).a, item = now.items.find(i => i.slotId === "hideout" && !i.upd.sptPresetId && i.upd.StackObjectsCount <= 20 && now.barter_scheme[i._id][0][0].count < 100000), cost = now.barter_scheme[item._id][0][0].count, count = item.upd.StackObjectsCount;
    const still = async () => (await assort(id, ids[1])).items.find(i => i._id === item._id)?.upd.StackObjectsCount;
    assert.match((await buy(ids[0], id, item._id, count + 1, cost)).warnings[0]?.errmsg ?? "zu viel gekauft", /nur noch/); assert.equal(await still(), count);
    assert.deepEqual((await buy(ids[0], id, item._id, count, cost)).warnings, []); assert.equal(await still(), undefined, "gekauft und trotzdem noch da");
    assert.ok((await buy(ids[1], id, item._id, 1, cost)).warnings.length > 0);

    await api("POST", "round", { ...round, weakFence: false });
    const original = await look(ids[0]);
    console.log("      Original: " + show(original));
    assert.ok(original.single > 60 && original.weapons >= 31 && original.armor >= 6 && Math.abs(original.factor - 1.62) < 0.02, show(original));
    await api("POST", "round", round);
    const again = await look(ids[0]); assert.ok(again.single <= 40 && again.weapons <= 5 && Math.abs(again.factor - 2) < 0.02, show(again));
  });
  await check("Scavs: ab Werk jeder für sich, einstellbar, im gemischten Raid nie im Team der PMCs", async () => {
    const [anna, bert, cleo, dora] = ids, { settings: s, nextMap } = (await api("GET", "round")).body;
    assert.deepEqual([s.scavMode, s.scavTeamSize, s.mixedSides], ["FreeForAll", 2, true]);
    // Alle als Scav: eigene Punkte. Vorab ausgeloste PMC-Teams bleiben für den nächsten PMC-Raid
    await api("POST", "round", { ...s, mode: "Teams", mapPool: ["bigmap"] }); const drawn = (await api("POST", "draw", ids)).body.nextTeams;
    const alone = []; for (const id of [anna, bert, cleo]) alone.push(await plan(id, "scav1", "bigmap", 1));
    assert.equal(new Set(alone.map(p => p.team)).size, 3); assert.ok(alone.every(p => p.mode === "FreeForAll" && p.ownSpawn));
    assert.deepEqual((await api("GET", "round")).body.nextTeams, drawn);
    // PMC-Host mit Team, Scavs kommen dazu
    await api("POST", "round", { ...s, mode: "OneTeam", scavMode: "OneTeam" });
    const host = await plan(anna, "mix1", "bigmap"), mate = await plan(bert, "mix1", "bigmap"), scav = await plan(cleo, "mix1", "bigmap", 1), other = await plan(dora, "mix1", "bigmap", 1);
    assert.deepEqual([host, mate, scav, other].map(p => [p.team, p.ownSpawn]), [[0, false], [0, false], [1, true], [1, true]]);
    // Umgekehrt: Ein Scav hostet, die PMCs brauchen eigene Startpunkte
    const lead = await plan(cleo, "mix2", "bigmap", 1), pmc = await plan(anna, "mix2", "bigmap"); assert.deepEqual([lead.ownSpawn, pmc.ownSpawn], [false, true]); assert.notEqual(lead.team, pmc.team);
    await api("POST", "round", { ...s, mode: "OneTeam", scavMode: "Teams" });
    const duos = []; for (const id of [anna, bert, cleo, dora]) duos.push((await plan(id, "scav3", "bigmap", 1)).team);
    assert.deepEqual(Object.values(Object.groupBy(duos, t => t)).map(g => g.length).sort().at(-1), 2);
    await api("POST", "round", s); void nextMap;
  });
  await check("Scavs: gemischter Raid ist in Fika offen, Ausgänge und Rückkehr passen zur eigenen Seite", async () => {
    if (!existsSync(join(runtime, "user/mods/fika-server"))) return;
    const [anna, bert] = ids, { settings: s } = (await api("GET", "round")).body, sides = ["Pmc", "Savage"];
    const settings = (location, side) => ({ location, timeVariant: "CURR", metabolismDisabled: false, side, raidMode: "Local", playersSpawnPlace: "SamePlace", timeAndWeatherSettings: { isRandomTime: false, isRandomWeather: false, cloudinessType: "Clear", rainType: "NoRain", fogType: "NoFog", windType: "Light", timeFlowType: "x1", hourOfDay: -1 }, botSettings: { isScavWars: false, botAmount: "AsOnline" }, wavesSettings: { botAmount: "AsOnline", botDifficulty: "AsOnline", isBosses: true, isTaggedAndCursed: false } });
    const scavId = JSON.parse(readFileSync(join(runtime, "user/profiles", bert + ".json"))).characters.scav._id, extracts = JSON.parse(readFileSync(join(runtime, "SPT_Data/database/locations/bigmap/allExtracts.json"))).filter(e => e.Side === "Scav").map(e => e.Name);
    const seen = async side => (await load("/fika/location/raids", settings("bigmap", side), bert)).find(r => r.serverId === anna).side;
    const start = async (id, side) => (await load("/client/match/local/start", { location: "bigmap", timeVariant: "CURR", mode: "PVE_OFFLINE", playerSide: side, transitionType: 0 }, id)).data;
    for (const hostSide of [0, 1]) {
      const joinSide = 1 - hostSide;
      assert.equal((await load("/fika/raid/create", { raidCode: "test", serverId: anna, serverGuid: "11111111-1111-1111-1111-111111111111", hostUsername: "Anna", timestamp: 1, settings: settings("bigmap", sides[hostSide]), gameVersion: "x", crc32: 1, side: hostSide, time: 0, isSpectator: false }, anna)).success, true);
      const shown = [await seen("Pmc"), await seen("Savage")]; assert.deepEqual(shown.map(v => typeof v === "number" ? sides[v] : v.replace(/^PMC$/, "Pmc")), sides, JSON.stringify(shown));
      await api("POST", "round", { ...s, mixedSides: false }); assert.equal(await seen("Pmc"), await seen("Savage"), "abgeschaltet"); await api("POST", "round", s);
      await start(anna, sides[hostSide]); await game("/fika/update/addplayer", { serverId: anna, profileId: bert, isSpectator: false }, bert);
      const { serverId, locationLoot } = await start(bert, sides[joinSide]), names = locationLoot.exits.map(e => e.Name);
      assert.match(serverId, new RegExp(`\\.${sides[joinSide]}\\.`, "i")); for (const name of extracts) assert.ok(names.includes(name), name); assert.ok(names.includes("ex_customs_pmc_crossroads"));
      if (hostSide === 0) assert.equal(new Set(names).size, names.length, "doppelter Ausgang");
      const raid = `mixed${hostSide}`; await plan(anna, raid, "bigmap", hostSide); await plan(bert, raid, "bigmap", joinSide);
      await game("/fika/update/setstatus", { serverId: anna, status: 1 }, anna);
      const busy = (await load("/client/profile/status", {}, bert)).data.profiles.filter(p => p.status === "Busy").map(p => p.profileid ?? p.profileId ?? p.ProfileId);
      assert.deepEqual(busy, [joinSide ? scavId : bert], "Rückkehr mit dem falschen Charakter");
      await end(bert, [], "Killed"); await end(anna, [], "Killed");
      for (const id of [bert, anna]) await game("/fika/raid/leave", { serverId: anna, profileId: id }, id);
    }
  });
  await check("Profilschutz: nur angemeldete PCs, Launcher kann nicht löschen, Host kann aufheben", async () => {
    const [anna, bert] = ids, file = join(mod, "data/profile-locks.json"), post = async (path, body, key = keys.join) => (await api("POST", "profiles/" + path, body, key));
    const status = async id => { const r = await load("/client/game/keepalive", {}, id); return r.err; };
    assert.ok((await api("GET", "profiles", undefined, keys.join)).body.every(p => !p.locked)); assert.equal((await api("GET", "profiles", undefined, "falsch")).status, 401);
    assert.equal((await post("password", { id: anna, wanted: "abc" })).body.result, "TooShort");
    const { result, token } = (await post("password", { id: anna, wanted: "Tarkov1!" })).body; assert.equal(result, "Done"); assert.ok(token.length > 30);
    assert.deepEqual((await api("GET", "profiles", undefined, keys.join)).body.filter(p => p.locked).map(p => p.id), [anna]);
    assert.ok(!readFileSync(file, "utf8").includes(token) && !readFileSync(file, "utf8").includes("Tarkov1!") && !log.includes("Tarkov1!"), "Kennwort oder Schlüssel im Klartext");
    assert.equal(await status(anna), 0, "eigener PC gesperrt");
    // Ein zweiter PC: Die Test-Mod aus DeviceMod setzt dafür die Absenderadresse
    if (!existsSync(join(runtime, "user/mods/HideoutTestDevice"))) console.log("       ohne DeviceMod bleibt der fremde PC ungeprüft");
    else {
      const remote = async (path, { body, session, key, method = "POST", device = "10.9.8.7" }) => { const r = await fetch(base + path, { method, body, headers: { "X-Test-Device": device, ...(session && { Cookie: `PHPSESSID=${session}` }), ...(key && { "X-Hideout-Key": key }) } }); return { status: r.status, raw: Buffer.from(await r.arrayBuffer()) }; };
      const play = async id => unpack((await remote("/client/game/keepalive", { session: id, body: pack({}) })).raw), launcher = async (path, body) => { const { raw } = await remote("/launcher/v2/" + path, { body: deflateSync(Buffer.from(JSON.stringify(body))) }), j = JSON.parse(inflateSync(raw)); return j.response ?? j.Response; };
      const login = async body => JSON.parse((await remote("/hideout/api/profiles/login", { key: keys.join, body: JSON.stringify(body) })).raw);
      const denied = await play(anna); assert.equal(denied.err, 201); assert.match(denied.errmsg, /Kennwort/); assert.equal((await play(anna.toUpperCase())).err, 201, "Großbuchstaben umgehen die Sperre");
      assert.equal((await play(bert)).err, 0, "ungeschütztes Profil gesperrt");
      const client = await remote("/hideout/client/plan?raid=x&map=bigmap", { session: anna, method: "GET" }); assert.ok(!client.raw.toString().includes("roster"));
      assert.equal(await launcher("login", { username: "Anna" }), false); assert.equal(await launcher("remove", { username: "Anna" }), false); assert.equal(await launcher("wipe", { username: "Anna", edition: "SPT Zero to hero" }), false); assert.equal(await launcher("login", { username: "Bert" }), true);
      assert.equal((await login({ id: anna, token: "falsch" })).result, "SignedOut"); assert.equal((await play(anna)).err, 201);
      for (let i = 0; i < 5; i++) assert.equal((await login({ id: anna, password: "falsch" + i })).result, "WrongPassword"); assert.equal((await login({ id: anna, password: "Tarkov1!" })).result, "TooManyTries");
      assert.equal((await post("login", { id: anna, password: "Tarkov1!" })).body.result, "Done", "fremde Fehlversuche sperren den eigenen PC");
      assert.equal((await login({ id: anna, token })).result, "Done"); assert.equal((await play(anna)).err, 0); assert.equal(await launcher("login", { username: "Anna" }), true);
      assert.equal(unpack((await remote("/client/game/keepalive", { session: anna, body: pack({}), device: "10.9.8.8" })).raw).err, 201, "dritter PC darf mit");
      // Neues Kennwort meldet alle anderen ab, auch über einen Neustart hinweg
      assert.equal((await post("password", { id: anna, password: "falsch", wanted: "Neu-1234" })).body.result, "WrongPassword"); assert.equal((await post("password", { id: anna, password: "Tarkov1!", wanted: "Neu-1234" })).body.result, "Done");
      assert.equal((await play(anna)).err, 201); await stop(); launch(); await online(); assert.equal((await play(anna)).err, 201, "nach Neustart offen"); assert.equal(await status(anna), 0, "eigener PC nach Neustart gesperrt");
      assert.equal((await post("reset", anna)).status, 401); assert.equal((await post("reset", anna, keys.admin)).status, 200); assert.equal((await play(anna)).err, 0);
    }
    await post("reset", anna, keys.admin); assert.ok((await api("GET", "profiles")).body.every(p => !p.locked)); assert.equal(existsSync(join(runtime, "user/profiles", anna + ".json")), true);
  });
  await check("Server fährt sauber über die API herunter", async () => {
    assert.equal((await api("POST", "shutdown")).status, 200);
    assert.notEqual(await Promise.race([exited, sleep(20000).then(() => "timeout")]), "timeout");
    const bonuses = JSON.parse(readFileSync(join(runtime, "user/profiles", ids[3] + ".json"))).characters.pmc.Bonuses.filter(b => b.type === "StashRows");
    if (!only) assert.deepEqual(bonuses.map(b => b.value), [grants()[ids[3]].rows]);
  });
} finally {
  if (server.exitCode === null) server.kill();
  writeFileSync(join(mod, "data", "test-server.log"), log);
  const errors = log.split("\n").filter(l => /\[Hideout\]|Exception|error/i.test(l));
  console.log("\nServer-Log:\n" + errors.slice(0, 25).map(l => "  " + l.trim().slice(0, 220)).join("\n"));
}
process.exit(failed ? 1 : 0);
