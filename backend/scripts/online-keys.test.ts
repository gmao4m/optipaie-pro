// The online keys made on demand, against the local copy of the licence server (licence-dev-server.ts).
//   LICENCE_DEV_MODULES=<folder> LICENCE_DEV_OUT=<folder> node --test backend/scripts/online-keys.test.ts
import { after, before, test } from "node:test";
import assert from "node:assert/strict";
import { spawn, type ChildProcess } from "node:child_process";
import path from "node:path";
import { canonicalKey, isLicenceKey } from "../supabase/functions/_shared/keys.ts";
import { planNow } from "../supabase/functions/_shared/plan.ts";

const port = 8793, base = "http://127.0.0.1:" + port;
let server: ChildProcess;
const post = async (p: string, body: unknown, token = "admin-token") => {
  const r = await fetch(base + p, { method: "POST", headers: { "Content-Type": "application/json", Authorization: "Bearer " + token }, body: JSON.stringify(body) });
  const t = await r.text();
  return { status: r.status, body: t ? JSON.parse(t) : null };
};
const sql = async (q: string): Promise<any[]> => (await post("/control", { sql: q })).body[0];
const rpc = (fn: string, a: unknown = {}, token?: string) => post("/rest/v1/rpc/" + fn, a, token);
const type = (licence: string, key: string, device = "dev-" + licence) => post("/functions/v1/activate-module", { productKey: "payroll", licenseKey: licence, deviceId: device, activationKey: key, appVersion: "1.66.0" }, "anon");
const make = async (seats: number, months: number) => (await rpc("admin_new_online_key", { p_seats: seats, p_months: months })).body[0] as { id: string; key_code: string };
let n = 0;
async function licence(): Promise<string> {
  const k = "PAY-TEST-AAAA-" + String.fromCharCode(...[1, 1, 1].map((_, i) => 65 + Math.floor(++n / 25 ** i) % 25)) + "Z";
  await sql(`insert into licenses (product_id, license_key, company_name, type, status) select id, '${k}', 'SARL Test ${n}', 'lifetime', 'active' from products where key = 'payroll'`);
  const a = await post("/functions/v1/activate", { productKey: "payroll", licenseKey: k, deviceId: "dev-" + k }, "anon");
  assert.equal(a.status, 200, JSON.stringify(a.body));
  return k;
}
/** « 19/12/2027 » in Algiers, and the hour. */
const day = (iso: string) => { const a = new Date(new Date(iso).getTime() + 3600_000).toISOString(); return a.slice(0, 10) + " " + a.slice(11, 19); };
const inMonths = (m: number, from = new Date()) => {
  const a = new Date(from.getTime() + 3600_000), y = a.getUTCFullYear(), mo = a.getUTCMonth() + m, last = new Date(Date.UTC(y, mo + 1, 0)).getUTCDate();
  return new Date(Date.UTC(y, mo, Math.min(a.getUTCDate(), last))).toISOString().slice(0, 10) + " 23:59:59";
};
const FINGER = `select md5(string_agg(t, '|' order by t)) h from (select l::text t from licenses l union all select m::text from license_modules m union all select d::text from devices d
  union all select (k.id, k.license_id, k.key_code, k.status, k.seats, k.months, k.used_at, k.created_at)::text from activation_keys k) x`;
/** What the customer's own program is told at its next look (the real « online » function). */
const look = async (licence: string) => (await post("/functions/v1/online", { op: "host.open", productKey: "payroll", licenseKey: licence, deviceId: "dev-" + licence, hostSecret: "s".repeat(40) }, "anon"));
/** The calendar moves on: everything of this licence is N days older. */
const days = (licence: string, n: number) => sql(`with l as (select id from licenses where license_key = '${licence}'), a as (update activation_keys k set seats_until = seats_until - interval '${n} days', used_at = used_at - interval '${n} days' from l where k.license_id = l.id returning 1)
  update license_modules m set expires_at = expires_at - interval '${n} days' from l where m.license_id = l.id and m.module_key = 'online' and m.expires_at is not null returning 1`);
