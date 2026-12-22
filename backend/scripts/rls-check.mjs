// Run:  npm i @electric-sql/pglite@0.3  (in any scratch folder), then
//       node rls-check.mjs <repo>/backend/supabase/migrations [--skip 0011] [--control]
//   --skip 0011  negative control of 0011: without it the customer checks must FAIL
//   --control    negative control of the online tables (1.68.0): a rule « to authenticated using (true) » is planted on
//                online_changes; the « open rule » scan and the customer checks must FAIL
// Exit code 0 = an admin can do everything the admin app needs; a signed-up customer and the anonymous key cannot
// read or change any licence, call an admin function, or publish an update (the desktop update check still works).
// Replays backend/supabase/migrations 0001..0011 on PGlite (Postgres 17 in WASM) with a minimal Supabase `auth`
// stand-in, then checks what an admin, a signed-up customer and the anonymous key can do.
import { PGlite } from "@electric-sql/pglite";
import fs from "node:fs";
import path from "node:path";
const dir = process.argv[2];
const skip = process.argv.includes("--skip") ? process.argv[process.argv.indexOf("--skip") + 1] : null;
const control = process.argv.includes("--control");
const db = new PGlite();
const ok = [], bad = [];
const expect = (name, cond, extra = "") => (cond ? ok : bad).push(name + (extra ? " — " + extra : ""));
await db.exec(`
  create role anon nologin; create role authenticated nologin; create role service_role nologin bypassrls;
  grant usage on schema public to anon, authenticated, service_role;
  alter default privileges in schema public grant all on tables to anon, authenticated, service_role;
  alter default privileges in schema public grant all on sequences to anon, authenticated, service_role;
  alter default privileges in schema public grant execute on functions to anon, authenticated, service_role;
  create schema auth; grant usage on schema auth to anon, authenticated, service_role;
  create table auth.users (id uuid primary key, email text unique);
  create function auth.uid() returns uuid language sql stable as $$ select nullif(current_setting('request.jwt.claim.sub', true), '')::uuid $$;
  create function auth.jwt() returns jsonb language sql stable as $$ select coalesce(nullif(current_setting('request.jwt.claims', true), ''), '{}')::jsonb $$;
  grant execute on all functions in schema auth to anon, authenticated, service_role;
  insert into auth.users values ('11111111-1111-1111-1111-111111111111', 'owner@example.test'), ('22222222-2222-2222-2222-222222222222', 'customer@example.test');
`);
const files = fs.readdirSync(dir).filter(f => /^\d{4}_.*\.sql$/.test(f)).sort();
async function run(f) { await db.exec(fs.readFileSync(path.join(dir, f), "utf8")); }
for (const f of files) {
  if (skip && f.startsWith(skip)) { ok.push("skipped " + f + " (negative control)"); continue; }
  if (f.startsWith("0011")) {
    // 1) refuses while admin_users is empty
    let refused = false;
    try { await run(f); } catch (e) { refused = /admin_users is empty/.test(String(e.message)); }
    expect("0011 refuses to run while admin_users is empty (no owner lock-out)", refused);
    await db.exec(`insert into admin_users (user_id) select id from auth.users where email = 'owner@example.test'`);
  }
  try { await run(f); ok.push("applied " + f); } catch (e) { bad.push("FAILED " + f + ": " + e.message); }
}
await db.exec(`insert into admin_users (user_id) select id from auth.users where email = 'owner@example.test' on conflict do nothing`);
// seed one licence + module key data as the service role (like the Edge Functions)
await db.exec(`set role service_role;`);
const seed = await db.query(`select license_key from generate_licenses_unguarded(2, 'payroll', null, 'seed')`).catch(e => ({ error: e.message }));
await db.exec(`reset role;`);
if (seed.error) { await db.query(`select * from generate_licenses(2, 'payroll', null, 'seed')`).catch(e => console.log('seed: ' + e.message)); }
const anyKey = (await db.query(`select license_key from licenses limit 1`)).rows[0]?.license_key;
const productId = (await db.query(`select id from products limit 1`)).rows[0]?.id;
expect("seed licences exist", !!anyKey, "count " + (await db.query(`select count(*)::int n from licenses`)).rows[0].n);

