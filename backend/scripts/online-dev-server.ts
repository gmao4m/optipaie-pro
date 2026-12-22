// LOCAL TEST SERVER for the online feature. Runs the real server logic (core.ts) on memory tables.
//   node backend/scripts/online-dev-server.ts 8791
// It also plays activate-module for test keys « TEST-ONLINE-<users>-<months> » with the real rule (_shared/plan.ts),
// so the whole path can be exercised offline. « TEST-ONLINE » alone = 3 users, 12 months.
// Never deployed. Control (tests only): POST /control
//   {"subscription":"on|off|ended","seats":3,"until":"<ISO>","down":true|false,"silent":true|false}
// "silent": a connection that closes is NOT announced as gone, as the real server sometimes does (sleep, cable, Wi-Fi).
import http from "node:http";
import crypto from "node:crypto";
import { handle, type Row, type Store } from "../supabase/functions/online/core.ts";
import { renewed } from "../supabase/functions/_shared/plan.ts";
import { line, peers, upgrade } from "./dev-realtime.ts";

const port = Number(process.argv[2] ?? 8791);
const t: Record<string, Row[]> = {
  products: [{ id: "p1", key: "payroll" }],
  licenses: [{ id: "l1", product_id: "p1", license_key: "PAY-TEST-TEST-TEST", status: "active", expires_at: null }],
  devices: [], license_modules: [], activation_keys: [],
  online_workspaces: [], online_members: [], online_messages: [], online_blobs: [],
  online_changes: [], online_leases: [],
};
const defaults: Record<string, Row> = { online_members: { device_hash: null, snapshot_rev: 0, snapshot_parts: 0, last_seen_at: null } };
const ops: Record<string, number> = {};
let nextId = 1, calls = 0, bytesIn = 0;
const seen = line.seen; // every body received, to prove no readable customer data arrives

const hit = (r: Row, m: Row) => Object.keys(m).every((k) => r[k] === m[k]);
const db: Store = {
  async one(n, m) {
    if (n === "devices") return { id: "d1", ...m };
    if (n === "licenses" && m.license_key) return { ...t.licenses[0] }; // any test licence
    const r = t[n].find((x) => hit(x, m));
    return r ? { ...r } : null;
  },
  async list(n, m, o) { let r = t[n].filter((x) => hit(x, m) && (o?.after === undefined || x.id > o.after)); if (n === "online_changes") r.sort((a, b) => a.id - b.id); if (o?.limit) r = r.slice(0, o.limit); return r.map((x) => ({ ...x })); },
  async rpc(name, a) { // the same as SQL online_put (one process: the lock is implicit)
    if (name !== "online_put") throw new Error("unknown rpc " + name);
    const found = t.online_changes.find((x) => x.workspace_id === a.p_ws && x.to_key === a.p_to && x.change_id === a.p_change);
    if (found) return found.id;
    const r = { id: nextId++, workspace_id: a.p_ws, to_key: a.p_to, from_key: a.p_from, change_id: a.p_change, schema: a.p_schema, body: a.p_body, created_at: new Date().toISOString() };
    t.online_changes.push(r);
    return r.id;
  },
  async insert(n, row) { const big = n === "online_messages" || n === "online_blobs"; const r = { id: big ? nextId++ : crypto.randomUUID(), created_at: new Date().toISOString(), ...defaults[n], ...row }; t[n].push(r); return { ...r }; },
  async update(n, m, p) { const r = t[n].filter((x) => hit(x, m)); r.forEach((x) => Object.assign(x, p)); return r.length; },
  async remove(n, m, b) {
    const gone = t[n].filter((x) => hit(x, m) && (!b || x[b.column] < b.value));
    t[n] = t[n].filter((x) => !gone.includes(x));
    for (const g of gone) { // the foreign keys' ON DELETE CASCADE
      if (n === "online_workspaces") { await db.remove("online_members", { workspace_id: g.id }); await db.remove("online_changes", { workspace_id: g.id }); await db.remove("online_leases", { workspace_id: g.id }); }
      if (n === "online_members") { await db.remove("online_messages", { member_id: g.id }); await db.remove("online_blobs", { member_id: g.id }); }
    }
  },
};
const subscribe = (how: string, seats?: number, until?: string | null) => {
  const was = t.license_modules[0];
  t.license_modules = how === "off" ? [] : [{
    license_id: "l1", module_key: "online", enabled: true, seats: seats ?? was?.seats ?? 3,
    expires_at: how === "ended" ? "2020-01-01T00:00:00Z" : until !== undefined ? until : was && how === "keep" ? was.expires_at : null,
  }];
};

http.createServer((req, res) => {
  let raw = "";
  req.on("data", (c) => (raw += c));
  req.on("end", async () => {
    const send = (status: number, body: unknown) => { res.writeHead(status, { "Content-Type": "application/json" }); res.end(JSON.stringify(body)); };
    const url = req.url ?? "";
    try {
      if (url.endsWith("/control")) {
        const c = JSON.parse(raw || "{}");
        if (c.subscription || c.seats !== undefined || c.until !== undefined) subscribe(c.subscription ?? "keep", c.seats, c.until);
        if (c.silent !== undefined) line.silent = !!c.silent;
        if (c.down !== undefined) { line.down = !!c.down; if (line.down) for (const p of peers) p.sock.destroy(); }
        return send(200, { plan: t.license_modules[0] ?? null, calls, ops, messages: line.messages, lines: peers.size, bytesIn, find: c.find ? seen.some((s) => s.includes(c.find)) : undefined, rows: Object.fromEntries(Object.entries(t).filter(([k]) => k.startsWith("online_")).map(([k, v]) => [k, v.length])) });
      }
      if (line.down) return req.socket.destroy();
      calls++; bytesIn += raw.length; seen.push(raw);
      const b = JSON.parse(raw || "{}");
      ops[b.op ?? url] = (ops[b.op ?? url] ?? 0) + 1;
      if (url.endsWith("/activate-module")) {
        const k = /^TEST-ONLINE(?:-(\d+)-(\d+))?$/.exec(String(b.activationKey ?? ""));
        if (!k) return send(404, { error: "key_invalid", message: "Clé d'activation invalide." });
        const term = renewed(t.license_modules[0] ?? null, { seats: Number(k[1] ?? 3), months: Number(k[2] ?? 12) });
        t.license_modules = [{ license_id: "l1", module_key: "online", enabled: true, ...term }];
        return send(200, { token: null, status: "active", modules: ["payroll"], ...term });
      }
      const r = await handle(db, b);
      send(r.status, r.body);
    } catch (e) { send(500, { error: "server_error", message: String(e) }); }
  });
}).on("upgrade", upgrade).listen(port, "127.0.0.1", () => console.log("online test server on " + port));