let OLD = "", oldUnused = "";

before(async () => {
  server = spawn(process.execPath, [path.join(import.meta.dirname, "licence-dev-server.ts"), String(port)], { env: { ...process.env, LICENCE_DEV_UNTIL: "0016_online_seats_kept.sql" }, stdio: "inherit" });
  for (let i = 0; i < 300; i++) { try { await post("/control", {}); break; } catch { await new Promise((r) => setTimeout(r, 200)); } }
});
after(() => { server.kill(); });

test("the old way: customers sold before are untouched by the new file, and their keys keep their rule", async () => {
  if (process.env.LICENCE_DEV_BEFORE) await sql(process.env.LICENCE_DEV_BEFORE); // the real server's own settings, for the tests
  OLD = await licence();
  const k = (await rpc("generate_online_key", { p_license_key: OLD, p_seats: 3, p_months: 12 })).body[0].key_code;
  const r = await type(OLD, k);
  assert.equal(r.status, 200); assert.equal(r.body.seats, 3); assert.equal(day(r.body.expires_at), inMonths(12));
  oldUnused = (await rpc("generate_online_key", { p_license_key: OLD, p_seats: 5, p_months: 12 })).body[0].key_code;
  const was = (await sql(FINGER))[0].h;
  await post("/control", { migrate: true });
  assert.equal((await sql(FINGER))[0].h, was, "every licence, module, device and key row is the same after the migration");
});

test("only the owner's account can make, list or cancel keys; nobody can call the redeem function", async () => {
  for (const t of ["client-token", "anon"]) {
    for (const [f, a] of [["admin_new_online_key", { p_seats: 2, p_months: 12 }], ["admin_online_keys", {}], ["admin_cancel_online_key", { p_id: "00000000-0000-4000-8000-000000000009" }]] as const)
      assert.equal((await rpc(f, a, t)).status, 403, f + " as " + t);
    assert.equal((await post("/rest/v1/activation_keys", { module_key: "online", key_code: "ONLINE-HACKS-HACKS-HACKS", seats: 9, months: 9, on_demand: true }, t)).status >= 400, true);
  }
  for (const t of ["admin-token", "client-token", "anon"]) assert.equal((await rpc("redeem_online_key", { p_key_code: "x", p_license_id: null, p_device: "" }, t)).status, 403, t);
});

test("one key: its places until its date; the same key again is refused everywhere", async () => {
  const a = await licence(), b = await licence(), k1 = await make(2, 12);
  assert.match(k1.key_code, /^ONLINE(-[A-HJ-NP-Z2-9]{5}){3}$/);
  const r1 = await type(a, k1.key_code);
  assert.equal(r1.status, 200, JSON.stringify(r1.body)); assert.equal(r1.body.seats, 2); assert.equal(r1.body.ending, 2); assert.equal(day(r1.body.expires_at), inMonths(12));
  for (const who of [a, b]) {
    const again = await type(who, k1.key_code);
    assert.equal(again.status, 409); assert.equal(again.body.error, "key_used");
    assert.deepEqual(Object.keys(again.body).sort(), ["error", "message"]); assert.doesNotMatch(again.body.message, /SARL|PAY-/);
  }
});

