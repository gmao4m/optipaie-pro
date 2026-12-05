// LOCAL TEST SERVER for the online feature. Runs the real server logic (core.ts) on memory tables.
//   node backend/scripts/online-dev-server.ts 8791
// It also plays activate-module for one test key, so the whole path can be exercised offline.
// Never deployed. Control (tests only): POST /control {"subscription":"on|off|ended","down":true|false}
import http from "node:http";
import { handle, type Row, type Store } from "../supabase/functions/online/core.ts";

const port = Number(process.argv[2] ?? 8791);
const t: Record<string, Row[]> = {
  products: [{ id: "p1", key: "payroll" }],
  licenses: [{ id: "l1", product_id: "p1", license_key: "PAY-TEST-TEST-TEST", status: "active", expires_at: null }],
  devices: [], license_modules: [],
  online_workspaces: [], online_members: [], online_messages: [], online_blobs: [],
};
const defaults: Record<string, Row> = { online_members: { device_hash: null, snapshot_rev: 0, snapshot_parts: 0, last_seen_at: null } };
let nextId = 1, calls = 0, down = false, bytesIn = 0;
const seen: string[] = []; // every body received, to prove no readable customer data arrives

const hit = (r: Row, m: Row) => Object.keys(m).every((k) => r[k] === m[k]);
const db: Store = {
  async one(n, m) {
    if (n === "devices") return { id: "d1", ...m };
    if (n === "licenses" && m.license_key) return { ...t.licenses[0] }; // any test licence
    const r = t[n].find((x) => hit(x, m));
    return r ? { ...r } : null;
  },
  async list(n, m, o) { let r = t[n].filter((x) => hit(x, m) && (o?.after === undefined || x.id > o.after)); if (o?.limit) r = r.slice(0, o.limit); return r.map((x) => ({ ...x })); },
  async insert(n, row) { const big = n === "online_messages" || n === "online_blobs"; const r = { id: big ? nextId++ : crypto.randomUUID(), created_at: new Date().toISOString(), ...defaults[n], ...row }; t[n].push(r); return { ...r }; },
  async update(n, m, p) { const r = t[n].filter((x) => hit(x, m)); r.forEach((x) => Object.assign(x, p)); return r.length; },
  async remove(n, m, b) {
    const gone = t[n].filter((x) => hit(x, m) && (!b || x[b.column] < b.value));
    t[n] = t[n].filter((x) => !gone.includes(x));
    for (const g of gone) { // the foreign keys' ON DELETE CASCADE
      if (n === "online_workspaces") await db.remove("online_members", { workspace_id: g.id });
      if (n === "online_members") { await db.remove("online_messages", { member_id: g.id }); await db.remove("online_blobs", { member_id: g.id }); }
    }
  },
};
const subscribe = (how: string) => {
  t.license_modules = how === "off" ? [] : [{ license_id: "l1", module_key: "online", enabled: true, expires_at: how === "ended" ? "2020-01-01T00:00:00Z" : null }];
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
        if (c.subscription) subscribe(c.subscription);
        if (c.down !== undefined) down = !!c.down;
        return send(200, { calls, bytesIn, find: c.find ? seen.some((s) => s.includes(c.find)) : undefined, rows: Object.fromEntries(Object.entries(t).filter(([k]) => k.startsWith("online_")).map(([k, v]) => [k, v.length])) });
      }
      if (down) return req.socket.destroy();
      calls++; bytesIn += raw.length; seen.push(raw);
      const b = JSON.parse(raw || "{}");
      if (url.endsWith("/activate-module")) {
        if (b.activationKey !== "TEST-ONLINE") return send(404, { error: "key_invalid", message: "Clé d'activation invalide." });
        subscribe("on");
        return send(200, { token: null, status: "active", modules: ["payroll"] });
      }
      const r = await handle(db, b);
      send(r.status, r.body);
    } catch (e) { send(500, { error: "server_error", message: String(e) }); }
  });
}).listen(port, "127.0.0.1", () => console.log("online test server on " + port));