async function as(role, sub, fn) {
  await db.exec(`reset role; select set_config('request.jwt.claim.sub', '${sub ?? ""}', false); set role ${role};`);
  try { return await fn(); } finally { await db.exec(`reset role; select set_config('request.jwt.claim.sub', '', false);`); }
}
const owner = "11111111-1111-1111-1111-111111111111", cust = "22222222-2222-2222-2222-222222222222";
// 1.68.0: the online feature's tables, the two new ones included. Only the Edge Function (service role) touches them.
const online = ["online_workspaces", "online_members", "online_messages", "online_blobs", "online_usage", "online_seats_kept", "online_changes", "online_leases"];
const wsId = "33333333-3333-3333-3333-333333333333";
await db.exec(`set role service_role;`);
await db.query(`insert into online_workspaces (id, license_id, host_hash) select $1, id, 'h' from licenses where license_key = $2`, [wsId, anyKey]).catch(e => console.log("seed workspace: " + e.message));
const put = await db.query(`select * from online_put($1, 'office', 'm1', 'c-1', 56, 'body')`, [wsId]).then(r => "ok", e => e.message);
expect("the service role (Edge Function) can relay a change (online_put)", put === "ok", put);
await db.query(`insert into online_leases (workspace_id, period, holder, holder_name, until_at) values ($1, '2026-12', 'office', 'admin', now() + interval '72 hours')`, [wsId]).catch(e => console.log("seed lease: " + e.message));
await db.exec(`reset role;`);
if (control) {
  await db.exec(`create policy control_leak on online_changes for select to authenticated using (true); grant select on online_changes to authenticated;`);
  ok.push("control: planted « to authenticated using (true) » on online_changes");
}
// The stop rule of 2026-12-22: no policy may open a table to every signed-in user (or everyone) with « using (true) ».
const open = (await db.query(`select tablename, policyname, roles::text r, qual from pg_policies where schemaname='public' and (qual is null or btrim(qual) in ('true','(true)')) and cmd in ('SELECT','ALL','UPDATE','DELETE') and (roles::text like '%authenticated%' or roles::text like '%public%' or roles::text like '%anon%')`)).rows;
// The public READ of the version list (updates, app_settings: latest version only) is kept on purpose since 0011 (the
// desktop update check needs it). It is listed every time — never hidden — and anything else is a FAIL.
const kept = open.filter(x => ["p_updates_read", "p_app_settings_read"].includes(x.policyname));
const other = open.filter(x => !kept.includes(x));
expect("no policy opens a table with « using (true) » to authenticated / anon / public (other than the version list)", other.length === 0, other.map(x => x.tablename + "." + x.policyname + " " + x.r).join(", "));
console.log("REVIEW (kept on purpose, read only): " + kept.map(x => x.tablename + "." + x.policyname + " " + x.r).join(", "));
const noRls = (await db.query(`select c.relname from pg_class c join pg_namespace n on n.oid=c.relnamespace where n.nspname='public' and c.relkind='r' and not c.relrowsecurity`)).rows.map(r => r.relname);
expect("every public table has row level security on", noRls.length === 0, noRls.join(", "));
const tables = ["products", "modules", "licenses", "license_modules", "audit_log", "customers", "devices", "activations", "activation_keys", "updates", "app_settings", "device_reports", "admin_users"];
const views = ["v_product_stats", "v_module_activation_stats", "license_logs", "module_permissions", "v_admin_overview"];
const count = async (t) => { try { return (await db.query(`select count(*)::int n from ${t}`)).rows[0].n; } catch (e) { return "denied"; } };