test("THE DATES: 2 places 6 months, then 2 places 12 months = 4 now, 2 after the first date, 0 after the second", async () => {
  const a = await licence();
  const r1 = await type(a, (await make(2, 6)).key_code), d6 = r1.body.expires_at;
  const r2 = await type(a, (await make(2, 12)).key_code);
  assert.equal(r2.body.seats, 4); assert.equal(r2.body.ending, 2); assert.equal(day(r2.body.expires_at), inMonths(6), "the first end to come");
  let o = await look(a);
  assert.deepEqual([o.status, o.body.maxUsers, o.body.ending, day(o.body.until)], [200, 4, 2, inMonths(6)]);
  const left = Math.ceil((new Date(d6).getTime() - Date.now()) / 86400_000);
  await days(a, left + 1); // the day after the first end
  o = await look(a);
  assert.deepEqual([o.status, o.body.maxUsers, o.body.ending], [200, 2, 2], "only what is still paid");
  console.log(`   4 places until ${inMonths(6)}, then ${o.body.maxUsers}, until ${inMonths(12)}`);
  await days(a, 190);
  o = await look(a);
  assert.deepEqual([o.status, o.body.error], [402, "subscription_ended"]);
});

test("THE LEAK IS CLOSED: 10 places + a 1-place key never extends the 10, whichever way they were sold", async () => {
  for (const old of [false, true]) {
    const a = await licence();
    if (old) await type(a, (await rpc("generate_online_key", { p_license_key: a, p_seats: 10, p_months: 1 })).body[0].key_code);
    else await type(a, (await make(10, 1)).key_code);
    const r = await type(a, (await make(1, 12)).key_code);
    assert.deepEqual([r.body.seats, r.body.ending, day(r.body.expires_at)], [11, 10, inMonths(1)]);
    await days(a, 33);
    const o = await look(a);
    assert.deepEqual([o.body.maxUsers, o.body.ending], [1, 1], (old ? "old way" : "key") + ": the 10 ended on their own day, 1 is left");
  }
});

test("a short key typed over a long one ends first; keys of the same day end together", async () => {
  const a = await licence();
  await type(a, (await make(2, 24)).key_code);
  const r = await type(a, (await make(1, 3)).key_code);
  assert.deepEqual([r.body.seats, r.body.ending, day(r.body.expires_at)], [3, 1, inMonths(3)]);
  const b = await licence();
  await type(b, (await make(2, 12)).key_code);
  const s = await type(b, (await make(2, 12)).key_code);
  assert.deepEqual([s.body.seats, s.body.ending], [4, 4]);
});

test("gentle: the places close at 04:00 after their last day, not in the middle of the evening's work", async () => {
  const a = await licence();
  await type(a, (await make(2, 1)).key_code); await type(a, (await make(1, 12)).key_code);
  const set = (iv: string) => sql(`update activation_keys k set seats_until = now() - interval '${iv}' from licenses l where l.id = k.license_id and l.license_key = '${a}' and k.seats = 2`);
  await set("3 hours 50 minutes"); assert.equal((await look(a)).body.maxUsers, 3, "before 04:00 he still works");
  await set("4 hours 10 minutes"); assert.equal((await look(a)).body.maxUsers, 1, "after 04:00 what is paid is left");
});

test("the database and the function count the same, on 60 random mixes", async () => {
  const a = await licence(), id = (await sql(`select id from licenses where license_key = '${a}'`))[0].id;
  for (let i = 0; i < 60; i++) {
    await sql(`delete from activation_keys where license_id = '${id}'; delete from license_modules where license_id = '${id}' and module_key = 'online'; delete from online_seats_kept where license_id = '${id}'`);
    const when = () => `now() + interval '${Math.floor(Math.random() * 60 - 25)} hours'`;
    if (Math.random() < 0.6) await sql(`insert into license_modules (license_id, product_id, module_key, enabled, seats, expires_at) select '${id}', product_id, 'online', true, ${1 + Math.floor(Math.random() * 5)}, ${Math.random() < 0.2 ? "null" : when()} from licenses where id = '${id}'`);
    for (let n = Math.floor(Math.random() * 4); n > 0; n--) await sql(`insert into activation_keys (license_id, module_key, key_code, seats, months, on_demand, status, seats_until) values ('${id}', 'online', 'T' || gen_random_uuid(), ${1 + Math.floor(Math.random() * 5)}, 12, true, 'used', ${when()})`);
    const p = (await sql(`select * from online_plan('${id}')`))[0], m = (await sql(`select * from license_modules where license_id = '${id}' and module_key = 'online'`))[0] ?? null, k = await sql(`select * from activation_keys where license_id = '${id}'`);
    const t = planNow(m, k);
    assert.deepEqual([p.seats, p.until && new Date(p.until).getTime(), p.ending, p.running], [t.seats, t.until && new Date(t.until).getTime(), t.ending, t.running], "mix " + i);
  }
});

