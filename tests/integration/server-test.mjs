// Prüft die Server-Mod gegen einen echten, lokal laufenden SPT-Server.
// Aufruf: node server-test.mjs <SPT_Runtime-Ordner>   (nur gegen Wegwerf-Installationen, legt Profile an)
import { spawn } from "node:child_process";
import { readFileSync, writeFileSync, mkdirSync, rmSync, existsSync } from "node:fs";
import { deflateSync, inflateSync } from "node:zlib";
import { join } from "node:path";
import assert from "node:assert/strict";
process.env.NODE_TLS_REJECT_UNAUTHORIZED = "0"; // selbstsigniertes Zertifikat auf 127.0.0.1
process.removeAllListeners("warning"); process.on("warning", () => {});

const runtime = process.argv[2];
const mod = join(runtime, "user/mods/HideoutControl");
const base = "https://127.0.0.1:6969";
for (const dir of ["user/profiles"]) rmSync(join(runtime, dir), { recursive: true, force: true });
rmSync(join(mod, "data"), { recursive: true, force: true });
mkdirSync(join(mod, "sync/BepInEx/plugins/Demo"), { recursive: true });
writeFileSync(join(mod, "sync/BepInEx/plugins/Demo/demo.dll"), "demo");

let log = "";
const server = spawn(join(runtime, process.platform === "win32" ? "SPT.Server.exe" : "SPT.Server.Linux"), { cwd: runtime, stdio: ["ignore", "pipe", "pipe"] });
server.stdout.on("data", d => log += d); server.stderr.on("data", d => log += d);
const exited = new Promise(r => server.on("exit", r));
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
let keys;
const api = async (method, path, body, key = keys.admin) => {
  const r = await fetch(`${base}/hideout/api/${path}`, { method, headers: { "X-Hideout-Key": key }, body: body === undefined ? undefined : JSON.stringify(body) });
  return { status: r.status, body: path.startsWith("file") ? await r.text() : await r.json() };
};
const plan = async (session, raid, map) => (await fetch(`${base}/hideout/client/plan?raid=${raid}&map=${map}`, { headers: { Cookie: `PHPSESSID=${session}` } })).json();

let failed = false;
const check = async (name, fn) => { try { await fn(); console.log("ok   ", name); } catch (e) { failed = true; console.log("FEHLER", name, "\n      ", e.message.split("\n").slice(0, 12).join("\n       ")); } };

try {
  for (let i = 0; i < 90 && !existsSync(join(mod, "data/keys.json")); i++) await sleep(500);
  for (let i = 0; i < 60; i++) { try { await fetch(base + "/launcher/v2/ping"); break; } catch { await sleep(500); } }
  keys = JSON.parse(readFileSync(join(mod, "data/keys.json")));

  await check("Ohne Schlüssel kein Zugriff, Mitspieler dürfen nur lesen", async () => {
    assert.equal((await api("GET", "status", undefined, "falsch")).status, 401);
    assert.equal((await api("GET", "status", undefined, keys.join)).body.isAdmin, false);
    assert.equal((await api("POST", "map", undefined, keys.join)).status, 401);
    assert.equal((await api("GET", "status")).body.sptVersion, "5.0.0");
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
  await check("Raid-Würfel besetzt jeden Raid neu, ohne die Datenbank zu verändern", async () => {
    const maps = ["bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high"];
    const fika = existsSync(join(runtime, "user/mods/fika-server")); // Fika versteht den Loot-Schalter umgekehrt
    const current = (await api("GET", "round")).body.settings, path = join(mod, "data/rolls.jsonl");
    const start = map => game("/client/match/local/start", { serverId: "x", location: map, timeVariant: "CURR", mode: "PVE_OFFLINE", playerSide: "Pmc", sptSkipLootGeneration: !fika, transitionType: 0 }, ids[0]);
    const rolls = async count => { rmSync(path, { force: true }); for (let i = 0; i < count; i++) for (const map of maps) assert.equal(await start(map), 200, map); return existsSync(path) ? readFileSync(path, "utf8").trim().split("\n").map(JSON.parse) : []; };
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
    await api("POST", "round", { ...current, dice: { ...current.dice, enabled: false } });
    assert.equal((await rolls(1)).length, 0);
    await api("POST", "round", current);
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
  await check("Server fährt sauber über die API herunter", async () => {
    assert.equal((await api("POST", "shutdown")).status, 200);
    assert.notEqual(await Promise.race([exited, sleep(20000).then(() => "timeout")]), "timeout");
    const bonuses = JSON.parse(readFileSync(join(runtime, "user/profiles", ids[3] + ".json"))).characters.pmc.Bonuses.filter(b => b.type === "StashRows");
    assert.deepEqual(bonuses.map(b => b.value), [grants()[ids[3]].rows]);
  });
} finally {
  if (server.exitCode === null) server.kill();
  writeFileSync(join(mod, "data", "test-server.log"), log);
  const errors = log.split("\n").filter(l => /\[Hideout\]|Exception|error/i.test(l));
  console.log("\nServer-Log:\n" + errors.slice(0, 25).map(l => "  " + l.trim().slice(0, 220)).join("\n"));
}
process.exit(failed ? 1 : 0);