// what the admin app does
await as("authenticated", owner, async () => {
  expect("admin reads licences", (await count("licenses")) >= 2);
  const ov = (await db.query(`select total_licenses from v_admin_overview`)).rows[0].total_licenses;
  expect("admin dashboard overview counts licences", Number(ov) >= 2, "total " + ov);
  const g = await db.query(`select * from generate_licenses(1, 'payroll', 'admin test', 'owner')`);
  expect("admin generate_licenses works through the guard", g.rows.length === 1 && /\w/.test(g.rows[0].license_key));
  await db.query(`update licenses set notes = 'edited by admin' where license_key = $1`, [anyKey]);
  expect("admin edits a licence", (await db.query(`select notes from licenses where license_key=$1`, [anyKey])).rows[0].notes === "edited by admin");
  const r = await db.query(`select count(*)::int n from admin_device_reports(10, null)`);
  expect("admin reads device reports RPC", r.rows[0].n === 0);
  await db.query(`insert into updates (version, package_url) values ('9.9.9', 'https://example.test/x.exe')`).then(
    () => expect("admin writes updates", true), e => expect("admin writes updates", false, e.message));
  expect("admin reads audit log", (await count("audit_log")) >= 1);
});
// a customer who signed up from the desktop app
await as("authenticated", cust, async () => {
  for (const t of tables.filter(t => !["updates", "app_settings"].includes(t))) {
    const n = await count(t);
    expect(`customer sees nothing in ${t}`, n === 0 || n === "denied", String(n));
  }
  for (const v of views) {
    const rows = (await db.query(`select * from ${v}`).catch(() => ({ rows: [] }))).rows;
    const leaks = v === "v_admin_overview" ? rows.some(r => Object.values(r).some(x => Number(x) > 0)) : rows.some(r => Object.values(r).some(x => typeof x === "string" && x === anyKey) || (r.total_licenses && Number(r.total_licenses) > 0) || (r.enabled_count && Number(r.enabled_count) > 0));
    expect(`customer gets no licence data from view ${v}`, !leaks);
  }
  for (const [name, sql] of [
    ["generate_licenses", `select * from generate_licenses(5)`],
    ["generate_module_keys", `select * from generate_module_keys('${anyKey}', 'rh', 3)`],
    ["generate_online_key", `select * from generate_online_key('${anyKey}', 5, 12)`],
    ["revoke_activation_key", `select revoke_activation_key('00000000-0000-0000-0000-000000000000')`],
    ["generate_licenses_unguarded", `select * from generate_licenses_unguarded(5, 'payroll', null, 'x')`],
    ["admin_device_reports", `select * from admin_device_reports(10, null)`],
  ]) {
    let refused = false, msg = "";
    try { await db.query(sql); } catch (e) { refused = true; msg = e.message; }
    expect(`customer cannot call ${name}`, refused, msg.slice(0, 60));
  }
  for (const t of online) {
    const n = await count(t);
    expect(`customer sees nothing in ${t}`, n === 0 || n === "denied", String(n));
  }
  const oc = await db.query(`insert into online_changes (workspace_id, to_key, from_key, change_id, schema, body) values ('${wsId}', 'office', 'x', 'evil', 56, 'x')`).then(() => "inserted", e => "denied");
  expect("customer cannot write into online_changes", oc === "denied");
  const ol = await db.query(`update online_leases set holder='evil' where true`).then(r => String(r.affectedRows), e => "denied");
  expect("customer cannot take a month lease", ol === "denied" || ol === "0", ol);
  const op = await db.query(`select * from online_put('${wsId}', 'office', 'x', 'evil2', 56, 'x')`).then(() => "called", e => "denied");
  expect("customer cannot call online_put", op === "denied");
  const upd = await db.query(`update licenses set status='active' where true`).catch(e => ({ affectedRows: "denied" }));
  expect("customer cannot change licences", upd.affectedRows === 0 || upd.affectedRows === "denied", String(upd.affectedRows));
  const ins = await db.query(`insert into licenses (license_key, company_name, product_id) values ('PAY-HACK', 'x', '${productId}')`).then(() => "inserted", e => "denied");
  expect("customer cannot insert a licence", ins === "denied");
  const ws = await db.query(`insert into updates (version, package_url) values ('6.6.6','https://evil.test')`).then(() => "inserted", e => "denied");
  expect("customer cannot publish an update", ws === "denied");
  expect("customer still reads updates (public, kept)", typeof (await count("updates")) === "number");
});
// the anonymous key (desktop update check)
await as("anon", null, async () => {
  expect("anon reads updates (desktop update check unchanged)", (await count("updates")) >= 1);
  expect("anon sees no licence", (await count("licenses")) === 0 || (await count("licenses")) === "denied");
  for (const t of online) { const n = await count(t); expect(`anon sees nothing in ${t}`, n === 0 || n === "denied", String(n)); }
  const op = await db.query(`select * from online_put('${wsId}', 'office', 'x', 'evil3', 56, 'x')`).then(() => "called", e => "denied");
  expect("anon cannot call online_put", op === "denied");
});
console.log("PASS " + ok.length); ok.forEach(x => console.log("  ok   " + x));
console.log("FAIL " + bad.length); bad.forEach(x => console.log("  FAIL " + x));
process.exit(bad.length ? 1 : 0);