test("once ended, a key starts again from today with its own number", async () => {
  const a = await licence();
  await type(a, (await make(2, 12)).key_code); await days(a, 400);
  const r = await type(a, (await make(2, 12)).key_code);
  assert.deepEqual([r.body.seats, day(r.body.expires_at)], [2, inMonths(12)]);
});

test("a customer of the old way: a new key adds its own places and leaves his row, his places and his date untouched", async () => {
  const row = async () => (await sql(`select m.seats, m.expires_at, m.enabled, m.activated_at from license_modules m join licenses l on l.id = m.license_id where license_key = '${OLD}' and module_key = 'online'`))[0];
  const was = await row(), r = await type(OLD, (await make(2, 24)).key_code);
  assert.deepEqual([r.body.seats, r.body.ending, day(r.body.expires_at)], [5, 3, inMonths(12)]);
  assert.deepEqual(await row(), was, "his own row did not move");
  const s = await type(OLD, oldUnused); // a key made for him the old way keeps its rule: months added to ITS OWN places
  assert.equal(s.body.seats, 5); assert.equal(day(s.body.expires_at), inMonths(24));
  assert.equal((await look(OLD)).body.maxUsers, 7);
});

test("« Ajouter des places » (old way) refuses a customer who only has keys: those places would never end", async () => {
  const a = await licence();
  await type(a, (await make(2, 12)).key_code);
  assert.equal((await rpc("admin_online_set_seats", { p_license_key: a, p_seats: 9 })).status, 400);
  assert.equal((await look(a)).body.maxUsers, 2);
  assert.equal((await rpc("admin_online_set_seats", { p_license_key: OLD, p_seats: 6 })).status, 200, "still there for the old way");
  const list = (await rpc("admin_online_subscriptions")).body, me = list.find((x: any) => x.license_key === a);
  assert.deepEqual([me.seats, me.status, day(me.expires_at)], [2, "active", inMonths(12)]);
  await rpc("admin_online_suspend", { p_license_key: a, p_suspend: true });
  assert.equal((await look(a)).body.error, "module_inactive");
  await rpc("admin_online_suspend", { p_license_key: a, p_suspend: false });
  assert.equal((await look(a)).body.maxUsers, 2);
});

test("suspended for non-payment: a 1-place key brings nothing back and is not spent; after « Reprendre » it works", async () => {
  const a = await licence(), k = (await make(1, 12)).key_code;
  await type(a, (await make(10, 12)).key_code);
  await rpc("admin_online_suspend", { p_license_key: a, p_suspend: true });
  assert.equal((await type(a, k)).body.error, "online_suspended");
  assert.equal((await look(a)).body.error, "module_inactive");
  await rpc("admin_online_suspend", { p_license_key: a, p_suspend: false });
  assert.equal((await type(a, k)).body.seats, 11);
});

test("spaces, lower case, extra dashes; a licence key typed there by mistake", async () => {
  const a = await licence(), k = (await make(1, 12)).key_code;
  const messy = "  " + k.toLowerCase().replace(/-/g, " - ") + "–- ";
  assert.equal((await type(a, messy)).status, 200, messy);
  assert.equal(canonicalKey("online" + k.slice(6).replace(/-/g, "")), k);
  assert.equal(canonicalKey("mod pay abcd-efgh jklm"), "MOD-PAY-ABCD-EFGH-JKLM");
  const l = await type(a, a.toLowerCase());
  assert.equal(l.status, 404); assert.equal(l.body.error, "key_invalid"); assert.match(l.body.message, /clé de licence/);
  assert.equal(isLicenceKey(canonicalKey("pay test aaaa bbbb")), true);
});

test("20 PCs type the same key at the same second: one gets it", async () => {
  const all = await Promise.all(Array.from({ length: 20 }, licence)), k = (await make(2, 12)).key_code;
  const r = await Promise.all(all.map((l) => type(l, k)));
  assert.equal(r.filter((x) => x.status === 200).length, 1); assert.equal(r.filter((x) => x.body.error === "key_used").length, 19);
  const one = await licence(), keys = await Promise.all(Array.from({ length: 10 }, () => make(1, 12)));
  await Promise.all(keys.map((x) => type(one, x.key_code)));
  assert.equal((await look(one)).body.maxUsers, 10, "10 keys at once on one licence: no place lost");
});

test("cancel: only an unused key; then it is refused", async () => {
  const a = await licence(), k = await make(2, 12), used = await make(1, 1);
  assert.equal((await rpc("admin_cancel_online_key", { p_id: k.id })).status, 204);
  const r = await type(a, k.key_code);
  assert.equal(r.status, 403); assert.equal(r.body.error, "key_revoked");
  await type(a, used.key_code);
  assert.equal((await rpc("admin_cancel_online_key", { p_id: used.id })).status, 400, "a used key cannot be cancelled");
  assert.equal((await rpc("admin_cancel_online_key", { p_id: k.id })).status, 400, "nor twice");
});

test("a refused attempt never spends the key: unknown PC, stopped licence, server error", async () => {
  const a = await licence(), k = (await make(2, 12)).key_code;
  assert.equal((await type(a, k, "another-pc")).body.error, "device_mismatch");
  await sql(`update licenses set status = 'suspended' where license_key = '${a}'`);
  assert.equal((await type(a, k)).body.error, "license_inactive");
  await sql(`update licenses set status = 'active' where license_key = '${a}'`);
  await sql(`alter table license_modules rename to lm_away`);
  assert.equal((await type(a, k)).status, 500);
  await sql(`alter table lm_away rename to license_modules`);
  assert.equal((await type(a, k)).status, 200, "still good after all that");
});

test("the list: newest first, who and until when once used; the limits; nothing else on the licence moves", async () => {
  const a = await licence(), was = (await sql(`select md5(l::text) h from licenses l where license_key = '${a}'`))[0].h;
  const k = await make(3, 6), free = await make(1, 1);
  await type(a, k.key_code);
  const list = (await rpc("admin_online_keys")).body;
  assert.equal(list[0].id, free.id); assert.equal(list[0].status, "unused"); assert.equal(list[0].company_name, null); assert.equal(list[0].expires_at, null);
  assert.equal(list[1].id, k.id); assert.equal(list[1].seats, 3); assert.equal(list[1].months, 6); assert.match(list[1].company_name, /^SARL Test/); assert.equal(day(list[1].expires_at), inMonths(6));
  assert.equal((await sql(`select md5(l::text) h from licenses l where license_key = '${a}'`))[0].h, was, "the licence row itself is not touched");
  for (const [s, m] of [[0, 12], [1001, 12], [2, 0], [2, 61]]) assert.equal((await rpc("admin_new_online_key", { p_seats: s, p_months: m })).status, 400);
});

test("his licence answer never contains « online », with or without a subscription", async () => {
  const a = await licence();
  await type(a, (await make(2, 12)).key_code);
  const v = await post("/functions/v1/validate", { productKey: "payroll", licenseKey: a, deviceId: "dev-" + a }, "anon");
  assert.equal(v.status, 200); assert.equal(v.body.modules.includes("online"), false);
  const p = JSON.parse(Buffer.from(v.body.token.split(".")[0], "base64url").toString());
  assert.equal(p.expiresAt, null); assert.equal(p.modules.includes("online"), false);
});
